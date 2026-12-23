// SPDX-License-Identifier: GPL-2.0-only
//! Neko Island: a GPU-accelerated, spring-animated Dynamic Island overlay at the
//! top center of the screen for drag-to-send, incoming transfer preview/confirm,
//! live transfer progress, and docked plugin OTP cards.
use super::*;
use nekodrop_core::{
    history::{TransferHistory, TransferRecord},
    l10n::L,
};
use serde_json::{Value, json};
use std::{
    collections::{HashMap, HashSet},
    path::PathBuf,
    sync::Arc,
    time::{Duration, Instant},
};

pub(crate) const CANVAS_W: f32 = 520.;
pub(crate) const CANVAS_H: f32 = 168.;
const PILL_TOP_FLOAT: f32 = 6.;
const MAX_DRAG_PEERS: usize = 5;
const COMPLETE_HOLD: Duration = Duration::from_millis(4500);
const PREVIEW_HOLD: Duration = Duration::from_secs(6);

// Deep obsidian capsule palette with crisp contrast on both light and dark wallpapers.
const ISLAND_BG: u32 = 0x0d1017;
const ISLAND_SURFACE: u32 = 0x171c26;
const ISLAND_SURFACE_HI: u32 = 0x202736;
const ISLAND_TEXT: u32 = 0xf5f7fa;
const ISLAND_MUTED: u32 = 0x9aa4b2;
const ISLAND_TEAL: u32 = 0x14b8a6;
const ISLAND_GREEN: u32 = 0x22c55e;
const ISLAND_RED: u32 = 0xef4444;
const ISLAND_AMBER: u32 = 0xf59e0b;

fn island_rgba(hex: u32, alpha: f32) -> Rgba {
    let mut c = gpui::rgb(hex);
    c.a = alpha;
    c
}

/// Critically/slightly underdamped spring for smooth Dynamic Island geometry transitions.
#[derive(Clone, Copy, Debug)]
pub(crate) struct Spring {
    pub value: f32,
    pub velocity: f32,
    pub target: f32,
}

impl Spring {
    const STIFFNESS: f32 = 340.;
    const DAMPING: f32 = 28.;

    pub const fn new(initial: f32) -> Self {
        Self {
            value: initial,
            velocity: 0.,
            target: initial,
        }
    }

    pub fn set_target(&mut self, target: f32, still: bool) {
        self.target = target;
        if still {
            self.value = target;
            self.velocity = 0.;
        }
    }

    pub fn step(&mut self, dt: f32, still: bool) -> bool {
        if still {
            let changed = (self.value - self.target).abs() > 0.01;
            self.value = self.target;
            self.velocity = 0.;
            return changed;
        }
        let dt = dt.clamp(0.001, 0.05);
        // Semi-implicit Euler in 2 substeps keeps high stiffness unconditionally stable.
        let sub = dt * 0.5;
        for _ in 0..2 {
            let accel = (self.target - self.value) * Self::STIFFNESS - self.velocity * Self::DAMPING;
            self.velocity += accel * sub;
            self.value += self.velocity * sub;
        }
        if (self.target - self.value).abs() < 0.2 && self.velocity.abs() < 1.5 {
            self.value = self.target;
            self.velocity = 0.;
            false
        } else {
            true
        }
    }

    pub fn settled(&self) -> bool {
        (self.target - self.value).abs() < 0.2 && self.velocity.abs() < 1.5
    }
}

/// Logical geometry target for the capsule inside the fixed transparent canvas.
#[derive(Clone, Copy, Debug, PartialEq)]
pub(crate) struct PillTarget {
    pub width: f32,
    pub height: f32,
    pub radius: f32,
    pub top: f32,
}

impl PillTarget {
    pub fn rect(self) -> (f32, f32, f32, f32) {
        let x = ((CANVAS_W - self.width) * 0.5).max(4.);
        (x, self.top, self.width, self.height)
    }
}

/// Active mode priority of Neko Island.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) enum IslandMode {
    Idle,
    Hover,
    Completed,
    OtpCard,
    Transferring,
    DragDevices,
    IncomingAsk,
}

/// Parsed OTP notification surfaced from an installed plugin's `set_bar` (e.g. `ancs-otp`).
#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) struct OtpBarInfo {
    pub plugin_id: String,
    pub plugin_name: String,
    pub code: String,
    pub sender: String,
    pub copied: bool,
    pub copy_action_id: Option<String>,
    pub dismiss_action_id: Option<String>,
    pub raw_text: String,
}

/// Detects an OTP bar published via nekodrop's standard `set_bar` contract.
pub(crate) fn detect_otp_bar(bars: &[Value], dismissed: &HashSet<String>) -> Option<OtpBarInfo> {
    for bar in bars {
        let plugin_id = bar["pluginId"].as_str().unwrap_or_default();
        let text = bar["text"].as_str().unwrap_or_default().trim();
        if plugin_id.is_empty() || text.is_empty() {
            continue;
        }
        let actions = bar["actions"].as_array();
        let copy_action_id = actions.and_then(|list| {
            list.iter()
                .filter_map(|a| a["id"].as_str())
                .find(|id| *id == "copy_otp" || id.eq_ignore_ascii_case("copy"))
                .map(str::to_owned)
        });
        let dismiss_action_id = actions.and_then(|list| {
            list.iter()
                .filter_map(|a| a["id"].as_str())
                .find(|id| *id == "dismiss_otp" || id.eq_ignore_ascii_case("dismiss"))
                .map(str::to_owned)
        });
        let has_otp_action = actions.is_some_and(|list| {
            list.iter()
                .filter_map(|a| a["id"].as_str())
                .any(|id| id == "copy_otp" || id == "dismiss_otp")
        });
        let lower = text.to_ascii_lowercase();
        let has_otp_prefix = text.contains("验证码")
            || text.contains("驗證碼")
            || lower.contains("otp")
            || lower.contains("code");
        if !has_otp_action && !has_otp_prefix {
            continue;
        }
        let Some(code) = extract_bar_code(text) else {
            continue;
        };
        let key = format!("{plugin_id}:{code}");
        if dismissed.contains(&key) {
            continue;
        }
        let copied = text.contains("已复制")
            || text.contains("已複製")
            || lower.contains("copied");
        let sender = extract_bar_sender(text, &code)
            .unwrap_or_else(|| bar["pluginName"].as_str().unwrap_or("iPhone").to_owned());
        return Some(OtpBarInfo {
            plugin_id: plugin_id.to_owned(),
            plugin_name: bar["pluginName"].as_str().unwrap_or_default().to_owned(),
            code,
            sender,
            copied,
            copy_action_id,
            dismiss_action_id,
            raw_text: text.to_owned(),
        });
    }
    None
}

fn extract_bar_code(text: &str) -> Option<String> {
    for raw in text.split(|c: char| !c.is_ascii_alphanumeric()) {
        if (4..=8).contains(&raw.len()) && raw.bytes().all(|b| b.is_ascii_digit()) {
            return Some(raw.to_owned());
        }
    }
    for raw in text.split(|c: char| !c.is_ascii_alphanumeric()) {
        if (5..=8).contains(&raw.len())
            && raw.bytes().any(|b| b.is_ascii_digit())
            && raw.bytes().any(|b| b.is_ascii_uppercase())
        {
            return Some(raw.to_owned());
        }
    }
    None
}

fn extract_bar_sender(text: &str, code: &str) -> Option<String> {
    let parts: Vec<&str> = text
        .split(['·', '|', '—'])
        .map(str::trim)
        .filter(|p| !p.is_empty())
        .collect();
    for part in parts.into_iter().rev() {
        let lower = part.to_ascii_lowercase();
        if part.contains(code)
            || part == "已复制"
            || part == "已複製"
            || lower == "copied"
            || part == "验证码"
            || part == "驗證碼"
            || lower == "otp"
        {
            continue;
        }
        return Some(part.to_owned());
    }
    None
}

fn format_otp_display(code: &str) -> String {
    if code.len() == 6 && code.bytes().all(|b| b.is_ascii_digit()) {
        format!("{} {}", &code[..3], &code[3..])
    } else {
        code.to_owned()
    }
}

