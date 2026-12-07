// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace NekoDrop;

public sealed partial class App
{

    /// <summary>For --panel-selftest: the same open path a tray click takes.</summary>
    internal bool OpenPanelForTest() => OpenPanel();

    /// <summary>For --panel-selftest: the idle release that closes the hidden window.</summary>
    internal void ReleasePanelForTest() => ReleaseHiddenWindow();

    async Task LiveSnapshot(string dir, (string Name, Window W)[] windows)
    {
        foreach (var (name, w) in windows)
        {
            w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.Topmost = true;
            w.Show();
            w.Activate();
            await Task.Delay(1500);
            var src = PresentationSource.FromVisual(w);
            var m = src?.CompositionTarget?.TransformToDevice ?? System.Windows.Media.Matrix.Identity;
            int x = (int)(w.Left * m.M11), y = (int)(w.Top * m.M22);
            int cw = (int)(w.ActualWidth * m.M11), ch = (int)(w.ActualHeight * m.M22);
            using (var bmp = new System.Drawing.Bitmap(cw, ch))
            {
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, bmp.Size);
                bmp.Save(Path.Combine(dir, name + "-live.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            w.Close();
        }
        Shutdown();
    }

    /// <summary>
    /// --snapshot DIR [--lang code]: renders the send, main and settings windows
    /// with sample devices to DIR\*.png off screen and exits. For checking the
    /// UI without the service, the radio or a visible window.
    /// </summary>
    void Snapshot(string dir)
    {
        var lang = Array.IndexOf(_startArgs, "--lang");
        if (lang >= 0 && lang + 1 < _startArgs.Length) L.Use(_startArgs[lang + 1]);
        var accentIdx = Array.IndexOf(_startArgs, "--accent");
        var accent = accentIdx >= 0 && accentIdx + 1 < _startArgs.Length ? _startArgs[accentIdx + 1] : Settings.Accent;
        var themeIdx = Array.IndexOf(_startArgs, "--theme");
        var themeArg = themeIdx >= 0 && themeIdx + 1 < _startArgs.Length ? _startArgs[themeIdx + 1] : null;
        // --view radar|list|grid: which device view the main window draws.
        var viewIdx = Array.IndexOf(_startArgs, "--view");
        if (viewIdx >= 0 && viewIdx + 1 < _startArgs.Length) Settings.DeviceView = _startArgs[viewIdx + 1];
        bool? forceDark = _startArgs.Contains("--dark") ? true : _startArgs.Contains("--light") ? false : null;
        var colourful = _startArgs.Contains("--colourful");
        if (themeArg is not null && File.Exists(themeArg) && Theme.TryPreviewFile(themeArg, out var fileTheme, out _) && fileTheme is not null)
            _theme = Theme.Build(fileTheme, forceDark, colourful);
        else
            _theme = Theme.Build(themeArg ?? accent, forceDark, colourful);
        Resources.MergedDictionaries.Add(_theme);
        EnsureStyles();
        Directory.CreateDirectory(dir);
        Model.Status = L.F("status.on", 149);
        Model.RadioOn = true;
        Model.Air = "ready";
        Model.Mode = "concurrent";
        Model.Channel = 149;
        Model.Ssid = "Office-5G";
        Model.Update = "0.1.40";
        Motion.ForceOn = true;
        Model.Devices.Add(new Device { Id = "a", Name = "iPhone", Model = "iPhone15,2" });
        Model.Devices.Add(new Device { Id = "b", Name = "MacBook Air", Model = "Mac14,2", Busy = true, Progress = 0.42, State = "sending", Status = $"{L.F("send.sending", 0.42)} · 48.5 MB/s" });
        Model.Devices.Add(new Device { Id = "c", Name = "iPad Pro", Model = "iPad14,5", State = "sent", Status = L.T("send.sent") });
        Model.Devices.Add(new Device { Id = "d", Name = "iPhone 15 Pro Max", Model = "iPhone16,2", State = "declined", Status = L.T("send.declined") });
        var asking = new Request { Id = "r", Sender = "iPhone", Model = "iPhone15,2", What = L.F("what.photos", 3) };
        Model.Requests.Add(asking);
        Model.Devices[0].Ask = asking; // the bubble under its icon
        Model.History.Add(new TransferRecord { Direction = "received", Name = "IMG_0042.jpg", Paths = [@"C:\Users\me\Downloads\nekodrop\IMG_0042.jpg"], Peer = "iPhone", LivePhoto = true, Bytes = 3_420_000 });
        Model.History.Add(new TransferRecord { Direction = "received", Name = "b23.tv/BV1xx411c7mD", Url = "https://b23.tv/BV1xx411c7mD", Peer = "iPhone" });
        Model.History.Add(new TransferRecord { Direction = "received", Name = L.F("what.videos", 1), Peer = "MacBook Air", Status = "failed" });
        Model.History.Add(new TransferRecord { Direction = "sent", Name = "Plan.pdf", Paths = [@"C:\Users\me\Documents\Plan.pdf"], Peer = "iPad Pro", Bytes = 1_240_000 });
        Model.Files.Add(@"C:\Users\me\Pictures\IMG_2048.HEIC");
        Model.Files.Add(@"C:\Users\me\Documents\Plan.pdf");
        var wifiState = new JsonObject
        {
            ["radio"] = "on", ["mode"] = "concurrent", ["wifi"] = "connected", ["ssid"] = "Office-5G",
            ["networks"] = new JsonArray(
                new JsonObject { ["ssid"] = "Office-5G", ["dbm"] = -48, ["security"] = "wpa2-psk", ["saved"] = true, ["connected"] = true },
                new JsonObject { ["ssid"] = "Home-WiFi", ["dbm"] = -61, ["security"] = "wpa2/3-psk", ["saved"] = true },
                new JsonObject { ["ssid"] = "Guest-5G", ["dbm"] = -70, ["security"] = "wpa2-psk" },
                new JsonObject { ["ssid"] = "CoffeeShop-Free", ["dbm"] = -80, ["security"] = "open" }),
            ["known"] = new JsonArray(
                new JsonObject { ["ssid"] = "Office-5G", ["auto"] = true },
                new JsonObject { ["ssid"] = "Home-WiFi", ["auto"] = false }),
        };
        Window Main(string air, string detail = "") { Model.Air = air; Model.Detail = detail; return new MainWindow(); }
        // Each window is built just before it is drawn, so a variant can change the
        // settings and the model first. A height draws more than fits on the build
        // machine's screen (the main window's whole content).
        var windows = new (string Name, Func<Window> Make, double Height)[]
        {
            ("send", () => new SendWindow(), 0),
            ("drag-float-pill", () => DragFloatWindow.ForSnapshot("pill"), 0),
            ("drag-float-pill-default", () =>
            {
                Settings.DefaultDevices = [new DefaultTarget(DefaultTarget.AirDrop, "iPhone 15 Pro", "iPhone 15 Pro").Serialize()];
                ReloadDefaultTargets();
                return DragFloatWindow.ForSnapshot("pill");
            }, 0),
            ("drag-float-expand", () =>
            {
                Settings.DefaultDevices = [];
                ReloadDefaultTargets();
                return DragFloatWindow.ForSnapshot("expand");
            }, 0),
            ("drag-float-staged", () => DragFloatWindow.ForSnapshot("staged"), 0),
            ("drag-float-pinned", () => DragFloatWindow.ForSnapshot("staged-pinned"), 0),
            ("warning", () => new WarningWindow(L.T("send.folderTitle"), L.F("send.folderLead", "规则"), L.T("send.unsupportedType")), 0),
            ("confirm", () => new ConfirmWindow(L.T("hist.heading"), L.T("hist.clearAsk"), L.T("hist.clear")), 0),
            ("module-dialog", () => new ModuleDialogWindow("My Share", new ModuleDialog("Pair with Pixel 9?", "Type the code shown on the phone.", ["Cancel", "Pair"], new("Code", "", 6))), 0),
            ("xiaomi-pair", () =>
            {
                Xiaomi.StartForTest(Path.GetTempPath());
                return new XiaomiShareWindow(Xiaomi);
            }, 0),
            ("appleid", () => new AppleIdWindow(), 0),
            ("finder", () => { Settings.FinderLook = true; return new FinderWindow(chrome: false); }, 0),
            ("main", () => Main("ready"), 1000),
            ("main-list", () => { Settings.DeviceView = "list"; return Main("ready"); }, 1000),
            ("settings-general", () => new SettingsWindow("general"), 0),
            ("settings-general-drag", () =>
            {
                Settings.DefaultDevices = [new DefaultTarget(DefaultTarget.AirDrop, "iPhone 15 Pro", "iPhone 15 Pro").Serialize()];
                ReloadDefaultTargets();
                return new SettingsWindow("general");
            }, 1300),
            ("settings-network", () =>
            {
                Settings.DefaultDevices = [];
                ReloadDefaultTargets();
                return new SettingsWindow("network");
            }, 0),
            ("settings-appleid", () => new SettingsWindow("appleid"), 0),
            ("settings-plugins", () => new SettingsWindow("plugins"), 0),
            ("settings-mta", () =>
            {
                Settings.MtaOn = true;
                Settings.RelayOn = true;
                // Sample rules: two sources to one Android phone, and the phone back to the iPhone.
                var iphone = new RelayEnd(RelayEnd.AirDrop, "Zhe’s iPhone", "Zhe’s iPhone");
                var ipad = new RelayEnd(RelayEnd.AirDrop, "iPad", "iPad");
                var phone = new RelayEnd(RelayEnd.Mta, "OnePlus 12", "OnePlus 12");
                Settings.RelayRules = Relay.Save([new RelayRule(iphone, phone), new RelayRule(ipad, phone), new RelayRule(phone, iphone)]);
                return new SettingsWindow("mta");
            }, 1250),
            ("settings-mta-empty", () =>
            {
                Settings.MtaOn = true;
                Settings.RelayOn = true;
                Settings.RelayRules = [];
                return new SettingsWindow("mta");
            }, 0),
            ("settings-hardware", () => new SettingsWindow("hardware"), 0),
            ("settings-updates", () => new SettingsWindow("updates"), 0),
            ("history", () => new HistoryWindow(), 0),
            ("wifi", () => { var w = new WifiWindow(); w.Render(wifiState); return w; }, 0),
            ("wifi-windows", () => { var w = new WifiWindow(); wifiState["mode"] = "ondemand"; w.Render(wifiState); return w; }, 0),
            ("tray", () => { var m = new TrayMenu(); m.Loaded += (_, _) => m.OpenModes(); return m; }, 0),
            ("main-receiving", () => { Settings.DeviceView = "radar"; asking.Receiving = true; asking.Progress = 0.6; asking.Status = $"{L.F("req.receivingPct", 0.6)} · 46.2 MB/s"; return Main("ready"); }, 0),
            ("main-done", () => { asking.Receiving = false; var w = Main("ready"); w.Loaded += (_, _) => Dispatcher.BeginInvoke(Model.RaiseStored); return w; }, 0),
            ("main-empty", () => { Settings.DeviceView = "radar"; Model.Devices.Clear(); Model.Requests.Clear(); return Main("ready"); }, 0),
            ("main-starting", () => Main("starting"), 0),
            ("main-standby", () => Main("standby"), 0),
            ("main-off", () => Main("off"), 0),
            ("main-error", () => Main("error", "bring-up failed: out of DMA memory for the firmware image"), 0),
            ("main-noservice", () => Main("service_stopped"), 0),
            ("main-nocard", () => Main("no_adapter"), 0),
        };
        if (_startArgs.Contains("--live"))
        {
            // On screen, captured from the screen: shows the real backdrop (Mica).
            _ = LiveSnapshot(dir, windows.Select(x => (x.Name, x.Make())).ToArray());
            return;
        }
        foreach (var (name, make, tall) in windows)
        {
            var w = make();
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -20000; w.Top = -20000; w.ShowActivated = false; w.ShowInTaskbar = false;
            w.Show();
            w.UpdateLayout();
            // Let the radar's first ripple grow out from behind the hub, so the
            // picture shows where it is centered.
            Pump(TimeSpan.FromMilliseconds(1200));
            if (w.Content is not FrameworkElement root) continue;
            var width = root.ActualWidth;
            var height = tall > 0 ? tall : root.ActualHeight;
            if (tall > 0)
            {
                w.Height = tall;
                w.UpdateLayout();
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();
            }
            Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            // The background, then the content as laid out (a VisualBrush would stretch
            // it to the picture when the layout is taller than the window).
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)width, (int)height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            if (w is not TrayMenu && w is not DragFloatWindow && w is not WarningWindow && w is not ConfirmWindow && w is not ModuleDialogWindow)
            {
                var back = new System.Windows.Media.DrawingVisual();
                using (var dc = back.RenderOpen())
                {
                    dc.DrawRectangle((System.Windows.Media.Brush)Resources[Theme.Current.WindowBackgroundKey], null, new Rect(0, 0, width, height));
                    if (Resources["WindowOverlay"] is System.Windows.Media.Brush overlay && overlay != System.Windows.Media.Brushes.Transparent)
                        dc.DrawRectangle(overlay, null, new Rect(0, 0, width, height));
                }
                bmp.Render(back);
            }
            bmp.Render(root);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var fs = File.Create(Path.Combine(dir, name + ".png"))) png.Save(fs);
            w.Close();
        }
        MotionStrips(dir);
        Shutdown();
    }

