// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace NekoDrop;

public sealed class App : Application
{
    readonly EngineSupervisor _engineSupervisor;
    readonly TransferCoordinator _transfers;
    readonly ProtocolRouter _protocol;
    internal bool DiscoveryWindowOpen => _send is not null || _window is { IsVisible: true };

    public App()
    {
        _engineSupervisor = new EngineSupervisor(this);
        _transfers = new TransferCoordinator(this, _engineSupervisor);
        _protocol = new ProtocolRouter(this, _transfers);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [AdminSettings.Switch, var settings])
            return (int)AdminSettings.Run(settings).GetAwaiter().GetResult();
        // Resolve user-supplied relative arguments before releasing Explorer's working directory.
        var send = Array.IndexOf(args, "--send");
        if (send >= 0)
            for (int i = send + 1; i < args.Length; i++)
                try { args[i] = Path.GetFullPath(args[i]); } catch (Exception) { }
        var snapshot = Array.IndexOf(args, "--snapshot");
        if (snapshot >= 0 && snapshot + 1 < args.Length) args[snapshot + 1] = Path.GetFullPath(args[snapshot + 1]);
        Environment.CurrentDirectory = AppContext.BaseDirectory;
        if (args is ["--unregister"]) { Shell.Unregister(); try { AppleId.SignOut(); } catch (Exception) { } return 0; }
        // Chosen in the Share sheet: send what was shared, like Explorer's verb.
        if (args.Length == 0 && Shell.SharedFiles() is { Length: > 0 } shared) args = ["--send", .. shared];
        var pipeName = "nekodrop-ui-" + WindowsIdentity.GetCurrent().User?.Value;
        using var single = new Mutex(true, @"Local\nekodrop-ui", out var first);
        if (!first && args.FirstOrDefault() != "--snapshot")
        {
            // Hand the arguments (files to send, a notification's answer) to the running copy.
            // Explorer or the notification gave this short-lived process the right to
            // come to the front; pass it on, or the running copy's window opens behind
            // Explorer and the click looks like it did nothing (#45).
            AllowSetForegroundWindow(-1 /* ASFW_ANY */);
            Exception? why = null;
            // A copy that is just starting (signed in a moment ago, or busy) gets a
            // few tries instead of losing the files or the answer silently.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
                    client.Connect(4000);
                    using var w = new StreamWriter(client, new UTF8Encoding(false));
                    w.WriteLine(string.Join("\u001f", args));
                    return 0;
                }
                catch (Exception e) { why = e; Thread.Sleep(500); }
            }
            EngineLog($"ui: could not hand {DescribeArgs(args)} to the running nekodrop: {why?.GetType().Name}: {why?.Message}");
            _engineLog.Close();
            return 0;
        }
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app._pipeName = pipeName;
        app._startArgs = args;
        return app.Run();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>What the arguments ask for, for the log (no file names: they go into reports).</summary>
    static string DescribeArgs(string[] args) =>
        args.Length > 0 && args[0].StartsWith("nekodrop:", StringComparison.OrdinalIgnoreCase)
            ? args[0].Split('?')[0]
            : args.Contains("--send") ? $"--send ({args.SkipWhile(a => a != "--send").Count() - 1} items)" : string.Join(" ", args);

    string _pipeName = "";
    string[] _startArgs = [];
    public static App Instance => (App)Current;
    public AppModel Model { get; } = new();
    public Settings Settings { get; } = Settings.Load();
    public ServiceLink Service { get; } = new();
    public Engine Engine { get; } = new();
    readonly Wake _wake = new();
    Forms.NotifyIcon? _tray;
    MainWindow? _window;
    HistoryWindow? _history;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        L.Use(Settings.Language);
        var snap = Array.IndexOf(_startArgs, "--snapshot");
        if (snap == 0 && _startArgs.Length >= 2) { new SnapshotRunner(this, _startArgs).Run(_startArgs[1]); return; }
        _ = Task.Run(MediaHelper.PrunePreviews);
        foreach (var rec in TransferHistory.Load()) Model.History.Add(rec);
        Shell.SetIdentity();
        try { Shell.Register(Settings.StartWithWindows); } catch (Exception) { }
        ApplyTheme();
        CreateTray();
        ApplyHotkey();
        _engineSupervisor.KeepAppleIdFresh();
        Service.State += o => Dispatcher.BeginInvoke(() => OnServiceState(o));
        Service.Reply += o =>
        {
            if ((string?)o["code"] == "admin-required")
                Dispatcher.BeginInvoke(() => Shell.DoneToast("service", "nekodrop", L.T("service.adminRequired"), null));
            else if ((string?)o["event"] == "admin-settings")
                Dispatcher.BeginInvoke(() => Shell.DoneToast("service", "nekodrop", L.T(
                    (string?)o["code"] == nameof(AdminResult.Cancelled) ? "service.adminCancelled" : "service.adminFailed"), null));
        };
        Service.Connected += up => Dispatcher.BeginInvoke(() =>
        {
            if (up) return;
            Model.Status = L.T("status.noService");
            Model.Air = "service_stopped";
            Model.RadioOn = false;
        });
        Model.Allow = Settings.Discoverable;
        Service.Start();
        Engine.Event += o => Dispatcher.BeginInvoke(() => _transfers.OnEngine(o));
        Engine.Event += o => EngineLog(o.ToJsonString());
        Engine.Log += EngineLog;
        if (Settings.Discoverable) _engineSupervisor.Start();
        _wake.AirDropNearby += () => Dispatcher.BeginInvoke(() =>
        {
            // effectiveMode (0.1.36+): a card that runs on demand although Concurrent is
            // chosen (RTL8852CE) was never woken by a nearby iPhone (#32).
            var mode = (string?)Service.Last?["effectiveMode"] ?? (string?)Service.Last?["mode"];
            if (mode == "ondemand") Service.Wake();
        });
        _wake.Start();
        var watchdog = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        watchdog.Tick += (_, _) => _engineSupervisor.Tick();
        watchdog.Start();
        // Updates: a look a minute after start, then every 6 hours.
        var updates = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        updates.Tick += (_, _) => { updates.Interval = TimeSpan.FromHours(6); _ = CheckForUpdate(false); };
        updates.Start();
        _ = Task.Run(ListenForArgs);
        _protocol.HandleArgs(_startArgs, fromStart: true);
    }

    static readonly EngineLogWriter _engineLog = new();

    /// <summary>The engine's events and stderr, kept in %LocalAppData%\nekodrop\engine.log (1 MB, one old copy).</summary>
    internal static void EngineLog(string line) => _engineLog.Append(line);

    void CreateTray()
    {
        _tray = new Forms.NotifyIcon
        {
            Text = "nekodrop",
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ??
                (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone(),
            Visible = true,
        };
        // Left: the main window. Right: the design's menu at the pointer.
        _tray.MouseClick += (_, a) =>
        {
            if (a.Button == Forms.MouseButtons.Right) ShowTrayMenu();
            else if (a.Button != Forms.MouseButtons.Left) return;
            // A click on the icon of an open panel closes it (a double click keeps it open).
            else if (_window is { IsVisible: true } w && DateTime.UtcNow - w.ShownAt > NekoDrop.MainWindow.Grace) w.Shut();
            else ShowWindow();
        };
    }

    void ShowTrayMenu()
    {
        new TrayMenu().ShowAt(Forms.Cursor.Position);
    }

    public void QuitApp() => Quit();

    /// <summary>
    /// The diagnostic report (report.ps1 beside the app): it asks for
    /// administrator rights itself and writes the redacted report and logs to
    /// the Desktop, so it also works when the service does not.
    /// </summary>
    public static void RunReport()
    {
        var script = Path.Combine(AppContext.BaseDirectory, "report.ps1");
        if (!File.Exists(script))
        {
            MessageBox.Show(L.T("report.missing"), "nekodrop");
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"") { UseShellExecute = true });
        }
        catch (Exception e) { MessageBox.Show(e.Message, "nekodrop"); }
    }

    public MainWindow? Window => _window;

    SendWindow? _send;
    /// <summary>The share sheet: what is being sent, and who to send it to.</summary>
    public void ShowSendWindow()
    {
        Service.Wake();
        if (_send is null)
        {
            var w = new SendWindow();
            w.Closed += (_, _) => { if (_send == w) _send = null; if (_window is not { IsVisible: true }) StopLookingLater(); };
            _send = w;
        }
        _send.Refresh();
        _send.Show();
        if (_send.WindowState == WindowState.Minimized) _send.WindowState = WindowState.Normal;
        _send.Activate();
        Engine.Look(true);
    }

    ResourceDictionary? _styles;

    /// <summary>The design's control styles (Styles.xaml), after the colours they use.</summary>
    internal void EnsureStyles()
    {
        if (_styles is not null) return;
        _styles = new ResourceDictionary { Source = new Uri("/nekodrop;component/Styles.xaml", UriKind.Relative) };
        Resources.MergedDictionaries.Add(_styles);
    }

    SettingsWindow? _settings;

    /// <summary>The settings, at a tab: general, network, hardware or updates.</summary>
    public void ShowSettings(string tab)
    {
        _settings?.Close();
        _settings = new SettingsWindow(tab);
        _settings.Closed += (s, _) => { if (_settings == s) _settings = null; };
        _settings.Show();
        _settings.Activate();
    }

    public void ShowHistory()
    {
        if (_history is null)
        {
            var w = new HistoryWindow();
            w.Closed += (s, _) => { if (_history == s) _history = null; };
            _history = w;
        }
        _history.Show();
        if (_history.WindowState == WindowState.Minimized) _history.WindowState = WindowState.Normal;
        _history.Activate();
    }

    public void AddHistory(TransferRecord record)
    {
        Model.History.Insert(0, record);
        while (Model.History.Count > TransferHistory.MaxEntries)
            Model.History.RemoveAt(Model.History.Count - 1);
        TransferHistory.Save(Model.History);
    }

    public void RemoveHistory(TransferRecord record)
    {
        if (Model.History.Remove(record))
            TransferHistory.Save(Model.History);
    }

    public void ClearHistory()
    {
        Model.History.Clear();
        TransferHistory.Save(Model.History);
    }

    /// <summary>Starts NekoDropService (Windows asks for administrator rights).</summary>
    public static void StartService()
    {
        try
        {
            Process.Start(new ProcessStartInfo("sc.exe", "start NekoDropService")
                { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
        }
        catch (Exception) { /* the user said no */ }
    }

    Hotkey? _hotkey;

    /// <summary>The global shortcut on or off, with its keys, after the settings. False when Windows would not register it (taken).</summary>
    public bool ApplyHotkey()
    {
        _hotkey?.Dispose();
        _hotkey = null;
        if (!Settings.Hotkey) return true;
        _hotkey = Hotkey.Register(Settings.HotkeyKeys, () =>
        {
            var selected = Shell.ExplorerSelection();
            if (selected.Length == 0) { ShowWindow(); return; }
            Model.Files.Clear();
            foreach (var f in selected) Model.Files.Add(f);
            ShowSendWindow();
        });
        return _hotkey is not null;
    }

    ResourceDictionary? _theme;

    /// <summary>The colours, again after the accent setting changes: every window follows (DynamicResource).</summary>
    public void ApplyTheme()
    {
        var fresh = Theme.Build(Settings.Accent);
        if (_theme is not null) Resources.MergedDictionaries.Remove(_theme);
        Resources.MergedDictionaries.Insert(0, fresh);
        _theme = fresh;
        EnsureStyles();
    }

    /// <summary>After the language setting changes: menus, Explorer verb and open windows follow.</summary>
    public void ApplyLanguage()
    {
        L.Use(Settings.Language);

        try { Shell.Register(Settings.StartWithWindows); } catch (Exception) { }
        _window?.RefreshLanguage();
        _send?.RefreshLanguage();
        _settings?.RefreshLanguage();
        _history?.Refresh();
        _wifiWindow?.RefreshLanguage();
    }

    public void RestartEngine() => _engineSupervisor.Restart();

    /// <summary>Who can send to this PC, from the AirDrop mark: "off", "contacts" or "everyone".</summary>
    public void SetReceive(string mode)
    {
        if (mode == "off") { SetDiscoverable(false); return; }
        var changed = Settings.Receive != mode;
        Settings.Receive = mode;
        Settings.Save();
        if (!Model.Allow) SetDiscoverable(true); // starts the engine, which reads the mode
        else if (changed) RestartEngine();
        _window?.ShowMark();
        _settings?.ShowReceive();
    }

    public void SetDiscoverable(bool on)
    {
        Model.Allow = on;
        Settings.Discoverable = on;
        Settings.Save();
        if (on) { _engineSupervisor.Start(); Service.Wake(); }
        else Engine.Dispose();
    }

    public void SetAutoAccept(string mode)
    {
        Settings.AutoAcceptMode = mode is "everyone" or "contacts" ? mode : "off";
        Settings.Ask = Settings.AutoAcceptMode != "everyone";
        Settings.Save();
        Engine.Apply(Settings);
    }

    public void ShowWindow()
    {
        Service.Wake();
        if (_window is null)
        {
            var w = new MainWindow();
            w.Closed += (_, _) => { if (_window == w) _window = null; };
            _window = w;
        }
        // A click on the tray icon while the panel is open first takes the
        // focus from it (it goes away); that click means "close", not "open again".
        else if (!_window.IsVisible && (DateTime.UtcNow - _window.ShutAt).TotalMilliseconds < 400) return;
        _window.DockRight();
        var opening = !_window.IsVisible;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        if (opening) _window.Reveal();
        _lookTimer?.Stop();
        Engine.Look(true);
    }

    public void WindowClosed() { if (_send is null) StopLookingLater(); }

    System.Windows.Threading.DispatcherTimer? _lookTimer;

    /// <summary>
    /// The panel or the send window went away: keep looking a while (90 s), and
    /// for as long as a send or a request is under way, so devices, a send's
    /// progress and its outcome are all still there when the panel opens again.
    /// Looking wakes every Apple device nearby, so it does stop in the end.
    /// </summary>
    void StopLookingLater()
    {
        _lookTimer?.Stop();
        _lookTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
        _lookTimer.Tick += (_, _) =>
        {
            if (_send is not null || _window is { IsVisible: true }) { _lookTimer.Stop(); return; }
            if (Model.Devices.Any(d => d.Busy) || Model.Requests.Count > 0) return; // check again in 90 s
            _lookTimer.Stop();
            Engine.Look(false);
        };
        _lookTimer.Start();
    }

    void Quit()
    {
        _ipcStop.Cancel();
        _wake.Dispose();
        Engine.Dispose();
        Service.Dispose();
        _hotkey?.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Icon?.Dispose();
            _tray.Dispose();
        }
        _engineLog.Close();
        Shutdown();
    }

    readonly CancellationTokenSource _ipcStop = new();

    async Task ListenForArgs()
    {
        while (!_ipcStop.IsCancellationRequested)
        {
            try
            {
                await SingleInstanceIpc.Listen(_pipeName, args => Dispatcher.BeginInvoke(() =>
                {
                    EngineLog("ui: got " + DescribeArgs(args));
                    _protocol.HandleArgs(args, fromStart: false);
                }), EngineLog, _ipcStop.Token);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException e) { EngineLog("ui: argument pipe: " + e.Message); await Task.Delay(500); }
        }
    }

    Updater.Release? _update;
    int _installing;

    /// <summary>Looks for a newer release; tells the user once per version. Returns the detailed result.</summary>
    public async Task<Updater.CheckResult> CheckForUpdateDetailed(bool asked, bool? includePreview = null)
    {
        if (!asked && !Settings.CheckUpdates) return new Updater.CheckResult(Updater.CheckStatus.UpToDate);
        var res = await Updater.Check(includePreview ?? Settings.PreviewUpdates);
        if (res.Status == Updater.CheckStatus.Available && res.Release is { } found)
        {
            if (Settings.SkipVersion != found.Version.ToString())
            {
                Model.Update = found.Version.ToString();
                Model.UpdatePreview = found.Preview;
            }
            var announce = !asked && (_update is null || _update.Version != found.Version) &&
                           Settings.SkipVersion != found.Version.ToString();
            _update = found;
            if (announce) Shell.UpdateToast(found.Version.ToString(), found.Preview);
        }
        return res;
    }

    /// <summary>Looks for a newer release; tells the user once per version. Returns what it found.</summary>
    public async Task<Updater.Release?> CheckForUpdate(bool asked) => (await CheckForUpdateDetailed(asked)).Release;

    /// <summary>Downloads, verifies and runs the installer of the release found. Returns "" or why not.</summary>
    public async Task<string> InstallUpdate(IProgress<Updater.DownloadProgress>? progress = null,
        bool? deleteAfterInstall = null, bool? showWindow = null)
    {
        if (Interlocked.CompareExchange(ref _installing, 1, 0) != 0) return L.T("update.busy");
        bool started = false;
        try
        {
            var r = _update ?? await CheckForUpdate(true);
            if (r is null) return L.T("update.none");
            var why = await Updater.Install(r, progress, deleteAfterInstall ?? Settings.DeleteInstallerAfterInstall,
                showWindow ?? (Settings.UpdateLaunch == "window"));
            started = why.Length == 0;
            if (why != "") Shell.DoneToast("update", L.T("update.failed"), why, null);
            return why;
        }
        catch (Exception e)
        {
            Shell.DoneToast("update", L.T("update.failed"), e.Message, null);
            return e.Message;
        }
        finally { if (!started) Interlocked.Exchange(ref _installing, 0); }
    }

    public void Answer(string id, bool accept) => _transfers.Answer(id, accept);
    public void SendTo(Device device) => _transfers.SendTo(device);

    string _lastRadio = "", _lastWifi = "";
    WifiWindow? _wifiWindow;

    public void ShowWifi()
    {
        if (_wifiWindow is null)
        {
            _wifiWindow = new WifiWindow();
            _wifiWindow.Closed += (_, _) => _wifiWindow = null;
        }
        _wifiWindow.Show();
        _wifiWindow.Activate();
    }

    /// <summary>
    /// Networks that want a web sign-in first (hotels, campuses): after joining,
    /// ask Windows' connectivity probe; anything but its answer means a portal,
    /// which opens in the browser.
    /// </summary>
    async Task CheckPortal(string ssid)
    {
        await Task.Delay(TimeSpan.FromSeconds(6)); /* DHCP on the nekodrop adapter */
        try
        {
            using var http = new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler { AllowAutoRedirect = false })
                { Timeout = TimeSpan.FromSeconds(8) };
            var r = await http.GetAsync("http://www.msftconnecttest.com/connecttest.txt");
            var body = r.IsSuccessStatusCode ? await r.Content.ReadAsStringAsync() : "";
            if (body.Trim() == "Microsoft Connect Test") { Model.Portal = ""; return; }
            Model.Portal = ssid;
            Process.Start(new ProcessStartInfo("http://www.msftconnecttest.com/redirect") { UseShellExecute = true });
            Shell.DoneToast("portal", L.F("wifi.portal.title", ssid), L.T("wifi.portal.body"), null);
        }
        catch (Exception) { /* no answer at all: not a portal question */ }
    }


    void OnServiceState(JsonObject o)
    {
        var radio = (string?)o["radio"];
        // A radio (re)start recreates awdl0: the engine's sockets belong to the old
        // interface, so it starts over on the new one.
        // Not when the engine has no awdl0 yet (it binds to the new one by itself):
        // on a wake it was started a moment earlier, and a second start only sent a
        // goodbye to the iPhone (#32, #35).
        if (radio == "on" && _lastRadio != "on" && _lastRadio != "" && Settings.Discoverable &&
            !_engineSupervisor.WaitingForInterface)
        {
            Engine.Dispose();
            _engineSupervisor.Start();
        }
        _lastRadio = radio ?? "";
        Model.RadioOn = radio == "on";
        var stateMode = (string?)o["effectiveMode"] ?? (string?)o["mode"] ?? "";
        var card = (string?)o["card"] ?? "";
        Model.Mode = (string?)o["mode"] ?? "";
        Model.Channel = (int?)o["channel"] ?? 0;
        Model.Ssid = (string?)o["wifi"] == "connected" ? (string?)o["ssid"] ?? "" : "";
        Model.Air = card == "" && stateMode != "off" ? "no_adapter" : radio switch
        {
            "on" => "ready",
            "starting" => "starting",
            "error" => "error",
            _ => stateMode == "off" ? "off" : "standby",
        };
        var wifiNow = (string?)o["wifi"] ?? "";
        if (wifiNow == "connected" && _lastWifi != "connected") _ = CheckPortal((string?)o["ssid"] ?? "");
        _lastWifi = wifiNow;
        var channel = (int?)o["channel"] ?? 0;
        var wifi = (string?)o["wifi"] ?? "";
        var mode = (string?)o["mode"];
        Model.Status = radio switch
        {
            "on" => L.F("status.on", channel),
            "starting" => L.T("status.starting"),
            "error" => L.T("status.error"),
            _ => mode == "off" ? L.T("status.off") : L.T("status.standby"),
        };
        Model.Detail = radio == "error" ? (string?)o["detail"] ?? "" :
            wifi == "" ? "" : wifi.StartsWith("unsupported") ? "Wi-Fi：" + wifi[13..] : "Wi-Fi：" + WifiText(wifi);
        if (_tray is not null) _tray.Text = "nekodrop — " + NekoDrop.MainWindow.Status(Model.Air).Label;
    }

    static string WifiText(string s) => s switch
    {
        "connected" => L.T("wifi.connected"),
        "failed" => L.T("wifi.failed"),
        "waiting for a beacon" or "authenticating" or "associating" or "4-way handshake" => L.T("wifi.connecting"),
        _ => s,
    };
}