/// Selects and prioritizes nearby sendable peers for top-edge drag drop:
/// Default devices first, then AirDrop/Apple devices, capped at `MAX_DRAG_PEERS`.
pub(crate) fn select_drag_peers(cards: &[Value]) -> Vec<Value> {
    let mut eligible: Vec<Value> = cards
        .iter()
        .filter(|p| {
            let group = p["group"].is_string();
            let offline = p["presence"] == "offline";
            let ok = group
                || (!offline
                    && p["forAsk"] != true
                    && p["stale"] != true
                    && p["unsupported"] != true);
            ok && p["canCancel"] != true
        })
        .cloned()
        .collect();
    eligible.sort_by_key(|p| {
        let is_default = p["isDefault"] == true;
        let is_airdrop = p["protocol"] == "airdrop";
        let is_apple = matches!(
            p["model"].as_str().unwrap_or_default().to_ascii_lowercase().as_str(),
            m if m.contains("iphone") || m.contains("ipad") || m.contains("mac")
        );
        (
            if is_default { 0u8 } else { 1 },
            if is_airdrop { 0u8 } else { 1 },
            if is_apple { 0u8 } else { 1 },
            p["name"].as_str().unwrap_or_default().to_ascii_lowercase(),
        )
    });
    eligible.truncate(MAX_DRAG_PEERS);
    eligible
}

#[derive(Clone, Debug)]
struct CompletedBanner {
    received: bool,
    peer: String,
    summary: String,
    record: Option<TransferRecord>,
    shown_at: Instant,
}

#[derive(Clone, Debug)]
struct ActiveSummary {
    received: bool,
    peer: String,
    status: String,
    progress: f32,
    known: bool,
    raw_id: String,
}

fn find_incoming_ask(devices: &[Value]) -> Option<Value> {
    devices
        .iter()
        .find(|p| p["ask"].is_object() && p["ask"]["receiving"] != true)
        .cloned()
}

fn find_active_transfer(devices: &[Value]) -> Option<ActiveSummary> {
    for p in devices {
        let ask = &p["ask"];
        if ask.is_object() && ask["receiving"] == true {
            return Some(ActiveSummary {
                received: true,
                peer: ask["sender"]
                    .as_str()
                    .filter(|s| !s.is_empty())
                    .or_else(|| p["name"].as_str())
                    .unwrap_or("Device")
                    .to_owned(),
                status: ask["status"].as_str().unwrap_or_default().to_owned(),
                progress: ask["progress"].as_f64().unwrap_or(0.).clamp(0., 1.) as f32,
                known: ask["receiveProgressKnown"] == true,
                raw_id: p["id"].as_str().unwrap_or_default().to_owned(),
            });
        }
    }
    for p in devices {
        let st = p["state"].as_str().unwrap_or_default();
        if p["busy"] == true && matches!(st, "asking" | "sending" | "finishing") {
            return Some(ActiveSummary {
                received: false,
                peer: p["name"].as_str().unwrap_or("Device").to_owned(),
                status: p["status"].as_str().unwrap_or_default().to_owned(),
                progress: p["progress"].as_f64().unwrap_or(0.).clamp(0., 1.) as f32,
                known: st != "asking",
                raw_id: p["rawId"]
                    .as_str()
                    .or_else(|| p["id"].as_str())
                    .unwrap_or_default()
                    .to_owned(),
            });
        }
    }
    None
}

/// Computes the target mode and capsule dimensions for the current island state.
pub(crate) fn compute_mode_and_target(
    has_ask: bool,
    ask_has_preview: bool,
    dragging: bool,
    drag_peer_count: usize,
    transferring: bool,
    has_otp: bool,
    has_completed: bool,
    hovered: bool,
    auto_hide: bool,
) -> (IslandMode, PillTarget) {
    if has_ask {
        let h = if ask_has_preview { 114. } else { 90. };
        return (
            IslandMode::IncomingAsk,
            PillTarget {
                width: 432.,
                height: h,
                radius: 26.,
                top: PILL_TOP_FLOAT,
            },
        );
    }
    if dragging {
        let count = drag_peer_count.clamp(1, MAX_DRAG_PEERS);
        let w = if drag_peer_count == 0 {
            304.
        } else {
            (48. + count as f32 * 88.).clamp(288., 496.)
        };
        let h = if drag_peer_count == 0 { 68. } else { 112. };
        return (
            IslandMode::DragDevices,
            PillTarget {
                width: w,
                height: h,
                radius: 26.,
                top: PILL_TOP_FLOAT,
            },
        );
    }
    if transferring {
        return (
            IslandMode::Transferring,
            PillTarget {
                width: 348.,
                height: 52.,
                radius: 26.,
                top: PILL_TOP_FLOAT,
            },
        );
    }
    if has_otp {
        return (
            IslandMode::OtpCard,
            PillTarget {
                width: 388.,
                height: 70.,
                radius: 24.,
                top: PILL_TOP_FLOAT,
            },
        );
    }
    if has_completed {
        return (
            IslandMode::Completed,
            PillTarget {
                width: 392.,
                height: 58.,
                radius: 26.,
                top: PILL_TOP_FLOAT,
            },
        );
    }
    if hovered {
        return (
            IslandMode::Hover,
            PillTarget {
                width: 288.,
                height: 46.,
                radius: 23.,
                top: PILL_TOP_FLOAT,
            },
        );
    }
    if auto_hide {
        (
            IslandMode::Idle,
            PillTarget {
                width: 96.,
                height: 6.,
                radius: 3.,
                top: 0.,
            },
        )
    } else {
        (
            IslandMode::Idle,
            PillTarget {
                width: 142.,
                height: 28.,
                radius: 14.,
                top: PILL_TOP_FLOAT,
            },
        )
    }
}

/// Physical pixel rectangle inside client space that receives mouse & drop input;
/// all other pixels on the transparent canvas return `HTTRANSPARENT`.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub(crate) struct HitRect {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

impl HitRect {
    pub fn from_logical(x: f32, y: f32, w: f32, h: f32, scale: f32, pad: f32) -> Self {
        let s = scale.max(0.5);
        Self {
            left: ((x - pad).max(0.) * s).floor() as i32,
            top: ((y - pad).max(0.) * s).floor() as i32,
            right: ((x + w + pad) * s).ceil() as i32,
            bottom: ((y + h + pad) * s).ceil() as i32,
        }
    }

    pub fn contains(self, x: i32, y: i32) -> bool {
        x >= self.left && x < self.right && y >= self.top && y < self.bottom
    }
}

#[cfg(windows)]
mod win_hit {
    use super::HitRect;
    use std::{
        collections::HashMap,
        sync::{Mutex, OnceLock},
    };
    use windows_sys::Win32::{
        Foundation::{HWND, LPARAM, LRESULT, POINT, WPARAM},
        UI::{
            Shell::{DefSubclassProc, RemoveWindowSubclass, SetWindowSubclass},
            WindowsAndMessaging::{
                HTCLIENT, HTTRANSPARENT, MA_NOACTIVATE, WM_MOUSEACTIVATE, WM_NCDESTROY,
                WM_NCHITTEST,
            },
        },
    };

    #[link(name = "user32")]
    unsafe extern "system" {
        fn ScreenToClient(hwnd: HWND, pt: *mut POINT) -> i32;
    }

    const SUBCLASS_ID: usize = 0x4E4B_4953; // "NKIS"

    fn map() -> &'static Mutex<HashMap<isize, HitRect>> {
        static MAP: OnceLock<Mutex<HashMap<isize, HitRect>>> = OnceLock::new();
        MAP.get_or_init(|| Mutex::new(HashMap::new()))
    }

    pub fn install(hwnd: isize, initial: HitRect) {
        if hwnd == 0 {
            return;
        }
        map().lock().unwrap_or_else(|e| e.into_inner()).insert(hwnd, initial);
        unsafe {
            SetWindowSubclass(hwnd as HWND, Some(island_proc), SUBCLASS_ID, 0);
        }
    }

    pub fn update(hwnd: isize, rect: HitRect) {
        if hwnd == 0 {
            return;
        }
        map().lock().unwrap_or_else(|e| e.into_inner()).insert(hwnd, rect);
    }

    pub fn remove(hwnd: isize) {
        if hwnd == 0 {
            return;
        }
        map().lock().unwrap_or_else(|e| e.into_inner()).remove(&hwnd);
        unsafe {
            RemoveWindowSubclass(hwnd as HWND, Some(island_proc), SUBCLASS_ID);
        }
    }

    unsafe extern "system" fn island_proc(
        hwnd: HWND,
        msg: u32,
        wp: WPARAM,
        lp: LPARAM,
        _id: usize,
        _data: usize,
    ) -> LRESULT {
        match msg {
            WM_NCHITTEST => {
                let mut pt = POINT {
                    x: (lp as i16) as i32,
                    y: ((lp >> 16) as i16) as i32,
                };
                unsafe {
                    let _ = ScreenToClient(hwnd, &mut pt);
                }
                let hit = map()
                    .lock()
                    .unwrap_or_else(|e| e.into_inner())
                    .get(&(hwnd as isize))
                    .copied()
                    .unwrap_or_default();
                if hit.contains(pt.x, pt.y) {
                    HTCLIENT as LRESULT
                } else {
                    HTTRANSPARENT as LRESULT
                }
            }
            WM_MOUSEACTIVATE => MA_NOACTIVATE as LRESULT,
            WM_NCDESTROY => {
                let key = hwnd as isize;
                map().lock().unwrap_or_else(|e| e.into_inner()).remove(&key);
                unsafe {
                    RemoveWindowSubclass(hwnd, Some(island_proc), SUBCLASS_ID);
                    DefSubclassProc(hwnd, msg, wp, lp)
                }
            }
            _ => unsafe { DefSubclassProc(hwnd, msg, wp, lp) },
        }
    }
}

