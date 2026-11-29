# Preview changelog

## v2.2.12 (Preview / 预览版) — 2026-11-26

### 中文

- **Apple ID 登录 `-27952` 与 `HTTP 503` 多配置回退与诊断（[#42](https://github.com/zheznanohana/nekodrop/issues/42)）**：
  - 保留 `iCloud/7.21` 默认配置不变；当账号收到 `-27952`（或回退阶段收到 `HTTP 503 / 403`、`-80045` 等头部/平台拒绝）时，按 Windows 平台优先顺序自动步进切换已校验的客户端标识：`7.21` → `icloud-15`（真实 `AuthKitWin/1` + `iCloud/15.3.149`）→ `itunes`（`iTunes/12.12.4.1`）→ `macos-akd`（`Mac OS X` + `akd/1.0`），并持久化有效配置名至 `client.txt`（兼容迁移旧 `15.10`）；
  - 回退配置下不再原地空等 45 秒，遇到 `HTTP 503` 快速切换下一配置，并在 `appleid.log` 中安全记录非 plist 响应的状态码、`Content-Type` 与前 120 字节错误摘要（不含任何凭据）。
- **安装器 `.cat` 签名 `0xC0000225` 回退与升级失败服务恢复（[#73](https://github.com/zheznanohana/nekodrop/issues/73)）**：
  - `installer/install.ps1` 在 `Set-AuthenticodeSignature` 对 `winawdl_regproxy.cat` / `winawdl_regproxy.dll` 签名失败（如 Windows 11 25H2 Build `26200.9974` 返回 `0xC0000225`）时，自动回退调用内置 `shell\signtool.exe` 签名并用 `Get-AuthenticodeSignature` / `signtool verify /pa` 验证；
  - 升级停止旧版 `NekoDropService` 前记录其运行状态，若后续步骤异常失败，自动尝试重启服务，避免原有可用服务停留在 `Stopped`。
- **界面优化与实验性开关**：
  - **雷达实时速度单行完整显示**：加宽节点状态行并禁止折行（悬停可看完整文案），微调上方节点最小轨道间距，避免第二行速度文字被中心电脑图标遮挡；
  - **待机 BLE 广播开关**：在 **设置 → 网卡与高级 → 实验性功能** 新增 **「待机 BLE 广播（后台持续可被发现）」** 开关（默认关闭，切换后自动重启引擎并下发 `NEKODROP_BLE_STANDBY`）。
- **MediaTek 驱动共享 32-bit KMDF 公共缓冲区辅助模块（[#74](https://github.com/zheznanohana/nekodrop/pull/74)，感谢 `@Yanlyn`）**：
  - 新增 `driver/common/` 共享分配器头文件与 `CTest` 单元测试。

### English

- **Apple ID `-27952` / `HTTP 503` multi-profile fallback & diagnostics ([#42](https://github.com/zheznanohana/nekodrop/issues/42)):**
  - Keeps `iCloud/7.21` unchanged by default; on `-27952` (or header/platform refusals such as `HTTP 503 / 403` and `-80045` on fallback), steps through Windows-first verified client profiles (`7.21` → `icloud-15` with `AuthKitWin/1` → `itunes` → `macos-akd`), persisting the working profile in `client.txt` (migrating legacy `15.10`);
  - Fails fast on fallback `HTTP 503` instead of sleeping 45 s per header and logs safe diagnostic snippets (status, `Content-Type`, 120-char excerpt, no secrets) on non-plist responses.
- **Installer `.cat` signing fallback & service recovery ([#73](https://github.com/zheznanohana/nekodrop/issues/73)):**
  - Falls back to bundled `shell\signtool.exe` (followed by signature verification) when `Set-AuthenticodeSignature` fails on `winawdl_regproxy.cat` / `.dll` (seen on Windows 11 25H2 build `26200.9974` with `0xC0000225`);
  - Records whether `NekoDropService` was running before stopping it and attempts to restart the service in `trap` if setup fails later.
- **UI refinements & experimental toggle:**
  - **Single-line radar transfer speed:** Widened node status text with `NoWrap` + tooltip and slightly raised `minOrbit` clearance so live speed stays readable clear of the center PC icon;
  - **Standby BLE beacon toggle:** Added **Standby BLE beacon (stay discoverable in background)** under **Settings → Card and advanced → Experimental** (`NEKODROP_BLE_STANDBY`, off by default, restarts engine on change).
- **Shared 32-bit KMDF common-buffer allocator for MediaTek queues ([#74](https://github.com/zheznanohana/nekodrop/pull/74), thanks `@Yanlyn`):**
  - Added `driver/common/` headers and `CTest` unit tests.

---

## v2.2.11 (Preview / 预览版) — 2026-11-26

### 中文

- **P0 严重修复：MediaTek MT7921 / RZ608（`14C3:7961`、`14C3:0608`）安全模式与 DMA 退出保护（[#72](https://github.com/zheznanohana/nekodrop/issues/72)）**：
  - **MT7921 强制按需模式（On-Demand Only）**：在 MT7921 真机重启稳定性充分验证之前，将 `14C3:7961` 与 `14C3:0608` 切换为仅按需接管（开机不自动接管、空闲自动交还原厂 `mtkwl6ex` 驱动、服务停止/系统关机时必定归还原厂驱动），避免系统重启后卡死在接管/蓝屏循环；已验证的 MT7922 / RZ616（`14C3:0616`、`14C3:7922`）保持支持 5 GHz 同时模式；
  - **加固 MT7921/MT7922 DMA 停止与关机时序**：`NekoDropService` 给 `nekodrop-radio-mtk.exe` 的优雅退出等待从 `2 秒` 延长至 `6 秒`；`mtkradio` 在收到 `quit`/关机信号时立即中断阻塞的 MCU 等待并在 join 工作线程前直接执行完整 `dma_disable(force=true)` + `wfsys_reset()`，确保 WFDMA 彻底停止（`TX/RX_DMA_BUSY == 0`）后再释放 AWE 物理内存页；
  - **增强 RegProxy 崩溃兜底 `close_ops`**：若进程异常终止，`RpEvtFileCleanup` 会自动关闭 WFDMA 与 PCIe MAC 中断、停用 TX/RX DMA、复位 WFDMA 逻辑并将 `WFSYS_SW_RST_B` 保持在复位态（正常 `close()` 完成后清除该兜底规则，保持 ROM 就绪态）。
- **MediaTek MT7921 切信道超时与收包卡死修复（[#72](https://github.com/zheznanohana/nekodrop/issues/72)）**：
  - 将 MT7921（`0x7961`）运行时 `CHANNEL_SWITCH` 超时从 `500 ms` 提升至 `1500 ms`（避免跨 80 MHz 子带校准时提前超时并触发重叠切换），并将 `SET_CHAN_DOMAIN` 5 GHz 带宽上限按芯片区分（MT7921 设为 80 MHz，MT7922 保持 160 MHz）；
  - 修复 `move_to()` 切信道失败一次后将 `move_failed` 反转清零、导致永久放弃回切 AWDL 信道的缺陷，改为带退避的持续重试；
  - 每次 `CHANNEL_SWITCH` 失败时同步重下发 `MCU_CE_CMD_SET_RX_FILTER`（按 Linux `mt7921_mcu_set_rxfilter` 改为 `wait_resp=false`，启动同时提速约 1 秒）并清零 `MT_ARB_SCR_RX_DISABLE`，防止接收通道被锁死；
  - 修正固件就绪日志芯片名显示（`0x7961` 正确输出 `MT7921 firmware booted and ready!`）。

### English

- **P0 Critical Safety Fix: MediaTek MT7921 / RZ608 (`14C3:7961`, `14C3:0608`) boot safety & DMA teardown hardening ([#72](https://github.com/zheznanohana/nekodrop/issues/72)):**
  - **MT7921 forced On-Demand only:** Switched `14C3:7961` and `14C3:0608` to On-Demand mode (`SupportsConcurrentWifi = false`) until reboot safety is verified on real hardware — Windows keeps the vendor `mtkwl6ex` driver at boot and while idle, and `Supervisor.Dispose()` always hands the card back on shutdown. Verified MT7922 / RZ616 (`14C3:0616`, `14C3:7922`) keep 5 GHz Concurrent mode;
  - **Hardened MT7921/MT7922 DMA shutdown sequence:** Increased `NekoDropService`'s graceful `"quit"` wait for `mtkradio` from `2 s` to `6 s`; `mtkradio` now aborts in-flight MCU waits immediately on shutdown and executes full `dma_disable(force=true)` + `wfsys_reset()` before joining worker threads or releasing AWE physical pages;
  - **Crash-safe RegProxy `close_ops`:** Added PCIe MAC interrupt disable, WFDMA logic reset, and `WFSYS_SW_RST_B` reset assertion to RegProxy's handle-cleanup ops (cleared on normal `dev.close()` after clean reset).
- **MediaTek MT7921 channel-switch timeout & RX freeze fixes ([#72](https://github.com/zheznanohana/nekodrop/issues/72)):**
  - Raised MT7921 (`0x7961`) runtime `CHANNEL_SWITCH` timeout from `500 ms` to `1500 ms` (preventing premature timeouts when calibrating a new 80 MHz subband) and set MT7921 `SET_CHAN_DOMAIN` 5 GHz max width to 80 MHz;
  - Fixed `move_to()` toggling `move_failed` back to `false` after a failed retune (which permanently abandoned returning to the AWDL channel), replacing it with bounded periodic retries;
  - Re-apply `MCU_CE_CMD_SET_RX_FILTER` (`wait_resp=false`, matching Linux `mt7921_mcu_set_rxfilter` and saving ~1 s at startup) and clear `MT_ARB_SCR_RX_DISABLE` whenever a channel switch fails;
  - Fixed firmware-ready log to print `MT7921` for `0x7961` instead of hardcoded `MT7922`.

---

## v2.2.10 (Preview / 预览版) — 2026-11-26

### 中文

- **发送/接收实时传输速率显示（带设置开关）**：
  - 在雷达视图与设备列表中，发送和接收进度旁按 250 ms 平滑窗口实时显示传输速率（如 `发送中 42% · 48.5 MB/s` / `接收中 60% · 46.2 MB/s`，自动在 `KB/s` 与 `MB/s` 间切换，窄雷达节点支持自动折行）；
  - 在 **设置 → 常规** 新增 **「传输时显示实时速率」** 开关（默认开启）。
- **发完大文件后 iPhone 消失自动重唤醒修复**：
  - 发送大文件进行中持续为目标对端保活，避免超过 20 秒的传输期间撞上 `PEER_SILENCE_SECONDS` 误判掉线；
  - 当已知对端在传输结束后撤掉 mDNS（`peer_gone`）且窗口仍处于查找状态时，自动触发一次 BLE 广播重脉冲（暂停 2.5 秒后以新广播事件重启，并在「所有人」模式下刷新随机哈希），让 iOS `sharingd` 无需息屏再亮屏即可重新响应并回到列表（15 秒冷却防抖）。
- **更新完成后启动方式可选（[#71](https://github.com/zheznanohana/nekodrop/pull/71)，感谢 `@GGBond-cer`）**：
  - 在 **设置 → 关于与更新** 新增 **「更新完成后启动」** 选项，可选择打开 **主面板**（默认）或静默启动到 **托盘**；
  - 安装脚本同步加入 `RestartApplications=no`，避免静默更新时 Inno Setup Restart Manager 与单实例交接竞态。

### English

- **Live AirDrop transfer speed display (with Settings toggle):**
  - Displays smoothed (250 ms window) real-time throughput (`KB/s` / `MB/s`) next to both send and receive progress in Radar and List views (with centered wrapping on narrow radar nodes);
  - Added **Show live transfer speed** toggle under **Settings → General** (on by default).
- **Post-transfer peer re-wake & active-transfer keepalive:**
  - Keeps the peer alive in `Looking` throughout active bulk uploads so transfers exceeding 20 s do not trigger premature `PEER_SILENCE_SECONDS` expiry;
  - Automatically re-pulses the Windows BLE AirDrop beacon (2.5 s pause + fresh `Start`, refreshing random bytes when not using Apple ID hashes, 15 s cooldown) whenever a known peer withdraws mDNS (`peer_gone`) while still looking, so iOS `sharingd` re-opens `_airdrop._tcp` without locking/unlocking the iPhone screen.
- **Choose main panel or tray after update ([#71](https://github.com/zheznanohana/nekodrop/pull/71), thanks `@GGBond-cer`):**
  - Added **After an update** (**Main panel** / **Tray**) under **Settings → About & updates**, passing `/SHOWAPP` to Inno Setup and setting `RestartApplications=no` to avoid Restart Manager race conditions.

---

## v2.2.9 (Preview / 预览版) — 2026-11-26

### 中文

- **吞吐性能里程碑（AX201 实测双向 50+ MiB/s，约 53 MB/s，0 丢包 / 0 警告）**：
  - 无线与数据面联合优化：零管道无锁共享内存数据面（4+4 MiB SHM + 手动复位事件）、8 KiB 接收 DMA 缓冲区、`ev_win.c` 公平轮询与 `pcap_dispatch` 32 帧批处理（消除接收侧 TCP ACK 饥饿）、8 MiB Wintun 环、流式 DVZip→CPIO 解包与 4 MiB 异步缓冲写入；
  - 修复 Intel AX201（22000 家族）开启高吞吐模式（HE80）时 `TLC_MNG_CONFIG_CMD` 触发 `UMAC SYSASSERT` 的问题，并同步修复 Gen3（AX210 / AX211 / AX411 / BE200）8 KiB 接收 DMA 需同时置位 `RB_SIZE_4K | RB_SIZE_EXT_8K` 的掩码缺陷。
- **MediaTek MT7922 / RZ616 深度修复（[#66](https://github.com/zheznanohana/nekodrop/issues/66)、[#54](https://github.com/zheznanohana/nekodrop/issues/54)）**：
  - 修复并发扫描 0 信标 / 找不到 Wi-Fi 的问题：将无效的 `MT7921_FILTER_BCN_PRBRESP` 位替换为与 Linux `mt7921_mcu_set_beacon_filter(false)` 一致的 `MCU_CE_CMD_SET_RX_FILTER` `mode=2 / FIF_BIT_CLR` 显式清位；
  - 修复 MT7922 单播数据发送卡死：首次向对端发送单播 QoS Data 帧时自动注册对端 WTBL 并启用 Connac2 固件速率自适应（RA），将重传上限 `REM_TX_COUNT` 从 `7` 提升至 `15`，避免广播 WCID 0 固定 54 Mbps 丢包；
  - 修复 RX A-MSDU 解包与环形缓冲区溢出保护：在 `MT_RXD4_NORMAL_PAYLOAD_FORMAT != 0` 时剥离 Connac2 头部 2 字节填充并在 `mtk_main.cpp` 中将 A-MSDU 拆分为标准 QoS Data MPDU 送给 `awdld`，同时拦截已处理的 Category 3 Block Ack / BAR 帧以消除 `awdld` 无关告警，并在日志中新增帧类型与发送统计。
- **Intel BE200（Wi-Fi 7）Bring-up 加固与诊断增强（[#53](https://github.com/zheznanohana/nekodrop/issues/53)）**：
  - Bz 架构 TX/RX 环描述符与字节计数表（`bc_tbl`）改为 4096 字节页对齐，MLD 模式跳过旧版 `IWX_TIME_QUOTA_CMD`；
  - 在 `start_monitor()` 各初始化命令后逐项检查 `CSR_INT` / `MSIX_HW_CAUSES` / `MSIX_FH_CAUSES`，并从 `ALIVE v4/v5/v7` 读取并完整转储双 LMAC（`LMAC0` + `LMAC1`）与 `UMAC` 错误表。
- **Hyper-V / WinNAT 保留端口冲突回退与诊断（[#30](https://github.com/zheznanohana/nekodrop/issues/30)）**：
  - 当 Hyper-V / WSL2 / Docker 占用覆盖 `8771-8779` 的 100 端口排除段导致 `WinError 10013` 时，AirDrop 接收端自动回退至 `18771-18779` 与 `28771-28779` 端口段（同步放行对应的链路本地入站防火墙规则）；
  - 诊断报告 `report.ps1` 新增 IPv6 TCP 排除端口段输出（`netsh interface ipv6 show excludedportrange protocol=tcp`）。
- **Apple ID 登录日志脱敏导出与标准错误捕获（[#42](https://github.com/zheznanohana/nekodrop/issues/42)）**：
  - 修复 `AppleId.cs` 异步排空并记录 `appleid.exe` / `appleid-anisette.exe` 的 `stderr` 输出与退出码至 `appleid.log`；
  - 在「Apple ID 登录弹窗」和「设置 → Apple ID」页新增「导出登录日志…」按钮（自动脱敏邮箱、用户名、电脑名与认证头），同时由 `report.ps1` 自动收录脱敏后的 `appleid.log`。
- **实验性功能：待机 BLE 广播（[#69](https://github.com/zheznanohana/nekodrop/pull/69)，感谢 `@sh17632`）**：
  - 新增环境变量开关 `NEKODROP_BLE_STANDBY=1`（默认关闭），开启后可在待机时维持低占空比 BLE AirDrop 广播以便快速唤醒。
- **客户端自动接收状态同步**：修复自动接收文件时主界面雷达与传输列表进度不同步的问题。

### English

- **Throughput milestone (50+ MiB/s / ~53 MB/s bidirectional on Intel AX201, 0 drops / 0 warnings):**
  - Lock-free zero-pipe SHM data plane (4+4 MiB SHM + manual-reset event), 8 KiB RX DMA buffers, fair polling in `ev_win.c` + 32-frame batching in `pcap_dispatch` (eliminating RX-side TCP ACK starvation), 8 MiB Wintun ring, streaming DVZip→CPIO extraction, and 4 MiB async buffered file writer;
  - Fixed AX201 (22000 family) `UMAC SYSASSERT` on `TLC_MNG_CONFIG_CMD` under HE80 mode, and fixed Gen3 (AX210 / AX211 / AX411 / BE200) 8 KiB RX DMA to set `RB_SIZE_4K | RB_SIZE_EXT_8K` matching Linux `ctxt-info-v2.c`.
- **MediaTek MT7922 / RZ616 fixes ([#66](https://github.com/zheznanohana/nekodrop/issues/66), [#54](https://github.com/zheznanohana/nekodrop/issues/54)):**
  - Fixed 0-beacon scan failures by replacing invalid `MT7921_FILTER_BCN_PRBRESP` with Linux-matching `MCU_CE_CMD_SET_RX_FILTER` `mode=2` (`MT7921_FIF_BIT_CLR`) explicit flag clearing;
  - Fixed unicast TX stalls by auto-registering peer WTBL entries on first unicast QoS Data frame so Connac2 firmware Rate Adaptation drives retries (raising `REM_TX_COUNT` from 7 to 15) instead of fixed 54 Mbps on broadcast WCID 0;
  - Added Connac2 2-byte A-MSDU pad stripping (`MT_RXD4_NORMAL_PAYLOAD_FORMAT`), RX A-MSDU de-aggregation into standard QoS Data MPDUs for `awdld`, RX reassembly overflow drop guard, suppression of already-handled Category 3 Block Ack / BAR forwarding, and richer scan/TX counters.
- **Intel BE200 (Wi-Fi 7) bring-up hardening & diagnostics ([#53](https://github.com/zheznanohana/nekodrop/issues/53)):**
  - Page-aligned (4096 B) Bz ring descriptors and `bc_tbl`, skipped legacy `IWX_TIME_QUOTA_CMD` on MLD firmware, added per-command `CSR_INT` / `MSIX` fault checks in `start_monitor()`, and dumped both LMAC0 and LMAC1 (`lmac_data[1]`) plus UMAC error tables.
- **Hyper-V / WinNAT excluded port fallback & diagnostics ([#30](https://github.com/zheznanohana/nekodrop/issues/30)):**
  - Added separated fallback port ranges `18771-18779` and `28771-28779` (in both `engine.py` and the link-local Windows Firewall rule) so a 100-port Hyper-V exclusion block over `8771-8779` (`WinError 10013`) no longer prevents the AirDrop receiver from starting;
  - Added `netsh interface ipv6 show excludedportrange protocol=tcp` output to `report.ps1`.
- **Apple ID sign-in log capture & redacted export ([#42](https://github.com/zheznanohana/nekodrop/issues/42)):**
  - Concurrently drains and logs `appleid.exe` / `appleid-anisette.exe` `stderr` and exit codes into `appleid.log`;
  - Added an **Export sign-in log…** button in both the Apple ID sign-in dialog and Settings → Apple ID (automatically redacting e-mails, usernames, computer names, and auth headers), and included redacted `appleid.log` in `report.ps1`.
- **Experimental standby BLE beacon ([#69](https://github.com/zheznanohana/nekodrop/pull/69), thanks `@sh17632`):**
  - Opt-in via `NEKODROP_BLE_STANDBY=1` (off by default) to keep low-duty-cycle BLE AirDrop advertising active while on standby.
- **Client UI:** Synced auto-accepted incoming transfers with the radar and transfer list progress views.

---

## v2.2.2 (Preview / 预览版) — 2026-11-25

### 中文

- **通知封面大图预览（B 站 / YouTube / 询问通知 / 视频）**：
  - 提取 AirDrop `/Ask` 中的 `FileIcon` 预览图（支持 JPEG / PNG，自动通过 WIC 转换苹果 JPEG 2000 缩略图）：询问通知在点击接受前就能看到预览图；B 站分享、视频及 HEIC 照片在完成通知里也会显示封面大图。
  - 收到 YouTube 链接（`youtube.com/watch`、`youtu.be`、`shorts` 等）且发送方未附带 `FileIcon` 时，自动拉取视频封面图（`i.ytimg.com`，2.5 秒超时静默降级）并在通知中预览。

### English

- **Hero cover previews for Bilibili, YouTube, Ask prompts, and videos:**
  - Extract `FileIcon` preview thumbnails directly from AirDrop `/Ask` payloads (JPEG / PNG, plus WIC conversion for Apple JPEG 2000 thumbnails) so Ask notifications show a preview before accepting, and Bilibili links, videos, and HEIC photos display cover art in completion notifications.
  - For YouTube links (`youtube.com/watch`, `youtu.be`, `shorts`, etc.) without an attached `FileIcon`, automatically fetch the video's static cover thumbnail from `i.ytimg.com` (2.5 s timeout, silent fallback if offline).

---

## v2.2.1 (Preview / 预览版) — 2026-11-25

### 中文

- **自动同意接收（关闭 / 仅限联系人 / 全部）**：
  - 设置 → 网络与接收新增 **自动同意接收** 三档切换：关闭（每次询问）、仅限联系人（对自己的设备和 Apple ID 通讯录免询问，由引擎校验联系人哈希）、全部（免询问直接接收所有文件与链接，并弹出带预览图/复制/打开按钮的完成通知）。
  - 主面板状态胶囊下拉菜单和右键托盘菜单同步提供快捷 **自动同意接收** 开关；询问通知新增 **总是接受** 按钮。
- **App 链接分享增强（B 站等）**：
  - 扩展 `airdrop/transfer.py`、`receiver.py`、`engine.py` 与客户端 `.txt` 链接识别：当 App 同时附带封面图和链接（如 B 站分享）或发送含 URL 的纯文本 `.txt` 时，自动提取安全 `http(s)://` 链接并弹出 **打开链接 / 复制链接** 通知。
- **Apple ID 登录 503 修复（[#42](https://github.com/zheznanohana/nekodrop/issues/42)）**：
  - 扩展 `scripts/patch-appleid.py`：首轮密码认证遇到 HTTP 503 / 连接中断自动重试（最多 3 次）；二步验证 `/validate` 遇到 HTTP 502/503/504 时自动尝试 Apple AuthKit 备用验证端点 `/auth/verify/trusteddevice/securitycode` 并退避重试。
- **AX211 / 高碎片内存环境（WSL / Hyper-V / VMware）启动与端口修复（[#30](https://github.com/zheznanohana/nekodrop/issues/30)）**：
  - 修复 `iwxradio` DMA 扩容预算重复扣减已锁定内存导致空闲 3 GiB 以上仍提前停止扫描的问题，并支持 64 MiB 细粒度尾批扩容（始终为 Windows 保留至少 1 GiB 或 25% 可用内存，切分完立即 `trim()` 归还 99% 以上内存）。
  - 修复 Windows Hyper-V / WSL 保留端口范围触发 `WinError 10013 (EACCES)` 时 AirDrop 接收端未切换到备用端口（8772–8779）的问题。

### English

- **Auto-accept modes (Off / Contacts / Everyone):**
  - Added a 3-way **Auto-accept incoming** control in *Settings → Network*: Off (always ask), Contacts (auto-accept your own Apple ID devices & contacts verified by the engine), or Everyone (skip Ask prompts and show a single rich completion toast).
  - Added a quick **Auto-accept** toggle in the status pill popover and tray menu, plus an **Always accept** button on Ask notifications.
- **App link sharing (Bilibili, etc.):**
  - Extended `airdrop/transfer.py`, `receiver.py`, `engine.py`, and client `.txt` detection to safely extract `http(s)://` URLs from mixed file+item asks and small `.txt` shares, showing **Open link / Copy link** notifications.
- **Apple ID HTTP 503 resilience ([#42](https://github.com/zheznanohana/nekodrop/issues/42)):**
  - Extended `scripts/patch-appleid.py` to retry transient 503/unreachable errors on the initial password round and fall back to Apple's `/auth/verify/trusteddevice/securitycode` endpoint when `/GsService2/validate` returns 502/503/504.
- **AX211 / fragmented-RAM (WSL / Hyper-V / VMware) DMA & port fixes ([#30](https://github.com/zheznanohana/nekodrop/issues/30)):**
  - Fixed `iwxradio`'s DMA pool grow budget double-counting already-locked pages (which stopped scanning at 2 GiB with >3 GiB still free) and enabled partial final batches down to 64 MiB while always keeping at least 1 GiB or 25% of pre-lock free RAM for Windows.
  - Fixed `_bind_spare` in the AirDrop engine to also fall back to spare ports 8772–8779 on Windows `WinError 10013` (`EACCES`, caused by Hyper-V / WSL excluded port ranges), not only `EADDRINUSE`.

---

## v2.2.0 (Preview / 预览版) — 2026-11-25

### 中文

- **传输历史**：
  - 主面板底部升级为 `最近收到 / 最近发送` 切换，右侧新增 **全部历史** 入口，打开独立历史窗口（支持按全部 / 收到 / 发送筛选、搜索、一键复制、打开、再次发送与清空），记录持久化保存在 `%LocalAppData%\nekodrop\history.json`（最多保留 200 条）。
  - 修复此前客户端读取引擎 `stored` 事件字段名不匹配（`files` vs `names`）导致主面板「最近收到」始终为空的问题。
- **通知栏「复制到剪贴板」与大图预览**（交互思路参考 [DropBridge](https://github.com/ndpyzwy-0w0/DropBridge)）：
  - 收到图片时，Windows 系统通知支持大图预览（Hero Image）以及 **复制到剪贴板** / **打开文件夹** 按钮；复制图片时同时写入位图（`Bitmap`，微信/QQ 可直接粘贴图片）与文件列表（`FileDrop`，资源管理器可直接粘贴文件），多文件接收支持整批复制到剪贴板。
  - 收到链接时，通知支持一键 **打开链接** / **复制链接**。
  - `nekodrop:copy` 协议仅允许访问历史记录或接收目录内的文件，避免外部链接滥用。
- **App 链接分享增强（B 站等）**：
  - 扩展 `airdrop/transfer.py`、`receiver.py` 与 `engine.py`：除纯 URL 外，也能从带标题文案的分享内容（如 B 站 App 分享文本+链接）及字典条目中安全提取 `http(s)://` 链接并保存为 `.url`，询问弹窗和雷达气泡会直接显示链接域名（如 `1 个链接 (b23.tv)`）。
- **HEIC / 实况照片自动转换与格式选项**（实况图/HEIC 自动生成 JPG 副本思路参考 [DropBridge](https://github.com/ndpyzwy-0w0/DropBridge)）：
  - 设置 → 网络与接收新增 **接收与自动转换** 卡片：支持切换 **照片与视频格式**（`兼容 (JPG)` 让 iPhone 发送前自动转码 / `原格式 (HEIC)` 保留原始 HEIC 与 HEVC），并新增 **收到 HEIC / 实况照片时自动生成 JPG** 开关（通过 Windows WIC 在同目录生成 `.jpg` 副本并保留原文件，同时合并实况照片的 `.HEIC + .MOV` 为单条历史记录和单条通知）。
- **文档**：合并 [@Yanlyn](https://github.com/Yanlyn) 的 [#58](https://github.com/zheznanohana/nekodrop/pull/58)（Windows + Intel AX201 校园网 eduroam PEAP/MSCHAPv2 基线记录）。

### English

- **Transfer history:**
  - Upgraded the bottom section of the main panel to a **Received / Sent** switcher with an **All history** button opening a dedicated History window (filter by All / Received / Sent, search, copy to clipboard, open, resend, and clear), persisted to `%LocalAppData%\nekodrop\history.json` (up to 200 entries).
  - Fixed a field-name mismatch (`files` vs `names`) when reading the engine's `stored` event that left the main panel's "Recently received" list empty.
- **Toast "Copy to clipboard" & hero image preview** (UX inspired by [DropBridge](https://github.com/ndpyzwy-0w0/DropBridge)):
  - Received photos now show a hero preview in Windows notifications with **Copy to clipboard** (writing both `Bitmap` for chat apps and `FileDrop` for Explorer) and **Open folder** buttons; multi-file batches copy the entire batch.
  - Received web links show **Open link** and **Copy link** buttons.
  - `nekodrop:copy` restricts protocol access to recorded transfers or files inside the configured SaveFolder.
- **App link sharing (Bilibili, etc.):**
  - Extended `airdrop/transfer.py`, `receiver.py`, and `engine.py` to safely extract `http(s)://` URLs even when apps wrap links with title text or omit `TransferType.links` on file-less asks, and display the link host (e.g., `1 link(s) (b23.tv)`) in Ask notifications.
- **HEIC / Live Photo auto-conversion & media format toggle** (sibling JPG copy UX inspired by [DropBridge](https://github.com/ndpyzwy-0w0/DropBridge)):
  - Added a **Receiving & conversion** card in *Settings → Network*: choose **Compatible (JPG)** vs **Original (HEIC)** media negotiation, and toggle **Auto-create JPG for HEIC / Live Photos** (generates a sibling `.jpg` via Windows WIC while keeping originals intact, and merges Live Photo `.HEIC + .MOV` pairs into a single history entry and notification).
- **Docs:** Merged [#58](https://github.com/zheznanohana/nekodrop/pull/58) from [@Yanlyn](https://github.com/Yanlyn) (eduroam PEAP/MSCHAPv2 baseline on Windows + Intel AX201).

---

## v2.1.6 (Preview / 预览版)

### 中文

- BE200 / Killer BE1750x：启动 AirDrop 监听时，让固件自己管理接收缓冲，并去掉只在连上路由器后才需要的组播设置。针对 [#53](https://github.com/zheznanohana/nekodrop/issues/53) 刚启动就掉线的问题。
- BE200 / Killer BE1750x：按固件要求更新 AirDrop 设备地址，等网卡接受后才用新地址收发。
- AX211：先给需要连续内存的固件和队列留位置，再分配单页缓冲，减少内存碎片导致的启动失败。 [#30](https://github.com/zheznanohana/nekodrop/issues/30)
- AX201：修正并发模式下部分 5 GHz 信道的 80 MHz 设置，包括信道 140。 [#50](https://github.com/zheznanohana/nekodrop/issues/50)

### English

- BE200 / Killer BE1750x: let firmware manage receive buffering when AirDrop starts listening, and omit multicast configuration meant for an associated Wi‑Fi connection. Addresses the immediate startup failure in [#53](https://github.com/zheznanohana/nekodrop/issues/53).
- BE200 / Killer BE1750x: switch to the new AirDrop address only after the firmware accepts it.
- AX211: reserve contiguous memory for firmware and queues before allocating single-page buffers. [#30](https://github.com/zheznanohana/nekodrop/issues/30)
- AX201: correct 80 MHz setup for additional 5 GHz channels in Concurrent mode, including channel 140. [#50](https://github.com/zheznanohana/nekodrop/issues/50)

---

## v2.1.5 (Preview / 预览版)

### 中文

- Intel 网卡启动时如果遇到固件崩溃，nekodrop 会把网卡交还给 Windows 驱动，省去一轮轮的重启。想再试，可以在窗口里点「重试」。[#50](https://github.com/zheznanohana/nekodrop/issues/50) · [#53](https://github.com/zheznanohana/nekodrop/issues/53)

### English

- If Intel Wi-Fi firmware crashes during startup, nekodrop hands the card back to the Windows driver instead of restarting it repeatedly. Select **Retry** in the window to try again. [#50](https://github.com/zheznanohana/nekodrop/issues/50) · [#53](https://github.com/zheznanohana/nekodrop/issues/53)

---

## v2.1.4 (Preview / 预览版) — 2026-11-25

### 中文

- **隐藏 Wi-Fi**：在「已保存的网络」里点「连接」就能重连，省去重输网络名和密码。Windows 里的手动连接设置照旧。
- **MT7921 / MT7922**：边联网边用 AirDrop 时，后台 Wi-Fi 扫描会给收发文件让路。扫描过程中也会定期切回 AirDrop 信道。
- **Apple ID**：提交验证码遇到 HTTP 502、503 或 504 时，会自动重试，最多三次。
- **Intel BE200 / Killer BE1750x**：修复了导致 AirDrop 反复显示「准备中」的启动超时。
- **MT7902**：网卡所需内存暂时不足时，程序会等一会儿再重试，避免连续重启。
- **Intel 网卡**：发送队列会跳过已送达或超过重试期限的帧，让新数据继续发出去。
- **macOS 设备发现**：修正了 Mac 查询接收端地址时的回复，返回可用的 IPv6 地址。
- **蓝牙**：Windows 启动蓝牙广播失败时，发送窗口会提示检查蓝牙，或者在对方设备上打开 AirDrop 分享面板。

### English

- **Hidden Wi-Fi:** Select **Connect** next to a saved network to rejoin it without typing the name or password again. Windows networks set to connect manually keep that setting.
- **MT7921 / MT7922:** Background Wi-Fi scans now yield to AirDrop transfers in Concurrent mode. Scans also return to the AirDrop channel regularly.
- **Apple ID:** Verification code submissions now retry up to three times if Apple returns HTTP 502, 503, or 504.
- **Intel BE200 / Killer BE1750x:** Fixed a startup timeout that kept AirDrop stuck on “Getting ready.”
- **MT7902:** When the card runs short of the memory it needs, nekodrop waits before trying again to avoid back-to-back restarts.
- **Intel Wi-Fi:** The send queue now skips frames that have already arrived or run out of retries, so fresh data can keep moving.
- **macOS discovery:** Mac address queries for the receiver now get a corrected reply with its usable IPv6 address.
- **Bluetooth:** If Windows fails to start Bluetooth advertising, the send window suggests checking Bluetooth or opening the AirDrop share sheet on the other device.

感谢 / Thanks [@sh17632](https://github.com/sh17632) for [#55](https://github.com/zheznanohana/nekodrop/pull/55).

---

## v2.1.2 (Preview / 预览版) — 2026-11-24

### 中文
- 新增 MediaTek MT7922 / MT7921（AMD RZ616 / RZ608）支持，按需和同时连 Wi-Fi（仅 5 GHz）（[#40](https://github.com/zheznanohana/nekodrop/pull/40)，感谢 @YiHoooong）
- 新增 MediaTek MT7902 同时连 Wi-Fi 模式（[#47](https://github.com/zheznanohana/nekodrop/pull/47)，感谢 @DaiJiequn）
- 新增 Intel BE200（Wi-Fi 7）实验性支持，同时连 Wi-Fi 和按需
- 修复部分 Apple ID 登录报 -27952 的 bug：自动换新版客户端标识重试一次（[#42](https://github.com/zheznanohana/nekodrop/issues/42)、[#45](https://github.com/zheznanohana/nekodrop/issues/45)）
- AX210 / AX201：日志记录 Block Ack 通知的去向，排查发送退回单帧的问题（[#39](https://github.com/zheznanohana/nekodrop/issues/39)、[#43](https://github.com/zheznanohana/nekodrop/issues/43)）
- 以上只在 CI 上编译测试；BE200、MT7921 和两张联发科卡的同时连 Wi-Fi 还没有真机验证

### English
- New: MediaTek MT7922 / MT7921 (AMD RZ616 / RZ608), on demand and Concurrent (5 GHz only) ([#40](https://github.com/zheznanohana/nekodrop/pull/40), thanks @YiHoooong)
- New: Concurrent mode for MediaTek MT7902 ([#47](https://github.com/zheznanohana/nekodrop/pull/47), thanks @DaiJiequn)
- New: experimental Intel BE200 (Wi-Fi 7), Concurrent and on demand
- Fix Apple ID sign-in failing with -27952 for some accounts: retries once with a newer client identity ([#42](https://github.com/zheznanohana/nekodrop/issues/42), [#45](https://github.com/zheznanohana/nekodrop/issues/45))
- AX210 / AX201: the log says where Block Ack notifications go, to find why sending falls back to single frames ([#39](https://github.com/zheznanohana/nekodrop/issues/39), [#43](https://github.com/zheznanohana/nekodrop/issues/43))
- Built and tested on CI only; BE200, MT7921 and Concurrent on both MediaTek cards are not yet verified on hardware

---