    /// <summary>
    /// For --snapshot: the send and receive animations as strips of frames (the
    /// radar only, every ~80 ms), so a build shows the motion without a screen.
    /// </summary>
    void MotionStrips(string dir)
    {
        Settings.DeviceView = "radar";
        Model.Requests.Clear();
        Model.Devices.Clear();
        var mac = new Device { Id = "m", Name = "MacBook Air", Model = "Mac14,2", State = "sending", Busy = true, Progress = 0.3, Status = L.F("send.sending", 0.3) };
        var phone = new Device { Id = "p", Name = "iPhone", Model = "iPhone15,2" };
        Model.Devices.Add(phone);
        Model.Devices.Add(mac);
        var ask = new Request { Id = "q", Sender = "iPhone", Model = "iPhone15,2", What = L.F("what.photos", 3), Receiving = true, Progress = 0.4, Status = L.F("req.receivingPct", 0.4) };
        Model.Requests.Add(ask);
        phone.Ask = ask;
        Model.Air = "ready";

        Strip(dir, "motion-send", () => { mac.Progress = 1; },
              (360, () => { mac.State = "sent"; mac.Status = L.T("send.sent"); }),
              [0, 120, 240, 360, 440, 520, 600, 700, 820, 1000]);
        Strip(dir, "motion-receive", () => { ask.Progress = 1; },
              (360, () => { Model.Requests.Remove(ask); phone.Ask = null; Model.RaiseStored(); }),
              [0, 120, 240, 360, 440, 520, 600, 700, 820, 1000]);
    }