fn load_preview_image(path: &str) -> Option<Arc<Image>> {
    let bytes = std::fs::read(path).ok()?;
    if bytes.len() > 8 * 1024 * 1024 {
        return None;
    }
    let fmt = if bytes.starts_with(&[0x89, b'P', b'N', b'G']) {
        ImageFormat::Png
    } else if bytes.starts_with(&[0xFF, 0xD8, 0xFF]) {
        ImageFormat::Jpeg
    } else if bytes.len() >= 12 && &bytes[..4] == b"RIFF" && &bytes[8..12] == b"WEBP" {
        ImageFormat::Webp
    } else if bytes.starts_with(b"GIF8") {
        ImageFormat::Gif
    } else {
        return None;
    };
    Some(Arc::new(Image::from_bytes(fmt, bytes)))
}

fn device_glyph(kind: &str) -> &'static str {
    match kind {
        "laptop" => "\u{e7f8}",
        "desktop" => "\u{e7f4}",
        "tablet" => "\u{e70a}",
        _ => "\u{e8ea}",
    }
}

fn protocol_color(protocol: &str) -> u32 {
    match protocol {
        "airdrop" => 0x38bdf8,
        "localsend" => 0x2dd4bf,
        "quickshare" => 0x60a5fa,
        "mta2" | "mtav1" => 0x34d399,
        "xiaomi" | "xiaomi-lyra" => 0xfb923c,
        "huaweishare" => 0xf87171,
        _ => 0xa78bfa,
    }
}

/// Top-center GPUI Neko Island window entity.
pub struct Island {
    parent: Ui,
    live: Option<live::Live>,
    state: live::Snapshot,
    demo: bool,
    still: bool,
    auto_hide: bool,
    hovered: bool,
    global_drag: bool,
    suppressed: bool,
    preview_until: Option<Instant>,
    preview_stage: usize,
    scale: f32,
    last_rect: nekodrop_win_shell::chrome::PixelRect,
    hwnd: isize,
    w_spring: Spring,
    h_spring: Spring,
    r_spring: Spring,
    top_spring: Spring,
    last_frame: Instant,
    prev_transfer: Option<ActiveSummary>,
    last_history_id: String,
    completed: Option<CompletedBanner>,
    copied_flash: Option<Instant>,
    dismissed_otps: HashSet<String>,
    previews: HashMap<String, Option<Arc<Image>>>,
}

impl Island {
    fn new(
        parent: Ui,
        state: live::Snapshot,
        scale: f32,
        last_rect: nekodrop_win_shell::chrome::PixelRect,
        hwnd: isize,
    ) -> Self {
        let auto_hide = state.neko_island_auto_hide;
        let (_, init) =
            compute_mode_and_target(false, false, false, 0, false, false, false, false, auto_hide);
        let last_history_id = state
            .history
            .first()
            .map(|r| r.id.clone())
            .unwrap_or_default();
        Self {
            live: parent.live.clone(),
            demo: parent.demo,
            still: parent.still || state.reduced_motion,
            auto_hide,
            parent,
            state,
            hovered: false,
            global_drag: false,
            suppressed: false,
            preview_until: None,
            preview_stage: 0,
            scale,
            last_rect,
            hwnd,
            w_spring: Spring::new(init.width),
            h_spring: Spring::new(init.height),
            r_spring: Spring::new(init.radius),
            top_spring: Spring::new(init.top),
            last_frame: Instant::now(),
            prev_transfer: None,
            last_history_id,
            completed: None,
            copied_flash: None,
            dismissed_otps: HashSet::new(),
            previews: HashMap::new(),
        }
    }

    fn dispatch(&self, action: live::Action) {
        if let Some(l) = &self.live {
            l.send(action);
        }
    }

    pub fn sync_snapshot(&mut self, next: live::Snapshot, cx: &mut Context<Self>) {
        self.still = self.parent.still || next.reduced_motion;
        self.auto_hide = next.neko_island_auto_hide;
        let prev_active = self.prev_transfer.clone();
        let next_active = find_active_transfer(&next.devices);

        // Detect completion when a previously active transfer finishes or a new history item lands.
        let newest = next.history.first().cloned();
        let newest_id = newest.as_ref().map(|r| r.id.clone()).unwrap_or_default();
        if !newest_id.is_empty() && newest_id != self.last_history_id {
            self.last_history_id = newest_id;
            if let Some(rec) = newest.filter(|r| !r.failed()) {
                let summary = if rec.is_link() {
                    TransferHistory::short_url_label(&rec.url)
                } else {
                    rec.name.clone()
                };
                self.completed = Some(CompletedBanner {
                    received: rec.is_received(),
                    peer: rec.peer.clone(),
                    summary,
                    record: Some(rec),
                    shown_at: Instant::now(),
                });
            }
        } else if let Some(prev) = prev_active.filter(|_| next_active.is_none()) {
            // Fallback banner if transfer ended cleanly without a separate history diff.
            if self.completed.is_none() {
                self.completed = Some(CompletedBanner {
                    received: prev.received,
                    peer: prev.peer,
                    summary: prev.status,
                    record: None,
                    shown_at: Instant::now(),
                });
            }
        }
        self.prev_transfer = next_active;

        // Prune dismissed OTPs that disappeared from active bars.
        let live_keys: HashSet<String> = next
            .bars
            .iter()
            .filter_map(|b| {
                let pid = b["pluginId"].as_str()?;
                let code = extract_bar_code(b["text"].as_str()?)?;
                Some(format!("{pid}:{code}"))
            })
            .collect();
        self.dismissed_otps.retain(|k| live_keys.contains(k));

        self.state = next;
        cx.notify();
    }

    pub fn set_global_drag(&mut self, active: bool, cx: &mut Context<Self>) {
        if self.global_drag != active {
            self.global_drag = active;
            cx.notify();
        }
    }

    pub fn set_suppressed(&mut self, suppressed: bool, cx: &mut Context<Self>) {
        if self.suppressed != suppressed {
            self.suppressed = suppressed;
            #[cfg(windows)]
            {
                let (rect, scale) = nekodrop_win_shell::chrome::primary_monitor_top_rect(
                    CANVAS_W,
                    CANVAS_H,
                );
                self.scale = scale;
                self.last_rect = rect;
                nekodrop_win_shell::chrome::position_island_window(
                    self.hwnd,
                    rect,
                    !suppressed,
                );
            }
            cx.notify();
        }
    }

    pub fn realign_monitor(&mut self, cx: &mut Context<Self>) {
        #[cfg(windows)]
        {
            let (rect, scale) =
                nekodrop_win_shell::chrome::primary_monitor_top_rect(CANVAS_W, CANVAS_H);
            if rect != self.last_rect || (scale - self.scale).abs() > 0.01 {
                self.scale = scale;
                self.last_rect = rect;
                nekodrop_win_shell::chrome::position_island_window(
                    self.hwnd,
                    rect,
                    !self.suppressed,
                );
                cx.notify();
            }
        }
        #[cfg(not(windows))]
        let _ = cx;
    }

    pub fn trigger_preview(&mut self, cx: &mut Context<Self>) {
        self.preview_stage = (self.preview_stage + 1) % 3;
        self.preview_until = Some(Instant::now() + PREVIEW_HOLD);
        cx.notify();
    }

    fn preview_active(&mut self) -> bool {
        if let Some(until) = self.preview_until {
            if Instant::now() < until {
                return true;
            }
            self.preview_until = None;
        }
        false
    }

    fn preview_image(&mut self, path: &str) -> Option<Arc<Image>> {
        if path.is_empty() {
            return None;
        }
        if let Some(cached) = self.previews.get(path) {
            return cached.clone();
        }
        if self.previews.len() >= 8 {
            self.previews.clear();
        }
        let img = load_preview_image(path);
        self.previews.insert(path.to_owned(), img.clone());
        img
    }

    fn render_idle(&self, auto_hide: bool, cx: &mut Context<Self>) -> AnyElement {
        if auto_hide {
            return div()
                .size_full()
                .flex()
                .items_center()
                .justify_center()
                .child(
                    div()
                        .w(px(36.))
                        .h(px(3.))
                        .rounded_full()
                        .bg(island_rgba(ISLAND_TEXT, 0.35)),
                )
                .into_any_element();
        }
        let online = self.state.online || self.demo || self.state.wifi["lanOnly"] == true;
        let dot = if online { ISLAND_TEAL } else { ISLAND_AMBER };
        let peers = select_drag_peers(&linked::cards(
            &self.state.links,
            &self.state.devices,
            &self.state.ignored_links,
        ))
        .len();
        let caption = if peers > 0 {
            format!("nekodrop · {peers}")
        } else {
            "nekodrop".to_owned()
        };
        div()
            .id("island-idle")
            .size_full()
            .px(px(12.))
            .flex()
            .items_center()
            .justify_between()
            .cursor_pointer()
            .on_click(cx.listener(|s, _, _, cx| {
                s.parent.open_tab(Page::Main, None, cx);
                cx.activate(true);
            }))
            .child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(7.))
                    .child(
                        div()
                            .w(px(7.))
                            .h(px(7.))
                            .rounded_full()
                            .bg(gpui::rgb(dot)),
                    )
                    .child(
                        div()
                            .text_size(px(11.5))
                            .font_weight(FontWeight::MEDIUM)
                            .text_color(gpui::rgb(ISLAND_TEXT))
                            .whitespace_nowrap()
                            .child(caption),
                    ),
            )
            .child(
                div()
                    .font_family(icon_face())
                    .text_size(px(11.))
                    .text_color(gpui::rgb(ISLAND_MUTED))
                    .child("\u{e701}"),
            )
            .into_any_element()
    }

    fn render_hover(&self, cx: &mut Context<Self>) -> AnyElement {
        let online = self.state.online || self.demo || self.state.wifi["lanOnly"] == true;
        let dot = if online { ISLAND_TEAL } else { ISLAND_AMBER };
        let cards = linked::cards(
            &self.state.links,
            &self.state.devices,
            &self.state.ignored_links,
        );
        let peer_count = select_drag_peers(&cards).len();
        let subtitle = if peer_count > 0 {
            format!("{} · {}", L::t("island.ready"), peer_count)
        } else {
            L::t("island.ready")
        };
        div()
            .size_full()
            .px(px(14.))
            .flex()
            .items_center()
            .justify_between()
            .gap(px(10.))
            .child(
                div()
                    .id("island-hover-open")
                    .flex()
                    .items_center()
                    .gap(px(9.))
                    .flex_1()
                    .min_w_0()
                    .cursor_pointer()
                    .on_click(cx.listener(|s, _, _, cx| {
                        s.parent.open_tab(Page::Main, None, cx);
                        cx.activate(true);
                    }))
                    .child(
                        div()
                            .w(px(8.))
                            .h(px(8.))
                            .rounded_full()
                            .bg(gpui::rgb(dot)),
                    )
                    .child(
                        div()
                            .text_size(px(12.))
                            .font_weight(FontWeight::MEDIUM)
                            .text_color(gpui::rgb(ISLAND_TEXT))
                            .truncate()
                            .child(subtitle),
                    ),
            )
            .child(
                div()
                    .id("island-hover-panel")
                    .px(px(10.))
                    .py(px(5.))
                    .rounded_full()
                    .bg(gpui::rgb(ISLAND_SURFACE_HI))
                    .hover(|s| s.bg(gpui::rgb(ISLAND_TEAL)))
                    .cursor_pointer()
                    .text_size(px(11.))
                    .font_weight(FontWeight::MEDIUM)
                    .text_color(gpui::rgb(ISLAND_TEXT))
                    .whitespace_nowrap()
                    .child(L::t("island.open"))
                    .on_click(cx.listener(|s, _, _, cx| {
                        s.parent.open_tab(Page::Main, None, cx);
                        cx.activate(true);
                    })),
            )
            .into_any_element()
    }

    fn render_drag_devices(&self, peers: &[Value], cx: &mut Context<Self>) -> AnyElement {
        let header = if peers.is_empty() {
            L::t("island.searching")
        } else {
            L::t("island.dragHint")
        };
        let mut row = div()
            .w_full()
            .flex()
            .items_center()
            .justify_center()
            .gap(px(8.));

        for (i, peer) in peers.iter().enumerate() {
            let id = peer["id"].as_str().unwrap_or_default().to_owned();
            let group = peer["group"].as_str().map(str::to_owned);
            let name = peer["name"].as_str().unwrap_or("Device").to_owned();
            let proto = peer["protocol"].as_str().unwrap_or("airdrop");
            let kind = peer["deviceKind"].as_str().unwrap_or("phone");
            let accent = protocol_color(proto);
            let drop_id = id.clone();
            let drop_group = group.clone();
            let tile = div()
                .id(("island-peer", i))
                .w(px(78.))
                .h(px(64.))
                .rounded(px(14.))
                .bg(gpui::rgb(ISLAND_SURFACE))
                .border_1()
                .border_color(island_rgba(ISLAND_TEXT, 0.10))
                .flex()
                .flex_col()
                .items_center()
                .justify_center()
                .gap(px(4.))
                .px(px(6.))
                .cursor_pointer()
                .hover(|s| {
                    s.bg(gpui::rgb(ISLAND_SURFACE_HI))
                        .border_color(gpui::rgb(ISLAND_TEAL))
                })
                .drag_over::<ExternalPaths>(move |s, _, _, _| {
                    s.bg(island_rgba(ISLAND_TEAL, 0.28))
                        .border_color(gpui::rgb(ISLAND_TEAL))
                })
                .on_drop(cx.listener(move |s, drop: &ExternalPaths, _, cx| {
                    cx.stop_propagation();
                    let files = Ui::paths(drop);
                    if files.is_empty() {
                        return;
                    }
                    s.global_drag = false;
                    if let Some(gid) = &drop_group {
                        let mut p = s.parent.clone();
                        p.link_send(gid.clone(), Some(files));
                        p.open_tab(Page::Send, None, cx);
                        cx.activate(true);
                    } else {
                        s.dispatch(live::Action::Transfer(
                            "send_to_devices",
                            json!({"deviceIds": [drop_id], "files": files}),
                        ));
                    }
                    cx.notify();
                }))
                .child(
                    div()
                        .w(px(28.))
                        .h(px(28.))
                        .rounded_full()
                        .bg(island_rgba(accent, 0.22))
                        .flex()
                        .items_center()
                        .justify_center()
                        .font_family(icon_face())
                        .text_size(px(14.))
                        .text_color(gpui::rgb(accent))
                        .child(device_glyph(kind)),
                )
                .child(
                    div()
                        .w_full()
                        .text_center()
                        .text_size(px(11.))
                        .font_weight(FontWeight::MEDIUM)
                        .text_color(gpui::rgb(ISLAND_TEXT))
                        .truncate()
                        .child(name),
                );
            row = row.child(tile);
        }

        let sole_peer = (peers.len() == 1 && peers[0]["group"].is_null())
            .then(|| peers[0]["id"].as_str().unwrap_or_default().to_owned())
            .filter(|id| !id.is_empty());

        div()
            .id("island-drag-root")
            .size_full()
            .px(px(16.))
            .py(px(10.))
            .flex()
            .flex_col()
            .items_center()
            .justify_center()
            .gap(px(8.))
            .on_drop(cx.listener(move |s, drop: &ExternalPaths, _, cx| {
                let files = Ui::paths(drop);
                if files.is_empty() {
                    return;
                }
                s.global_drag = false;
                if let Some(target) = &sole_peer {
                    s.dispatch(live::Action::Transfer(
                        "send_to_devices",
                        json!({"deviceIds": [target], "files": files}),
                    ));
                } else {
                    s.dispatch(live::Action::Stage(files));
                    s.parent.open_tab(Page::Send, None, cx);
                    cx.activate(true);
                }
                cx.notify();
            }))
            .child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(6.))
                    .child(
                        div()
                            .w(px(6.))
                            .h(px(6.))
                            .rounded_full()
                            .bg(gpui::rgb(ISLAND_TEAL)),
                    )
                    .child(
                        div()
                            .text_size(px(11.5))
                            .font_weight(FontWeight::MEDIUM)
                            .text_color(gpui::rgb(ISLAND_MUTED))
                            .child(header),
                    ),
            )
            .when(!peers.is_empty(), |d| d.child(row))
            .into_any_element()
    }

    fn render_incoming_ask(&mut self, peer: &Value, cx: &mut Context<Self>) -> AnyElement {
        let ask = &peer["ask"];
        let req_id = ask["id"].as_str().unwrap_or_default().to_owned();
        let sender = ask["sender"]
            .as_str()
            .filter(|s| !s.is_empty())
            .or_else(|| peer["name"].as_str())
            .unwrap_or("iPhone")
            .to_owned();
        let what = ask["what"].as_str().unwrap_or_default().to_owned();
        let proto = ask["protocol"]
            .as_str()
            .or_else(|| peer["protocol"].as_str())
            .unwrap_or("airdrop");
        let proto_label = peer["protocolLabel"]
            .as_str()
            .filter(|s| !s.is_empty())
            .unwrap_or("AirDrop")
            .to_owned();
        let kind = peer["deviceKind"].as_str().unwrap_or("phone");
        let total_bytes = ask["totalBytes"].as_u64().unwrap_or(0);
        let size_str = TransferRecord::format_bytes(total_bytes);
        let detail = if size_str.is_empty() {
            what
        } else if what.is_empty() {
            size_str
        } else {
            format!("{what} · {size_str}")
        };
        let preview_path = ask["previewPath"].as_str().unwrap_or_default().to_owned();
        let preview_img = self.preview_image(&preview_path);
        let accent = protocol_color(proto);

        let left_visual = if let Some(image) = preview_img {
            div()
                .w(px(58.))
                .h(px(58.))
                .rounded(px(14.))
                .overflow_hidden()
                .border_1()
                .border_color(island_rgba(ISLAND_TEXT, 0.16))
                .child(img(image).size_full().object_fit(ObjectFit::Cover))
        } else {
            div()
                .w(px(46.))
                .h(px(46.))
                .rounded(px(14.))
                .bg(island_rgba(accent, 0.2))
                .border_1()
                .border_color(island_rgba(accent, 0.45))
                .flex()
                .items_center()
                .justify_center()
                .font_family(icon_face())
                .text_size(px(20.))
                .text_color(gpui::rgb(accent))
                .child(device_glyph(kind))
        };

        let accept_id = req_id.clone();
        let decline_id = req_id;
        div()
            .size_full()
            .px(px(16.))
            .py(px(12.))
            .flex()
            .items_center()
            .gap(px(12.))
            .child(left_visual)
            .child(
                div()
                    .flex_1()
                    .min_w_0()
                    .flex()
                    .flex_col()
                    .gap(px(3.))
                    .child(
                        div()
                            .flex()
                            .items_center()
                            .gap(px(6.))
                            .child(
                                div()
                                    .text_size(px(13.5))
                                    .font_weight(FontWeight::SEMIBOLD)
                                    .text_color(gpui::rgb(ISLAND_TEXT))
                                    .truncate()
                                    .child(sender),
                            )
                            .child(
                                div()
                                    .px(px(6.))
                                    .py(px(1.))
                                    .rounded_full()
                                    .bg(island_rgba(accent, 0.22))
                                    .text_size(px(10.))
                                    .font_weight(FontWeight::MEDIUM)
                                    .text_color(gpui::rgb(accent))
                                    .whitespace_nowrap()
                                    .child(proto_label),
                            ),
                    )
                    .child(
                        div()
                            .text_size(px(11.5))
                            .text_color(gpui::rgb(ISLAND_MUTED))
                            .truncate()
                            .child(detail),
                    ),
            )
            .child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(8.))
                    .child(
                        div()
                            .id("island-ask-decline")
                            .w(px(34.))
                            .h(px(34.))
                            .rounded_full()
                            .bg(gpui::rgb(ISLAND_SURFACE_HI))
                            .hover(|s| s.bg(island_rgba(ISLAND_RED, 0.85)))
                            .cursor_pointer()
                            .flex()
                            .items_center()
                            .justify_center()
                            .font_family(icon_face())
                            .text_size(px(12.))
                            .text_color(gpui::rgb(ISLAND_TEXT))
                            .child("\u{e711}")
                            .on_click(cx.listener(move |s, _, _, cx| {
                                if s.demo {
                                    s.preview_until = None;
                                } else {
                                    s.dispatch(live::Action::Transfer(
                                        "answer_incoming",
                                        json!({"requestId": decline_id, "accept": false}),
                                    ));
                                }
                                cx.notify();
                            })),
                    )
                    .child(
                        div()
                            .id("island-ask-accept")
                            .px(px(14.))
                            .h(px(34.))
                            .rounded_full()
                            .bg(gpui::rgb(ISLAND_TEAL))
                            .hover(|s| s.bg(gpui::rgb(ISLAND_GREEN)))
                            .cursor_pointer()
                            .flex()
                            .items_center()
                            .justify_center()
                            .text_size(px(12.))
                            .font_weight(FontWeight::SEMIBOLD)
                            .text_color(gpui::rgb(0x051412))
                            .whitespace_nowrap()
                            .child(L::t("accept"))
                            .on_click(cx.listener(move |s, _, _, cx| {
                                if s.demo {
                                    s.preview_until = None;
                                } else {
                                    s.dispatch(live::Action::Transfer(
                                        "answer_incoming",
                                        json!({"requestId": accept_id, "accept": true}),
                                    ));
                                }
                                cx.notify();
                            })),
                    ),
            )
            .into_any_element()
    }

    fn render_transferring(&self, active: &ActiveSummary, cx: &mut Context<Self>) -> AnyElement {
        let arrow = if active.received { "\u{e896}" } else { "\u{e898}" };
        let accent = if active.received { ISLAND_GREEN } else { ISLAND_TEAL };
        let pct_text = if active.known {
            format!("{}%", (active.progress * 100.).round() as u32)
        } else {
            "…".to_owned()
        };
        let fill_w = if active.known {
            (active.progress.clamp(0.04, 1.) * 96.).round()
        } else {
            42.
        };
        let raw_id = active.raw_id.clone();
        let can_cancel = !active.received && !raw_id.is_empty();
        div()
            .id("island-transfer")
            .size_full()
            .px(px(14.))
            .flex()
            .items_center()
            .gap(px(10.))
            .child(
                div()
                    .w(px(28.))
                    .h(px(28.))
                    .rounded_full()
                    .bg(island_rgba(accent, 0.2))
                    .flex()
                    .items_center()
                    .justify_center()
                    .font_family(icon_face())
                    .text_size(px(13.))
                    .text_color(gpui::rgb(accent))
                    .child(arrow),
            )
            .child(
                div()
                    .flex_1()
                    .min_w_0()
                    .flex()
                    .flex_col()
                    .gap(px(2.))
                    .child(
                        div()
                            .text_size(px(12.))
                            .font_weight(FontWeight::SEMIBOLD)
                            .text_color(gpui::rgb(ISLAND_TEXT))
                            .truncate()
                            .child(active.peer.clone()),
                    )
                    .child(
                        numeric(
                            div()
                                .text_size(px(10.5))
                                .text_color(gpui::rgb(ISLAND_MUTED))
                                .truncate()
                                .child(active.status.clone()),
                        ),
                    ),
            )
            .child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(8.))
                    .child(
                        div()
                            .flex()
                            .flex_col()
                            .items_end()
                            .gap(px(4.))
                            .child(numeric(
                                div()
                                    .text_size(px(11.5))
                                    .font_weight(FontWeight::SEMIBOLD)
                                    .text_color(gpui::rgb(accent))
                                    .child(pct_text),
                            ))
                            .child(
                                div()
                                    .w(px(96.))
                                    .h(px(4.))
                                    .rounded_full()
                                    .bg(island_rgba(ISLAND_TEXT, 0.14))
                                    .overflow_hidden()
                                    .child(
                                        div()
                                            .w(px(fill_w))
                                            .h_full()
                                            .rounded_full()
                                            .bg(gpui::rgb(accent)),
                                    ),
                            ),
                    )
                    .when(can_cancel, |d| {
                        d.child(
                            div()
                                .id("island-cancel-tx")
                                .w(px(24.))
                                .h(px(24.))
                                .rounded_full()
                                .bg(gpui::rgb(ISLAND_SURFACE_HI))
                                .hover(|s| s.bg(island_rgba(ISLAND_RED, 0.8)))
                                .cursor_pointer()
                                .flex()
                                .items_center()
                                .justify_center()
                                .font_family(icon_face())
                                .text_size(px(9.))
                                .text_color(gpui::rgb(ISLAND_TEXT))
                                .child("\u{e711}")
                                .on_click(cx.listener(move |s, _, _, _| {
                                    s.dispatch(live::Action::Transfer(
                                        "arm_or_cancel_transfer",
                                        json!({"deviceId": raw_id}),
                                    ));
                                })),
                        )
                    }),
            )
            .into_any_element()
    }

    fn render_otp(&self, otp: &OtpBarInfo, cx: &mut Context<Self>) -> AnyElement {
        let code_display = format_otp_display(&otp.code);
        let copied_now = otp.copied
            || self
                .copied_flash
                .is_some_and(|t| t.elapsed() < Duration::from_secs(2));
        let subtitle = if copied_now {
            format!("{} · {}", otp.sender, L::t("island.copied"))
        } else {
            otp.sender.clone()
        };
        let copy_pid = otp.plugin_id.clone();
        let copy_act = otp.copy_action_id.clone();
        let copy_code = otp.code.clone();
        let dismiss_pid = otp.plugin_id.clone();
        let dismiss_act = otp.dismiss_action_id.clone();
        let dismiss_key = format!("{}:{}", otp.plugin_id, otp.code);

        div()
            .size_full()
            .px(px(16.))
            .py(px(10.))
            .flex()
            .items_center()
            .gap(px(12.))
            .child(
                div()
                    .w(px(36.))
                    .h(px(36.))
                    .rounded(px(12.))
                    .bg(island_rgba(ISLAND_TEAL, 0.22))
                    .border_1()
                    .border_color(island_rgba(ISLAND_TEAL, 0.45))
                    .flex()
                    .items_center()
                    .justify_center()
                    .font_family(icon_face())
                    .text_size(px(16.))
                    .text_color(gpui::rgb(ISLAND_TEAL))
                    .child("\u{e8bd}"),
            )
            .child(
                div()
                    .flex_1()
                    .min_w_0()
                    .flex()
                    .flex_col()
                    .gap(px(2.))
                    .child(numeric(
                        div()
                            .text_size(px(18.))
                            .font_weight(FontWeight::BOLD)
                            .text_color(gpui::rgb(ISLAND_TEXT))
                            .whitespace_nowrap()
                            .child(code_display),
                    ))
                    .child(
                        div()
                            .text_size(px(11.))
                            .text_color(gpui::rgb(if copied_now { ISLAND_TEAL } else { ISLAND_MUTED }))
                            .truncate()
                            .child(subtitle),
                    ),
            )
            .child(
                div()
                    .flex()
                    .items_center()
                    .gap(px(6.))
                    .child(
                        div()
                            .id("island-otp-copy")
                            .px(px(12.))
                            .h(px(30.))
                            .rounded_full()
                            .bg(gpui::rgb(ISLAND_TEAL))
                            .hover(|s| s.bg(gpui::rgb(ISLAND_GREEN)))
                            .cursor_pointer()
                            .flex()
                            .items_center()
                            .justify_center()
                            .text_size(px(11.5))
                            .font_weight(FontWeight::SEMIBOLD)
                            .text_color(gpui::rgb(0x051412))
                            .whitespace_nowrap()
                            .child(L::t("island.copy"))
                            .on_click(cx.listener(move |s, _, _, cx| {
                                let _ = nekodrop_win_shell::clipboard::set_clipboard_text(&copy_code);
                                if let Some(aid) = &copy_act {
                                    s.dispatch(live::Action::PluginAction(json!({
                                        "source": "bar",
                                        "pluginId": copy_pid,
                                        "actionId": aid,
                                    })));
                                }
                                s.copied_flash = Some(Instant::now());
                                cx.notify();
                            })),
                    )
                    .child(
                        div()
                            .id("island-otp-dismiss")
                            .w(px(28.))
                            .h(px(28.))
                            .rounded_full()
                            .bg(gpui::rgb(ISLAND_SURFACE_HI))
                            .hover(|s| s.bg(island_rgba(ISLAND_TEXT, 0.22)))
                            .cursor_pointer()
                            .flex()
                            .items_center()
                            .justify_center()
                            .font_family(icon_face())
                            .text_size(px(10.))
                            .text_color(gpui::rgb(ISLAND_MUTED))
                            .child("\u{e711}")
                            .on_click(cx.listener(move |s, _, _, cx| {
                                s.dismissed_otps.insert(dismiss_key.clone());
                                if s.demo {
                                    s.preview_until = None;
                                } else if let Some(aid) = &dismiss_act {
                                    s.dispatch(live::Action::PluginAction(json!({
                                        "source": "bar",
                                        "pluginId": dismiss_pid,
                                        "actionId": aid,
                                    })));
                                }
                                cx.notify();
                            })),
                    ),
            )
            .into_any_element()
    }

    fn render_completed(&self, done: &CompletedBanner, cx: &mut Context<Self>) -> AnyElement {
        let title = if done.received {
            format!("{} · {}", L::t("island.received"), done.peer)
        } else {
            format!("{} · {}", L::t("island.sent"), done.peer)
        };
        let open_rec = done.record.clone();
        let copy_rec = done.record.clone();
        let can_actions = done.received && done.record.is_some();
        div()
            .size_full()
            .px(px(14.))
            .flex()
            .items_center()
            .gap(px(10.))
            .child(
                div()
                    .w(px(28.))
                    .h(px(28.))
                    .rounded_full()
                    .bg(island_rgba(ISLAND_GREEN, 0.22))
                    .flex()
                    .items_center()
                    .justify_center()
                    .font_family(icon_face())
                    .text_size(px(13.))
                    .text_color(gpui::rgb(ISLAND_GREEN))
                    .child("\u{e73e}"),
            )
            .child(
                div()
                    .flex_1()
                    .min_w_0()
                    .flex()
                    .flex_col()
                    .gap(px(2.))
                    .child(
                        div()
                            .text_size(px(12.))
                            .font_weight(FontWeight::SEMIBOLD)
                            .text_color(gpui::rgb(ISLAND_TEXT))
                            .truncate()
                            .child(title),
                    )
                    .child(
                        div()
                            .text_size(px(10.5))
                            .text_color(gpui::rgb(ISLAND_MUTED))
                            .truncate()
                            .child(done.summary.clone()),
                    ),
            )
            .when(can_actions, |d| {
                d.child(
                    div()
                        .flex()
                        .items_center()
                        .gap(px(6.))
                        .child(
                            div()
                                .id("island-done-open")
                                .px(px(10.))
                                .h(px(26.))
                                .rounded_full()
                                .bg(gpui::rgb(ISLAND_SURFACE_HI))
                                .hover(|s| s.bg(gpui::rgb(ISLAND_TEAL)))
                                .cursor_pointer()
                                .flex()
                                .items_center()
                                .text_size(px(11.))
                                .font_weight(FontWeight::MEDIUM)
                                .text_color(gpui::rgb(ISLAND_TEXT))
                                .whitespace_nowrap()
                                .child(L::t("island.open"))
                                .on_click(cx.listener(move |s, _, _, cx| {
                                    if let Some(rec) = &open_rec {
                                        if rec.is_link() {
                                            cx.open_url(&rec.url);
                                        } else if let Some(first) = rec.paths.first() {
                                            cx.open_with_system(std::path::Path::new(first));
                                        }
                                    }
                                    s.completed = None;
                                    cx.notify();
                                })),
                        )
                        .child(
                            div()
                                .id("island-done-copy")
                                .px(px(10.))
                                .h(px(26.))
                                .rounded_full()
                                .bg(gpui::rgb(ISLAND_SURFACE_HI))
                                .hover(|s| s.bg(gpui::rgb(ISLAND_TEAL)))
                                .cursor_pointer()
                                .flex()
                                .items_center()
                                .text_size(px(11.))
                                .font_weight(FontWeight::MEDIUM)
                                .text_color(gpui::rgb(ISLAND_TEXT))
                                .whitespace_nowrap()
                                .child(L::t("island.copy"))
                                .on_click(cx.listener(move |s, _, _, cx| {
                                    if let Some(rec) = copy_rec.clone() {
                                        std::thread::spawn(move || {
                                            let paths: Vec<PathBuf> =
                                                rec.paths.iter().map(PathBuf::from).collect();
                                            let _ = nekodrop_win_shell::clipboard::set_clipboard_dual(
                                                &paths,
                                                rec.is_link().then_some(&rec.url),
                                                true,
                                            );
                                        });
                                    }
                                    s.completed = None;
                                    cx.notify();
                                })),
                        ),
                )
            })
            .into_any_element()
    }
}