    void Strip(string dir, string name, Action start, (int At, Action Do) then, int[] times)
    {
        var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
        w.Show();
        w.UpdateLayout();
        Pump(TimeSpan.FromMilliseconds(1200));
        var radar = FindChild<RadarView>(w);
        if (radar is null) { w.Close(); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        start();
        var done = false;
        var frames = new List<System.Windows.Media.Imaging.RenderTargetBitmap>();
        foreach (var t in times)
        {
            if (!done && t >= then.At) { while (clock.ElapsedMilliseconds < then.At) Pump(TimeSpan.FromMilliseconds(5)); then.Do(); done = true; }
            while (clock.ElapsedMilliseconds < t) Pump(TimeSpan.FromMilliseconds(5));
            int fw = (int)radar.ActualWidth, fh = (int)radar.ActualHeight;
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(fw, fh, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            var back = new System.Windows.Media.DrawingVisual();
            using (var dc = back.RenderOpen())
                dc.DrawRectangle((System.Windows.Media.Brush)Resources["MicaSolid"], null, new Rect(0, 0, fw, fh));
            bmp.Render(back);
            bmp.Render(radar);
            frames.Add(bmp);
        }
        w.Close();
        // Side by side, with each frame's time on top.
        double fwd = frames[0].Width, fht = frames[0].Height;
        var sheet = new System.Windows.Media.DrawingVisual();
        using (var dc = sheet.RenderOpen())
        {
            dc.DrawRectangle((System.Windows.Media.Brush)Resources["MicaSolid"], null, new Rect(0, 0, fwd * frames.Count, fht + 22));
            for (var i = 0; i < frames.Count; i++)
            {
                dc.DrawImage(frames[i], new Rect(i * fwd, 22, fwd, fht));
                var label = new System.Windows.Media.FormattedText($"{times[i]} ms", System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Segoe UI"), 13, (System.Windows.Media.Brush)Resources["Text2"], 1);
                dc.DrawText(label, new Point(i * fwd + 8, 3));
            }
        }
        var out_ = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(fwd * frames.Count), (int)(fht + 22), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        out_.Render(sheet);
        var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
        png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(out_));
        using var fs = File.Create(Path.Combine(dir, name + ".png"));
        png.Save(fs);
    }

    static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } found) return found;
        }
        return null;
    }

    /// <summary>Runs the dispatcher (animations, layout) for a while, for --snapshot.</summary>
    void Pump(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = time };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
}