impl Render for Island {
    fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
        // Expire completion banner unless user is actively hovering the island.
        if let Some(done) = &self.completed {
            if !self.hovered && done.shown_at.elapsed() >= COMPLETE_HOLD {
                self.completed = None;
            }
        }

        let previewing = self.preview_active();
        let cards = linked::cards(
            &self.state.links,
            &self.state.devices,
            &self.state.ignored_links,
        );
        let drag_peers = select_drag_peers(&cards);
        let mut ask = find_incoming_ask(&self.state.devices);
        let active = find_active_transfer(&self.state.devices);
        let mut otp = detect_otp_bar(&self.state.bars, &self.dismissed_otps);

        // Preview showcase cycles cleanly between Incoming Ask, OTP card, and Drag peers.
        let mut preview_drag = false;
        if previewing && ask.is_none() && active.is_none() && otp.is_none() && !self.global_drag {
            match self.preview_stage {
                0 => {
                    ask = Some(json!({
                        "name": "iPhone 16 Pro",
                        "protocol": "airdrop",
                        "protocolLabel": "AirDrop",
                        "deviceKind": "phone",
                        "ask": {
                            "id": "preview-ask",
                            "sender": "iPhone 16 Pro",
                            "what": "IMG_2048.HEIC",
                            "totalBytes": 4_200_000,
                            "protocol": "airdrop",
                            "receiving": false
                        }
                    }));
                }
                1 => {
                    otp = Some(OtpBarInfo {
                        plugin_id: "plugin:preview.ancs-otp".into(),
                        plugin_name: "ANCS OTP".into(),
                        code: "492013".into(),
                        sender: "iPhone · Apple ID".into(),
                        copied: true,
                        copy_action_id: None,
                        dismiss_action_id: None,
                        raw_text: "验证码 492013 · 已复制".into(),
                    });
                }
                _ => {
                    preview_drag = true;
                }
            }
        }

        let ask_has_preview = ask.as_ref().is_some_and(|p| {
            p["ask"]["previewPath"]
                .as_str()
                .is_some_and(|s| !s.is_empty() && std::path::Path::new(s).is_file())
        });
        let dragging = self.global_drag || preview_drag;
        let (mode, target) = compute_mode_and_target(
            ask.is_some(),
            ask_has_preview,
            dragging,
            drag_peers.len(),
            active.is_some(),
            otp.is_some(),
            self.completed.is_some(),
            self.hovered,
            self.auto_hide,
        );

        let now = Instant::now();
        let dt = now.saturating_duration_since(self.last_frame).as_secs_f32();
        self.last_frame = now;

        self.w_spring.set_target(target.width, self.still);
        self.h_spring.set_target(target.height, self.still);
        self.r_spring.set_target(target.radius, self.still);
        self.top_spring.set_target(target.top, self.still);

        let animating = self.w_spring.step(dt, self.still)
            | self.h_spring.step(dt, self.still)
            | self.r_spring.step(dt, self.still)
            | self.top_spring.step(dt, self.still);

        let cur_w = self.w_spring.value.clamp(72., CANVAS_W - 8.);
        let cur_h = self.h_spring.value.clamp(6., CANVAS_H - 12.);
        let cur_r = self.r_spring.value.clamp(3., cur_h * 0.5);
        let cur_top = self.top_spring.value.clamp(0., 24.);
        let cur_x = ((CANVAS_W - cur_w) * 0.5).max(4.);

        // Keep Win32 hit-test rect synchronized with the live animated pill bounds.
        #[cfg(windows)]
        {
            let pad = if self.auto_hide && mode == IslandMode::Idle {
                10.
            } else if dragging {
                16.
            } else {
                4.
            };
            win_hit::update(
                self.hwnd,
                HitRect::from_logical(cur_x, cur_top, cur_w, cur_h, self.scale, pad),
            );
        }

        if animating || self.completed.is_some() || previewing {
            w.request_animation_frame();
        }

        let body = match mode {
            IslandMode::IncomingAsk => {
                if let Some(peer) = ask.as_ref() {
                    self.render_incoming_ask(peer, cx)
                } else {
                    div().into_any_element()
                }
            }
            IslandMode::DragDevices => self.render_drag_devices(&drag_peers, cx),
            IslandMode::Transferring => {
                if let Some(info) = active.as_ref() {
                    self.render_transferring(info, cx)
                } else {
                    div().into_any_element()
                }
            }
            IslandMode::OtpCard => {
                if let Some(info) = otp.as_ref() {
                    self.render_otp(info, cx)
                } else {
                    div().into_any_element()
                }
            }
            IslandMode::Completed => {
                if let Some(done) = self.completed.as_ref() {
                    self.render_completed(done, cx)
                } else {
                    div().into_any_element()
                }
            }
            IslandMode::Hover => self.render_hover(cx),
            IslandMode::Idle => self.render_idle(self.auto_hide, cx),
        };

        let pill = div()
            .id("neko-island-pill")
            .absolute()
            .left(px(cur_x))
            .top(px(cur_top))
            .w(px(cur_w))
            .h(px(cur_h))
            .rounded(px(cur_r))
            .bg(island_rgba(
                ISLAND_BG,
                if self.auto_hide && mode == IslandMode::Idle {
                    0.78
                } else {
                    0.95
                },
            ))
            .border_1()
            .border_color(island_rgba(
                ISLAND_TEXT,
                if dragging { 0.24 } else { 0.14 },
            ))
            .overflow_hidden()
            .shadow(vec![
                BoxShadow {
                    color: Hsla {
                        h: 0.,
                        s: 0.,
                        l: 0.,
                        a: 0.42,
                    },
                    offset: point(px(0.), px(8.)),
                    blur_radius: px(24.),
                    spread_radius: px(0.),
                },
                BoxShadow {
                    color: Hsla {
                        h: 0.,
                        s: 0.,
                        l: 0.,
                        a: 0.22,
                    },
                    offset: point(px(0.), px(2.)),
                    blur_radius: px(6.),
                    spread_radius: px(0.),
                },
            ])
            .on_hover(cx.listener(|s, on: &bool, _, cx| {
                if s.hovered != *on {
                    s.hovered = *on;
                    cx.notify();
                }
            }))
            .drag_over::<ExternalPaths>(|s, _, _, _| s.border_color(gpui::rgb(ISLAND_TEAL)))
            .child(body);

        div()
            .relative()
            .w(px(CANVAS_W))
            .h(px(CANVAS_H))
            .bg(island_rgba(0, 0.))
            .child(pill)
    }
}

pub fn handle(cx: &App) -> Option<WindowHandle<Island>> {
    cx.windows()
        .iter()
        .filter_map(|h| h.downcast::<Island>())
        .next()
}

pub fn is_open(cx: &App) -> bool {
    handle(cx).is_some()
}

pub fn is_previewing(cx: &App) -> bool {
    handle(cx).is_some_and(|h| {
        h.read(cx)
            .is_ok_and(|s| s.preview_until.is_some_and(|until| Instant::now() < until))
    })
}

pub fn open(parent: &Ui, cx: &mut App) {
    if is_open(cx) {
        return;
    }
    #[cfg(windows)]
    let (target_rect, scale) =
        nekodrop_win_shell::chrome::primary_monitor_top_rect(CANVAS_W, CANVAS_H);
    #[cfg(not(windows))]
    let (target_rect, scale) = (
        nekodrop_win_shell::chrome::PixelRect {
            left: 700,
            top: 0,
            right: 700 + CANVAS_W as i32,
            bottom: CANVAS_H as i32,
        },
        1.0f32,
    );

    let bounds = Bounds::new(
        point(
            px(target_rect.left as f32 / scale),
            px(target_rect.top as f32 / scale),
        ),
        size(px(CANVAS_W), px(CANVAS_H)),
    );
    let owner = parent.clone();
    let initial = parent.state.clone();
    let _ = cx.open_window(
        WindowOptions {
            window_bounds: Some(WindowBounds::Windowed(bounds)),
            titlebar: None,
            kind: WindowKind::PopUp,
            focus: false,
            show: true,
            is_resizable: false,
            is_minimizable: false,
            ..Default::default()
        },
        move |win, cx| {
            win.set_background_appearance(WindowBackgroundAppearance::Transparent);
            let hwnd = placement::handle(win);
            #[cfg(windows)]
            {
                nekodrop_win_shell::chrome::configure_island_window(hwnd);
                nekodrop_win_shell::chrome::position_island_window(hwnd, target_rect, true);
                let (_, init) = compute_mode_and_target(
                    false,
                    false,
                    false,
                    0,
                    false,
                    false,
                    false,
                    false,
                    initial.neko_island_auto_hide,
                );
                let (x, y, w, h) = init.rect();
                win_hit::install(hwnd, HitRect::from_logical(x, y, w, h, scale, 8.));
            }
            cx.new(|_| Island::new(owner, initial, scale, target_rect, hwnd))
        },
    );
}

pub fn close(cx: &mut App) {
    if let Some(h) = handle(cx) {
        let _ = h.update(cx, |s, w, _| {
            #[cfg(windows)]
            win_hit::remove(s.hwnd);
            w.remove_window();
        });
    }
}

pub fn sync(state: &live::Snapshot, cx: &mut App) {
    if let Some(h) = handle(cx) {
        let next = state.clone();
        let _ = h.update(cx, |s, _, cx| s.sync_snapshot(next, cx));
    }
}

pub fn set_global_drag(active: bool, cx: &mut App) {
    if let Some(h) = handle(cx) {
        let _ = h.update(cx, |s, _, cx| s.set_global_drag(active, cx));
    }
}

pub fn set_suppressed(suppressed: bool, cx: &mut App) {
    if let Some(h) = handle(cx) {
        let _ = h.update(cx, |s, _, cx| s.set_suppressed(suppressed, cx));
    }
}

pub fn realign_monitor(cx: &mut App) {
    if let Some(h) = handle(cx) {
        let _ = h.update(cx, |s, _, cx| s.realign_monitor(cx));
    }
}

pub fn preview(parent: &Ui, cx: &mut App) {
    if !is_open(cx) {
        open(parent, cx);
    }
    if let Some(h) = handle(cx) {
        let _ = h.update(cx, |s, _, cx| s.trigger_preview(cx));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[::core::prelude::v1::test]
    fn spring_converges_and_respects_reduced_motion() {
        let mut s = Spring::new(140.);
        s.set_target(420., false);
        assert!(!s.settled());
        let mut max_seen = 140.0f32;
        for _ in 0..180 {
            s.step(1. / 60., false);
            max_seen = max_seen.max(s.value);
        }
        assert!(s.settled());
        assert!((s.value - 420.).abs() < 0.5);
        assert!(max_seen >= 420. && max_seen < 470.);

        let mut still = Spring::new(140.);
        still.set_target(420., true);
        assert!(still.settled());
        assert_eq!(still.value, 420.);
    }

    #[::core::prelude::v1::test]
    fn mode_priority_and_auto_hide_geometry() {
        let (m, p) = compute_mode_and_target(true, true, true, 3, true, true, true, true, true);
        assert_eq!(m, IslandMode::IncomingAsk);
        assert_eq!(p.height, 114.);

        let (m, _) = compute_mode_and_target(false, false, true, 2, true, true, true, false, false);
        assert_eq!(m, IslandMode::DragDevices);

        let (m, _) = compute_mode_and_target(false, false, false, 0, true, true, true, false, false);
        assert_eq!(m, IslandMode::Transferring);

        let (m, _) = compute_mode_and_target(false, false, false, 0, false, true, true, false, false);
        assert_eq!(m, IslandMode::OtpCard);

        let (m, _) = compute_mode_and_target(false, false, false, 0, false, false, true, false, false);
        assert_eq!(m, IslandMode::Completed);

        let (m, p_hide) =
            compute_mode_and_target(false, false, false, 0, false, false, false, false, true);
        assert_eq!(m, IslandMode::Idle);
        assert_eq!(p_hide.top, 0.);
        assert_eq!(p_hide.height, 6.);

        let (m, p_show) =
            compute_mode_and_target(false, false, false, 0, false, false, false, false, false);
        assert_eq!(m, IslandMode::Idle);
        assert_eq!(p_show.height, 28.);
    }

    #[::core::prelude::v1::test]
    fn detects_plugin_otp_bars_and_ignores_unrelated_bars() {
        let bars = vec![
            json!({
                "pluginId": "plugin:net.tailscale",
                "pluginName": "Tailscale",
                "text": "Not signed in",
                "tone": "warn",
                "actions": [{"id": "login", "label": "Sign in"}]
            }),
            json!({
                "pluginId": "plugin:io.nekodrop.ancs-otp",
                "pluginName": "ANCS OTP",
                "text": "验证码 492013 · 已复制 · 招商银行",
                "tone": "ok",
                "actions": [
                    {"id": "copy_otp", "label": "复制验证码", "primary": true},
                    {"id": "dismiss_otp", "label": "关闭"}
                ]
            }),
        ];
        let mut dismissed = HashSet::new();
        let found = detect_otp_bar(&bars, &dismissed).expect("otp bar detected");
        assert_eq!(found.code, "492013");
        assert_eq!(found.sender, "招商银行");
        assert!(found.copied);
        assert_eq!(found.copy_action_id.as_deref(), Some("copy_otp"));
        assert_eq!(found.dismiss_action_id.as_deref(), Some("dismiss_otp"));

        dismissed.insert("plugin:io.nekodrop.ancs-otp:492013".into());
        assert!(detect_otp_bar(&bars, &dismissed).is_none());

        let en_bars = vec![json!({
            "pluginId": "plugin:io.nekodrop.ancs-otp",
            "pluginName": "ANCS OTP",
            "text": "OTP 883920 · Copied · GitHub",
            "tone": "ok",
            "actions": [{"id": "copy_otp", "label": "Copy"}]
        })];
        let en = detect_otp_bar(&en_bars, &HashSet::new()).expect("en otp detected");
        assert_eq!(en.code, "883920");
        assert_eq!(en.sender, "GitHub");
        assert!(en.copied);
    }

    #[::core::prelude::v1::test]
    fn hit_rect_scales_across_dpi_levels() {
        for scale in [1.0f32, 1.25, 1.5, 2.0] {
            let r = HitRect::from_logical(100., 6., 200., 40., scale, 4.);
            assert!(r.contains((200. * scale) as i32, (26. * scale) as i32));
            assert!(!r.contains((40. * scale) as i32, (26. * scale) as i32));
            assert!(!r.contains((200. * scale) as i32, (120. * scale) as i32));
        }
    }

    #[::core::prelude::v1::test]
    fn drag_peers_prioritize_default_and_airdrop_and_skip_offline() {
        let cards = vec![
            json!({"id": "ls1", "name": "Linux", "protocol": "localsend", "model": "PC"}),
            json!({"id": "ad1", "name": "iPhone", "protocol": "airdrop", "model": "iPhone16,1"}),
            json!({"id": "off", "name": "Ghost", "protocol": "airdrop", "presence": "offline"}),
            json!({"id": "def", "name": "MacBook", "protocol": "airdrop", "model": "MacBookPro", "isDefault": true}),
            json!({"id": "ask", "name": "Incoming", "protocol": "airdrop", "forAsk": true}),
        ];
        let picked = select_drag_peers(&cards);
        let ids: Vec<&str> = picked.iter().filter_map(|v| v["id"].as_str()).collect();
        assert_eq!(ids, vec!["def", "ad1", "ls1"]);
    }
}
