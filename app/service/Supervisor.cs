// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.Json.Nodes;

namespace NekoDrop.Service;

/// <summary>
/// Owns the card and the two daemons: the user-mode radio (nekodrop-radio for
/// Intel, nekodrop-radio-rtl for Realtek RTL8852CE) and awdld (winawdl's AWDL
/// daemon). Channel policy, after
/// ForbiddenItlwm 0.6.0: start on 6, where every country allows AWDL; when a
/// peer's channel sequence names 44 or 149 and its country is known, restart
/// there (the move waits until nothing is transferring); fall back to 6 if
/// the 5 GHz channel stays passive.
/// </summary>
public sealed partial class Supervisor : IDisposable
{
    public enum RadioState { Off, Starting, On, Error }

    readonly string _root = AppContext.BaseDirectory;
    readonly object _lock = new();
    readonly ServiceConfig _cfg = ServiceConfig.Load();
    /// <summary>The card being driven, for the settings ("Intel AX200"), "" when none was found.</summary>
    string _cardLabel = "";
    readonly DaemonRunner _daemons;
    readonly GatewayHealthProbe _gateway;
    readonly DriverHandoffManager _handoff;
    readonly WifiStationCoordinator _station;

    public Supervisor()
    {
        _handoff = new DriverHandoffManager(_root, _cfg, _lock, Say, RestoreProfiles);
        _station = new WifiStationCoordinator(_known);
        _daemons = new DaemonRunner(Say);
        _gateway = new GatewayHealthProbe(Say, () => RadioCommand("rejoin"),
            () => Schedule(() => Relaunch(_channel == 0 ? _cfg.StartChannel : _channel)));
    }
    volatile bool _mt7925Ready, _mt7925HostReady, _mt7925ChannelGranted;
    volatile int _mt7925RxStreams = 1;
    int _e138PeerChannel, _e138RejectedChannel;
    int _channel;
    /// <summary>The network last read from Windows; once the card is ours the WLAN service sees nothing.</summary>
    Wlan.Network? _net;
    string _wifi = "";
    /* Wi-Fi management (the list, connect, forget, auto-connect) */
    readonly KnownNetworks _known = KnownNetworks.Load();
    List<JsonObject> _scan = [], _scanPending = [];
    bool _scanBusy, _wantBootScan, _channelOpen;
    int _launchGen;
    DateTime _scanAt = DateTime.MinValue, _wifiDownSince = DateTime.UtcNow;
    bool _userChose, _userOff;
    string _staSsid = "", _wifiError = "";
    (string Ssid, string? Password, bool? Auto)? _pendingConnect;
    int _pendingScans; // scans that missed the pending network so far
    int _mtkBackgroundScans; // repeated MT792x off-channel scans while Wi-Fi is down
    string? _mtkBackgroundScanSsid;
    readonly HashSet<string> _hiddenProbed = [];
    static readonly TimeSpan StaleScan = TimeSpan.FromSeconds(20);
    string _detail = "";
    volatile bool _wanted;
    bool _earlyFirmwareError, _holdFirmwareRetry;
    DateTime _lastUse = DateTime.UtcNow, _lastData = DateTime.UtcNow, _startedAt;
    long _rxToUs;
    int _restarts;
    /// <summary>When the next restart may run after the radio found no contiguous DMA memory (#30).</summary>
    DateTime _retryAt = DateTime.MinValue;
    readonly CancellationTokenSource _cts = new();
    readonly HashSet<Task> _jobs = [];
    bool _disposed;
    readonly RadioLifecycle _lifecycle = new();
    Task _watchdogTask = Task.CompletedTask;

    void Schedule(Action work) => Schedule(() => { work(); return Task.CompletedTask; });

    void Schedule(Func<Task> work)
    {
        lock (_lock)
        {
            if (_lifecycle.ShuttingDown) return;
            var task = Task.Run(work);
            _jobs.Add(task);
            _ = task.ContinueWith(t =>
            {
                if (t.Exception is { } error) Say("background operation: " + error.GetBaseException().Message);
                lock (_lock) _jobs.Remove(t);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }


    public RadioState State { get; private set; } = RadioState.Off;
    public event Action<JsonObject>? Changed;
    public event Action<string>? Log;

    public NetMode Mode => _cfg.Mode;

    /// <summary>
    /// What the card can do, read when the service starts and whenever the card
    /// is taken: the 2 s watchdog and the 15 s gateway probe ask it, and must
    /// not enumerate PCI devices each time. Before a card is seen (or with none)
    /// it is the Intel set, so those paths behave exactly as before the catalog.
    /// </summary>
    AdapterProfile _profile = CardCatalog.ActiveProfiles[0];
    AdapterCapabilities _caps = AdapterCapabilities.IntelDefault;

    /// <summary>
    /// The mode the card can run: the user's choice, except Concurrent on a
    /// card whose radio has no station, which runs on demand. For every Intel
    /// card this is _cfg.Mode. The snapshot keeps reporting the user's choice.
    /// </summary>
    NetMode EffectiveMode() => CardCatalog.EffectiveMode(_cfg.Mode, _caps);

    public JsonObject Snapshot()
    {
        lock (_lock)
        {
            return new JsonObject
            {
                ["event"] = "state",
                ["radio"] = State.ToString().ToLowerInvariant(),
                ["mode"] = _cfg.Mode.ToString().ToLowerInvariant(),
                // What the card actually runs (#32): an RTL8852CE set to Concurrent runs
                // on demand, and the client's Bluetooth wake-up has to know that.
                ["effectiveMode"] = EffectiveMode().ToString().ToLowerInvariant(),
                ["channel"] = _channel,
                ["country"] = _profile.Backend == RadioBackendKind.Mt7925 ? (Mt7925RadioBackend.IsFastChannel(_channel) ? "CN" : "00") : _cfg.Country,
                ["e138IndoorCn"] = _profile.Backend == RadioBackendKind.Mt7925 ? _cfg.E138IndoorCn : (bool?)null,
                ["fastUnlock"] = _cfg.FastUnlock,
                ["coexPlan"] = _cfg.CoexPlan,
                ["highThroughput"] = _cfg.HighThroughput,
                ["card"] = _cardLabel,
                ["manualCard"] = _cfg.ManualCard,
                ["manualModel"] = _cfg.ManualModel,
                ["wifi"] = _wifi,
                ["detail"] = _detail,
                ["ssid"] = _staSsid,
                ["scanning"] = _scanBusy,
                ["wifiError"] = _wifiError,
                ["networks"] = new JsonArray(_scan.Select(n =>
                {
                    var c = (JsonObject)n.DeepClone();
                    var known = _known.Find((string?)n["ssid"] ?? "");
                    c["saved"] = known is { HasKey: true };
                    c["auto"] = known?.AutoConnect ?? false;
                    c["connected"] = (string?)n["ssid"] == _staSsid && _wifi == "connected";
                    return (JsonNode)c;
                }).ToArray()),
                ["known"] = new JsonArray(_known.All().Select(k =>
                    (JsonNode)new JsonObject { ["ssid"] = k.Ssid, ["auto"] = k.AutoConnect, ["hidden"] = k.Hidden }).ToArray()),
            };
        }
    }

    void Publish() => Changed?.Invoke(Snapshot());

    readonly ServiceLogger _logger = new();

    void Say(string line)
    {
        _logger.Write(line);
        Log?.Invoke(line);
    }

    /// <summary>
    /// The first lines of every service start: which build, on which Windows,
    /// in which mode, with which card and driver, so a log says what it came
    /// from without asking the reporter.
    /// </summary>
    void SayHeader()
    {
        var asm = typeof(Supervisor).Assembly;
        var version = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion
            ?? asm.GetName().Version?.ToString() ?? "?";
        string windows = "?";
        try
        {
            using var cv = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var build = cv?.GetValue("CurrentBuild") as string ?? "";
            var name = cv?.GetValue("ProductName") as string ?? "Windows";
            // ProductName still says "Windows 10" on Windows 11.
            if (int.TryParse(build, out var b) && b >= 22000) name = name.Replace("Windows 10", "Windows 11");
            windows = $"{name} {cv?.GetValue("DisplayVersion")} (build {build}.{cv?.GetValue("UBR")}, {cv?.GetValue("EditionID")})";
        }
        catch (Exception) { }
        Say($"===== nekodrop service {version}; {windows}; mode {_cfg.Mode}, country \"{_cfg.Country}\" =====");
        try
        {
            Card.Manual = new(_cfg.ManualCard, _cfg.ManualModel);
            var card = Card.Find();
            if (card is null) Say("card: no supported Wi-Fi card present" +
                                  (_cfg.ManualCard != "" ? $" (chosen in settings: {_cfg.ManualCard} as {_cfg.ManualModel}, not found)" : ""));
            else
            {
                var p = card.Profile;
                lock (_lock)
                {
                    _profile = p;
                    _caps = p.Capabilities;
                    _cardLabel = $"{p.VendorName} {p.FamilyName}";
                }
                // Same line as before the catalog for Intel cards ("Intel INF on record").
                Say($"card: {card.InstanceId}; driver service {card.Service}, INF {Path.GetFileName(card.InfPath)} ({card.Provider}), problem {card.Problem}" +
                    $"; {p.VendorName} INF on record {Path.GetFileName(_cfg.VendorInf)}");
                var c = p.Capabilities;
                Say($"card profile: {p.VendorName} {p.FamilyName} ({p.VendorId}:{p.DeviceId}), radio {p.Backend}, " +
                    $"concurrent {c.SupportsConcurrentWifi}, fast send {c.SupportsFastSend}, A-MPDU {c.SupportsAggregate}, " +
                    $"kernel driver {c.SupportsKernelDriver}, register BAR >= 0x{c.MinBarBytes:x}");
                if (EffectiveMode() != _cfg.Mode)
                    Say($"mode: {p.VendorName} {p.FamilyName} cannot keep Wi-Fi beside AirDrop; runs {EffectiveMode()} instead of {_cfg.Mode}");
            }
        }
        catch (Exception e) { Say("card: " + e.Message); }
    }

    /// <summary>Called once when the service starts.</summary>
    public void Boot()
    {
        // A config the radio never read (it deletes it once read) holds the
        // Wi-Fi key: never leave one behind across a restart.
        try { Wlan.RemoveStaConfig(); } catch (IOException) { }
        SayHeader();
        Schedule(SetTapMetric);
        if (KernelDriver) Start("boot (kernel driver: Windows keeps Wi-Fi)");
        else if (EffectiveMode() == NetMode.Concurrent) Start("boot (concurrent mode)");
        else
        {
            _handoff.Restore();
            // Networks lost by an earlier version or a card re-detected outside nekodrop.
            Schedule(() => WlanBackup.Restore(Say, TimeSpan.FromSeconds(30)));
        }
        lock (_lock) if (!_lifecycle.ShuttingDown) _watchdogTask = Task.Run(() => Watchdog(_cts.Token));
    }

    public void SetMode(NetMode mode)
    {
        lock (_lock) { _cfg.Mode = mode; _cfg.Save(); }
        Say($"mode: {mode}");
        // Saved as chosen; a card without a station runs Concurrent on demand.
        if (EffectiveMode() == NetMode.Concurrent) Start("mode changed");
        else Stop("mode changed", giveBack: true);
        Publish();
    }

    /// <summary>Experimental fast unlock of a passive 5 GHz channel (#11); a running radio restarts to take it.</summary>
    public void SetFastUnlock(bool on)
    {
        lock (_lock)
        {
            if (_cfg.FastUnlock == on) return;
            _cfg.FastUnlock = on;
            _cfg.Save();
        }
        Say($"experimental fast passive-channel unlock: {(on ? "on" : "off")}");
        if (_profile.Backend != RadioBackendKind.Mt7925 && State is RadioState.On or RadioState.Starting)
            Schedule(() => Relaunch(_channel == 0 ? _cfg.StartChannel : _channel));
        Publish();
    }

    /// <summary>Experimental coexistence plan (ForbiddenItlwm PR #30); a running radio restarts to take it.</summary>
    public void SetCoexPlan(bool on)
    {
        lock (_lock)
        {
            if (_cfg.CoexPlan == on) return;
            _cfg.CoexPlan = on;
            _cfg.Save();
        }
        Say($"experimental coexistence plan: {(on ? "on" : "off")}");
        if (_profile.Backend != RadioBackendKind.Mt7925 && State is RadioState.On or RadioState.Starting)
            Schedule(() => Relaunch(_channel == 0 ? _cfg.StartChannel : _channel));
        Publish();
    }

    /// <summary>Experimental high-throughput mode (AWDL HE80 TLV 12 + MTU 1500, #65); a running daemon restarts to take it.</summary>
    public void SetHighThroughput(bool on)
    {
        lock (_lock)
        {
            if (_cfg.HighThroughput == on) return;
            _cfg.HighThroughput = on;
            _cfg.Save();
        }
        Say($"experimental high-throughput mode (HE80 + MTU 1500): {(on ? "on" : "off")}");
        if (_profile.Backend != RadioBackendKind.Mt7925 && State is RadioState.On or RadioState.Starting)
            Schedule(() => Relaunch(_channel == 0 ? _cfg.StartChannel : _channel));
        Publish();
    }

    /// <summary>
    /// The user's manual card choice (Settings): a PCI hardware ID and a
    /// CardCatalog.ManualModels key, or "" and "" for automatic. Used only for a
    /// card the catalog does not recognize by its ID. Returns "" or why not.
    /// </summary>
    public string SetManualCard(string hardwareId, string model)
    {
        hardwareId = hardwareId.Trim();
        if (hardwareId == "") model = "";
        else if (CardCatalog.ManualProfile(hardwareId, model) is null ||
                 !Card.Candidates().Any(c => c.HardwareId.Equals(hardwareId, StringComparison.OrdinalIgnoreCase)))
            return "this model does not fit a present Wi-Fi card";
        bool switching;
        lock (_lock) switching = _wanted && (_cfg.ManualCard != hardwareId || _cfg.ManualModel != model);
        if (switching) Stop("changing the selected card", giveBack: true);
        lock (_lock)
        {
            _cfg.ManualCard = hardwareId;
            _cfg.ManualModel = model;
            _cfg.Save();
            Card.Manual = new(hardwareId, model);
        }
        Say(hardwareId == "" ? "card: automatic detection" : $"card: {hardwareId} chosen in settings as {model}");
        var selected = Card.Find();
        lock (_lock)
        {
            if (selected is { } c) { _profile = c.Profile; _caps = c.Profile.Capabilities; _cardLabel = $"{c.Profile.VendorName} {c.Profile.FamilyName}"; }
            else _cardLabel = "";
        }
        if (switching && _cfg.Mode != NetMode.Off) Start("selected card changed");
        else if (_wanted) Schedule(() => Relaunch(_channel == 0 ? _cfg.StartChannel : _channel));
        Publish();
        return "";
    }

    /// <summary>The client wants AirDrop now (opened the window, a phone nearby is sharing).</summary>
    public void Wake(bool retry = false)
    {
        lock (_lock)
        {
            if (_holdFirmwareRetry && !retry) return;
            _lastUse = DateTime.UtcNow;
        }
        if (_cfg.Mode != NetMode.Off) Start("woken");
    }

    public void SetE138IndoorCn(bool on)
    {
        int channel;
        lock (_lock)
        {
            if (_profile.Backend != RadioBackendKind.Mt7925 || _cfg.E138IndoorCn == on) return;
            _cfg.E138IndoorCn = on;
            _e138RejectedChannel = 0;
            channel = on && Mt7925RadioBackend.IsFastChannel(_e138PeerChannel) ? _e138PeerChannel : Mt7925RadioBackend.Channel;
            _cfg.Save();
        }
        if (State is RadioState.On or RadioState.Starting && _channel != channel)
            Schedule(() => Relaunch(channel));
        Publish();
    }

    public void Touch() { lock (_lock) _lastUse = DateTime.UtcNow; }

    public void Start(string why)
    {
        lock (_lock)
        {
            if (!_lifecycle.RequestStart()) return;
            if (_wanted && State is RadioState.On or RadioState.Starting) return;
            _wanted = true;
            _holdFirmwareRetry = false;
            _restarts = 0;
            _retryAt = DateTime.MinValue;
        }
        Say($"starting: {why}");
        // The peer's last channel even without a country (#4: the country only
        // arrives after the move, so every start sat on channel 6 first). On a
        // passive channel the radio waits for a beacon before transmitting, and
        // the 30 s check below falls back to the start channel.
        Schedule(() => Launch(_profile.Backend == RadioBackendKind.Mt7925 ? Mt7925RadioBackend.Channel :
            _cfg.PeerChannel != 0 ? _cfg.PeerChannel : _cfg.StartChannel));
    }

    public void Stop(string why, bool giveBack)
    {
        CancellationToken token;
        lock (_lock) { if (_lifecycle.ShuttingDown) return; token = _cts.Token; }
        try { Stop(why, giveBack, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    void Stop(string why, bool giveBack, CancellationToken token)
    {
        lock (_lock) { _wanted = false; _lifecycle.BeginStop(); _launchGen++; }
        Say($"stopping: {why}");
        // Serialized with launches (round 2 #7): a launch in progress sees
        // _wanted false at its next check and returns; then the card goes back.
        try
        {
            _launchGate.Wait(token);
            try
            {
                _daemons.Stop(_profile.Backend);
                try { Wlan.RemoveStaConfig(); } catch (IOException e) { Say("removing station config: " + e.Message); }
                if (giveBack) _handoff.Restore();
                lock (_lock) { State = RadioState.Off; _wifi = ""; _channel = 0; }
            }
            finally { _launchGate.Release(); }
        }
        finally
        {
            lock (_lock)
            {
                if (_lifecycle.EndStop()) Start("start requested while the radio stopped");
            }
        }
        Publish();
    }

    /// <summary>One launch at a time: the watchdog, a wake, a mode change and a channel move
    /// used to start radios concurrently and kill each other's (hardware, 2026-11-17).</summary>
    readonly SemaphoreSlim _launchGate = new(1, 1);

    void Launch(int channel)
    {
        _launchGate.Wait(_cts.Token);
        try { LaunchLocked(channel); }
        finally { _launchGate.Release(); }
    }

    void LaunchLocked(int channel)
    {
        if (!_wanted) return;
        bool indoorCn = _cfg.E138IndoorCn;
        int e138Channel = indoorCn && Mt7925RadioBackend.IsFastChannel(channel) && channel != _e138RejectedChannel
            ? channel : Mt7925RadioBackend.Channel;
        if (_profile.Backend == RadioBackendKind.Mt7925) channel = e138Channel;
        lock (_lock)
        {
            State = RadioState.Starting; _channel = channel; _detail = "";
            _earlyFirmwareError = false;
            _rxToUs = _awdldRxData = 0;
            // A scan the old radio never finished must not block auto-connect forever (Codex review #29).
            _scanBusy = false;
            _wantBootScan = false;
            _mtkBackgroundScanSsid = null;
            _channelOpen = false;
            _hiddenProbed.Clear();
            _launchGen++;
            _scanPending = [];
        }
        Publish();
        try
        {
            _daemons.Stop(_profile.Backend);
            string? staConf = null;
            var kernel = KernelDriver;
            if (!kernel && EffectiveMode() == NetMode.Concurrent)
            {
                var why = "";
                var cardFree = !(Card.Find() is { } c && Card.TakenByProxy(c));
                if (cardFree)
                {
                    try
                    {
                        var imported = _known.ImportFromWindows();
                        if (imported > 0) Say($"Wi-Fi: imported {imported} saved network(s) from Windows");
                    }
                    catch (Exception e) { Say("Wi-Fi: could not read Windows' saved networks: " + e.Message); }
                }
                // The user's choice wins over what Windows was connected to.
                var fresh = cardFree && !_userChose && !_userOff ? Wlan.Current(out why) : null;
                // Not beside a wired connection: that left two default routes (issue #1).
                var wired = fresh is null && _net is null && !_userChose && Wlan.WiredUp();
                if (wired) Say("Wi-Fi: a wired connection is up; not joining a saved network on its own");
                // If Windows is already in the middle of connecting at boot, wait briefly
                // instead of cutting it off; never call WlanConnect across saved profiles
                // (blocked cold start for 6 minutes with 23 profiles, #4).
                if (cardFree && !wired && !_userChose && !_userOff && fresh is null && _net is null && Wlan.IsConnecting())
                {
                    var end = DateTime.UtcNow + TimeSpan.FromSeconds(3);
                    while (DateTime.UtcNow < end && _wanted && fresh is null)
                    {
                        Thread.Sleep(250);
                        fresh = Wlan.Current(out why);
                        if (fresh is null && !Wlan.IsConnecting()) break;
                    }
                }
                if (fresh is not null)
                {
                    lock (_lock) _net = fresh;
                    _known.Remember(fresh.Ssid, fresh.Passphrase, fresh.PskHex, fresh.Open);
                    // A card whose station joins only 5 GHz (MT7902): Windows' 2.4 GHz access
                    // point is no use, so the radio looks for the network's 5 GHz one by name.
                    if (!_caps.StationOn24GHz && fresh.Channel <= 14)
                    {
                        Say($"Wi-Fi: Windows was on \"{fresh.Ssid}\" at 2.4 GHz; this card joins 5 GHz only, so nekodrop scans for its 5 GHz access point");
                        lock (_lock) { _net = null; _pendingConnect = (fresh.Ssid, null, null); _wantBootScan = true; }
                    }
                }
                var net = _userOff ? null : _net;
                lock (_lock) _staSsid = net?.Ssid ?? "";
                if (net is not null && (net.Open || net.Passphrase is not null || net.PskHex is not null))
                {
                    staConf = Wlan.WriteStaConfig(net);
                    Say($"Wi-Fi: joining \"{net.Ssid}\" ({net.Security}, channel {net.Channel}) beside AirDrop");
                }
                else if (net is null && !wired && !_userOff && !_userChose &&
                         why is "Wi-Fi is not connected" or "no WLAN interface" or "" &&
                         _known.All().Any(k => k.HasKey && k.AutoConnect))
                {
                    // Saved networks were imported into _known: start AirDrop at once and
                    // let the radio scan and join the strongest one in range (#4).
                    Say("Wi-Fi: Windows is not connected; AirDrop starts now and nekodrop will scan for a saved network");
                    lock (_lock) { _wifi = ""; _wantBootScan = true; }
                }
                else if (!string.IsNullOrEmpty(why))
                {
                    Say($"Wi-Fi: {why}; AirDrop runs without it");
                    var notConnected = why is "Wi-Fi is not connected" or "no WLAN interface" or "WLAN service unavailable";
                    lock (_lock) _wifi = notConnected ? "" : "unsupported: " + why;
                }
            }
            // With nekodrop-wlan.sys the card stays where it is: Windows runs
            // the station, the radio only drives AWDL through the driver.
            // Stop may have run meanwhile: never take the card or start a radio for it (Codex review #10).
            if (!_wanted) { lock (_lock) State = RadioState.Off; Publish(); return; }
            if (!kernel) TakeCard(Mt7925RadioBackend.IsFastChannel(e138Channel));
            else if (Card.Find() is { } kc) { lock (_lock) { _profile = kc.Profile; _caps = kc.Profile.Capabilities; } }
            if (!_wanted) { lock (_lock) State = RadioState.Off; Publish(); return; }
            bool mt7925 = _profile.Backend == RadioBackendKind.Mt7925;
            bool fastE138 = mt7925 && Mt7925RadioBackend.IsFastChannel(e138Channel);
            if (mt7925)
            {
                channel = e138Channel;
                lock (_lock)
                {
                    _channel = channel;
                    _e138PeerChannel = 0;
                    _mt7925Ready = _mt7925HostReady = _mt7925ChannelGranted = false;
                }
                _mt7925RxStreams = 1;
                ServiceConfig.EnsureSecureDirectory();
                _daemons.StopFile = Path.Combine(ServiceConfig.Folder, $"mt7925-{Guid.NewGuid():N}.stop");
            }
            var launch = fastE138 ? Mt7925RadioBackend.FastLaunch(_handoff.Mt7925Instance!, _daemons.StopFile!, channel) :
                CardCatalog.BuildRadioLaunch(_profile, channel, kernel, _cfg.Country, staConf, true, _cfg.FastUnlock,
                _cfg.CoexPlan, btCoexBalanced: true, highThroughput: _cfg.HighThroughput, instanceId: _handoff.Mt7925Instance,
                stopFile: _daemons.StopFile);
            lock (_lock) _startedAt = DateTime.UtcNow;
            int generation = _launchGen;
            var radio = _daemons.StartRadio(Path.Combine(_root, "radio", launch.ExeName), launch.Args, line =>
            {
                if (generation == Volatile.Read(ref _launchGen)) OnRadioLine(line);
            });
            // awdld connects to the radio's pipe; give the firmware time to boot.
            for (int i = 0; i < (mt7925 ? 650 : 100) && _wanted && State == RadioState.Starting && !radio.HasExited; i++)
            {
                if (mt7925 && _mt7925Ready) break;
                Thread.Sleep(100);
            }
            if (!_wanted) return;
            if (radio.HasExited) throw new InvalidOperationException("the radio exited during bring-up: " + _detail);
            if (mt7925 && !_mt7925Ready) throw new TimeoutException("MT7925 did not initialize within 65 seconds");
            string[] awdlArgs = fastE138 ? ["-c", channel.ToString(), "-r", "-s", _mt7925RxStreams.ToString()] : mt7925 ? ["-c", channel.ToString(), "-r", "-s", "1", "-l"] : _cfg.HighThroughput
                ? ["-c", channel.ToString(), "-H", "-M", "1500"]
                : ["-c", channel.ToString()];
            var awdld = _daemons.StartAwdl(Path.Combine(_root, "awdl", mt7925 && !fastE138 ? "awdld-mt7925.exe" : "awdld.exe"), awdlArgs, line =>
            {
                if (generation != Volatile.Read(ref _launchGen)) return;
                OnAwdldLine(line);
                if (mt7925 && !fastE138) ObserveE138Peer(line, generation);
            }, fastE138);
            if (mt7925)
            {
                for (int i = 0; i < 300 && _wanted && (!_mt7925HostReady || (fastE138 && !_mt7925ChannelGranted)) && !awdld.HasExited && !radio.HasExited; ++i)
                    Thread.Sleep(100);
                if (!_wanted) return;
                if (!_mt7925HostReady || awdld.HasExited || radio.HasExited)
                    throw new InvalidOperationException("MT7925 could not bring up the awdl0 host interface");
                if (fastE138 && !_mt7925ChannelGranted)
                    throw new InvalidOperationException($"MT7925 did not confirm channel {channel} residency");
                lock (_lock) State = RadioState.On;
                Publish();
            }
        }
        catch (Exception e)
        {
            try { Wlan.RemoveStaConfig(); } catch (IOException) { }
            var bind = e as CardBindException ?? e.InnerException as CardBindException;
            bool mt7925 = _profile.Backend == RadioBackendKind.Mt7925;
            if (mt7925)
            {
                _daemons.Stop(_profile.Backend);
                _handoff.Restore();
            }
            Say("start failed: " + (bind?.Message ?? e.Message));
            if (mt7925 && _wanted && Mt7925RadioBackend.IsFastChannel(e138Channel))
            {
                lock (_lock) _e138RejectedChannel = e138Channel;
                Say($"E138 channel {e138Channel} unavailable; returning to channel 6");
                LaunchLocked(Mt7925RadioBackend.Channel);
                return;
            }
            lock (_lock)
            {
                // Windows refusing the driver is not cured by retrying: no restart loop
                // (it ran five times, each time leaving the card without a driver).
                if (bind is not null || mt7925) _wanted = false;
                if (mt7925) _holdFirmwareRetry = true;
                State = _wanted || bind is not null || mt7925 ? RadioState.Error : RadioState.Off;
                _detail = bind?.Message ?? e.Message;
            }
            Publish();
        }
    }

    void ObserveE138Peer(string line, int generation)
    {
        const string marker = "AWDL peer channel sequence ";
        int start = line.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return;
        int channel = Mt7925RadioBackend.PreferredChannel(line[(start + marker.Length)..]);
        lock (_lock)
        {
            if (generation != _launchGen || _channel != Mt7925RadioBackend.Channel || _e138PeerChannel == channel) return;
            _e138PeerChannel = channel;
            if (!_cfg.E138IndoorCn || channel == 0 || channel == _e138RejectedChannel) return;
        }
        Schedule(() => FollowE138Peer(channel, generation));
    }

    // A peer can advertise its 5 GHz slots while transferring a file on channel 6.
    async Task FollowE138Peer(int channel, int generation)
    {
        while (!_cts.IsCancellationRequested)
        {
            await Task.Delay(1500, _cts.Token);
            if (!_wanted || !_cfg.E138IndoorCn || generation != Volatile.Read(ref _launchGen) || _e138PeerChannel != channel) return;
            if (State != RadioState.On || E138HasConnection()) continue;
            await _launchGate.WaitAsync(_cts.Token);
            try
            {
                if (!_wanted || !_cfg.E138IndoorCn || _channel != Mt7925RadioBackend.Channel ||
                    generation != _launchGen || _e138PeerChannel != channel) return;
                if (E138HasConnection()) continue;
                Say($"E138 peer advertises channel {channel} on channel 6; checking indoor CN 80 MHz profile");
                LaunchLocked(channel);
                return;
            }
            finally { _launchGate.Release(); }
        }
    }

    static bool E138HasConnection()
    {
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == "awdl0");
            if (nic is null) return false;
            var addresses = nic.GetIPProperties().UnicastAddresses.Select(a => Convert.ToHexString(a.Address.GetAddressBytes())).ToHashSet();
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c =>
                c.State is TcpState.Established or TcpState.SynSent or TcpState.SynReceived &&
                addresses.Contains(Convert.ToHexString(c.LocalEndPoint.Address.GetAddressBytes())));
        }
        catch (NetworkInformationException) { return true; }
    }

    /* awdld warns for every frame it does not parse, several a second (issue #1):
       the first is logged, then one count a minute. */
    readonly object _noiseLock = new();
    DateTime _noiseAt = DateTime.MinValue;
    int _noiseCount;

    void OnAwdldLine(string line)
    {
        if (_profile.Backend == RadioBackendKind.Mt7925 &&
            line.Contains(Mt7925RadioBackend.IsFastChannel(_channel) ? $"MT7925 fast host ready | ch{_channel}/80" : "host interface awdl0, index ",
                          StringComparison.Ordinal))
            _mt7925HostReady = true;
        if (line.Contains("unhandled frame", StringComparison.Ordinal))
        {
            string? summary = null;
            lock (_noiseLock)
            {
                var now = DateTime.UtcNow;
                if (_noiseAt == DateTime.MinValue) { _noiseAt = now; summary = line + " (repeats are counted once a minute)"; }
                else
                {
                    _noiseCount++;
                    if (now - _noiseAt >= TimeSpan.FromMinutes(1))
                    {
                        summary = $"{_noiseCount} more unhandled frames";
                        _noiseCount = 0;
                        _noiseAt = now;
                    }
                }
            }
            if (summary is not null) Say("awdld: " + summary);
            return;
        }
        Say("awdld: " + line);
        // "peers 1 | rx action 21, data 84 (15 joined) | ...": AWDL data from peers. The
        // RTL8852CE and MT7902 radios print no "rx:" line, so without this a channel move
        // (now reported by the RTL8852CE radio too, #32) never waited for a transfer to end.
        var m = AwdldRxData.Match(line);
        if (m.Success && long.TryParse(m.Groups[1].Value, out var data))
        {
            lock (_lock) RecordRx(data, ref _awdldRxData);
        }
    }

    static readonly System.Text.RegularExpressions.Regex AwdldRxData =
        new(@"\| rx action \d+, data (\d+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    long _awdldRxData;

    void RecordRx(long count, ref long previous)
    {
        if (count > previous) _lastData = _lastUse = DateTime.UtcNow;
        previous = count;
    }

    void OnRadioLine(string line)
    {
        Say("radio: " + line);
        if (_profile.Backend == RadioBackendKind.Mt7925)
        {
            lock (_lock)
            {
                if (line.EndsWith("MT7925 VHT80 RX streams=2", StringComparison.Ordinal)) _mt7925RxStreams = 2;
                else if (line.StartsWith("Local radio initialized;", StringComparison.Ordinal) ||
                    line.EndsWith($"MT7925 channel {_channel} AWDL pipe ready", StringComparison.Ordinal)) _mt7925Ready = true;
                else if (line.EndsWith($"MT7925 AWDL channel {_channel} ready for frames", StringComparison.Ordinal)) _mt7925ChannelGranted = true;
                else if (!_mt7925Ready) _detail = line;
            }
            return;
        }
        var at = line.IndexOf("radio: ", StringComparison.Ordinal);
        var text = at >= 0 ? line[(at + 7)..] : line;
        if (text.StartsWith("ready on channel", StringComparison.Ordinal))
        {
            bool bootScan, bootBackground;
            lock (_lock)
            {
                State = RadioState.On;
                bootScan = _wantBootScan;
                bootBackground = _pendingConnect is null;
                _wantBootScan = false;
                if (bootScan) _wifiDownSince = DateTime.MinValue;
            }
            Publish();
            if (bootScan) WifiScan(background: bootBackground);
        }
        else if (text.StartsWith("bring-up failed: ", StringComparison.Ordinal))
        {
            lock (_lock) _detail = text[17..];
        }
        else if (text.StartsWith("firmware/DMA error:", StringComparison.Ordinal))
        {
            // BE200 #53 reports this as soon as it says ready. AX201 #50
            // reached the same fatal path during its first Wi-Fi association.
            lock (_lock)
                if (_profile.Backend == RadioBackendKind.Iwx &&
                    DateTime.UtcNow - _startedAt <= TimeSpan.FromSeconds(30))
                    _earlyFirmwareError = true;
        }
        else if (text.StartsWith("rx: ", StringComparison.Ordinal))
        {
            // "... N addressed to us": transfers keep a channel move waiting.
            var parts = text.Split(' ');
            var i = Array.IndexOf(parts, "addressed");
            if (i > 0 && long.TryParse(parts[i - 1], out var n))
            {
                lock (_lock) RecordRx(n, ref _rxToUs);
            }
        }
        else if (text.Contains("transmitting allowed here", StringComparison.Ordinal))
        {
            // A beacon or AWDL peer unlocked a passive 5 GHz channel (#11):
            // do not bounce back to channel 6 after 30 s.
            lock (_lock) _channelOpen = true;
        }
        else if (text.StartsWith("event: ", StringComparison.Ordinal))
        {
            OnEvent(text[7..].Split(' ', 2));
        }
    }

    void OnEvent(string[] e)
    {
        var name = e[0];
        var value = e.Length > 1 ? e[1] : "";
        switch (name)
        {
            case "peer-country":
            case "country":
                if (value.Length == 2 && value != _cfg.Country)
                {
                    lock (_lock) { _cfg.Country = value; _cfg.Save(); }
                    Publish();
                }
                break;
            case "peer-channel":
                if (int.TryParse(value, out var ch) && (ch == 44 || ch == 149))
                {
                    lock (_lock) { _cfg.PeerChannel = ch; _cfg.Save(); }
                    if (_channel != ch) Schedule(() => MoveWhenIdle(ch));
                }
                break;
            case "channel":
                // "44 passive": no transmitting until a beacon or AWDL peer is heard, or
                // the firmware unlocks the channel; if it stays passive, go back to 6 (#11).
                if (value.EndsWith("active", StringComparison.Ordinal))
                {
                    lock (_lock) _channelOpen = true;
                }
                else if (value.EndsWith("passive", StringComparison.Ordinal))
                {
                    int gen, passiveCh;
                    lock (_lock) { gen = _launchGen; passiveCh = _channel; }
                    Schedule(async () =>
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), _cts.Token);
                        bool bounce;
                        lock (_lock)
                            bounce = State == RadioState.On && _launchGen == gen && _channel == passiveCh &&
                                     _channel > 14 && !_channelOpen && _rxToUs == 0 && _wifi != "connected";
                        if (bounce)
                        {
                            Say($"channel {passiveCh} stayed passive: back to {_cfg.StartChannel}");
                            lock (_lock) _cfg.PeerChannel = 0;
                            Relaunch(_cfg.StartChannel);
                        }
                    });
                }
                break;
            case "wifi":
                lock (_lock)
                {
                    if (value == "connected")
                    {
                        _wifiDownSince = DateTime.MaxValue;
                        _wifiError = "";
                        _mtkBackgroundScans = 0;
                    }
                    else if (_wifi == "connected" || _wifiDownSince == DateTime.MaxValue) _wifiDownSince = DateTime.UtcNow;
                    _wifi = value;
                }
                Publish();
                // A failed join may be aimed at a BSSID that is gone (#27: the
                // radio retried the old one every 5 s). If the scan it came from
                // is old, scan for the name and rejoin with what answers now.
                if (value == "failed")
                {
                    (string Ssid, string? Password, bool? Auto)? again = null;
                    lock (_lock)
                        if (_net is { } n && !_userOff && !_scanBusy && _pendingConnect is null &&
                            DateTime.UtcNow - _scanAt > StaleScan)
                            again = (n.Ssid, null, null);
                    if (again is { } a)
                    {
                        Say($"Wi-Fi: joining \"{a.Ssid}\" failed; scanning for it again");
                        lock (_lock) _pendingConnect = a;
                        WifiScan(a.Ssid);
                    }
                }
                break;
            case "bss":
            {
                // "<bssid> <channel> <dBm> <security> <ssid hex>"
                var f = value.Split(' ');
                if (f.Length == 5 && int.TryParse(f[1], out var bch) && int.TryParse(f[2], out var dbm))
                {
                    string ssid;
                    try { ssid = System.Text.Encoding.UTF8.GetString(Convert.FromHexString(f[4])); }
                    catch (FormatException) { break; }
                    lock (_lock)
                        _scanPending.Add(new JsonObject
                        {
                            ["bssid"] = f[0], ["channel"] = bch, ["dbm"] = dbm, ["security"] = f[3], ["ssid"] = ssid,
                        });
                }
                break;
            }
            case "scan-done":
                lock (_lock)
                {
                    // One row per network name, its strongest access point. A card whose
                    // station joins only 5 GHz (MT7902) lists 5 GHz ones only: a scan that
                    // missed a dual-band network's 5 GHz beacon otherwise had it join the
                    // 2.4 GHz one, which fails at once.
                    var on24 = _caps.StationOn24GHz;
                    _scan = _scanPending.Where(n => on24 || ((int?)n["channel"] ?? 0) > 14)
                        .GroupBy(n => (string?)n["ssid"] ?? "")
                        .Select(g => g.OrderByDescending(n => (int?)n["dbm"] ?? -127).First())
                        .OrderByDescending(n => (int?)n["dbm"] ?? -127).ToList();
                    _scanPending = [];
                    _scanBusy = false;
                    _mtkBackgroundScanSsid = null;
                    _scanAt = DateTime.UtcNow;
                }
                Publish();
                Schedule(AfterScan);
                break;
            case "scan-interrupted":
                string? pendingSsid = null;
                lock (_lock)
                {
                    _scanPending = [];
                    _scanBusy = false;
                    _scanAt = DateTime.UtcNow;
                    if (_mtkBackgroundScanSsid is { } hidden) _hiddenProbed.Remove(hidden);
                    _mtkBackgroundScanSsid = null;
                    if (value == "air-drop")
                    {
                        pendingSsid = _pendingConnect?.Ssid;
                    }
                    else if (_pendingConnect is not null)
                    {
                        _pendingConnect = null;
                        _pendingScans = 0;
                        _wifiError = "could not return to the AirDrop channel during the scan";
                    }
                }
                Publish();
                if (pendingSsid is not null) WifiScan(pendingSsid);
                break;
        }
    }

    int _moveGen;

    async Task MoveWhenIdle(int channel)
    {
        // Upstream waits 10 s without data before a move (kChannelMoveIdleUS).
        // No time limit: it gave up waiting after 120 s and moved anyway, which
        // restarted the radio in the middle of a send that was going fine on the
        // old channel (#9: 1.8 MB/s on 44, cut with TLS EOF 120 s after the
        // iPhone first named 149). One mover at a time, and none once the peer
        // names our channel again (#9's iPhone alternated 44 and 149).
        var gen = Interlocked.Increment(ref _moveGen);
        while (true)
        {
            if (!_wanted || _channel == channel || Volatile.Read(ref _moveGen) != gen || _cfg.PeerChannel != channel) return;
            if (DateTime.UtcNow - _lastData > TimeSpan.FromSeconds(10)) break;
            await Task.Delay(1000, _cts.Token);
        }
        if (_wanted && _channel != channel && Volatile.Read(ref _moveGen) == gen)
        {
            Say($"peer uses channel {channel}: moving there (country {_cfg.Country})");
            Relaunch(channel);
        }
    }

    void Relaunch(int channel)
    {
        _launchGate.Wait(_cts.Token);
        try
        {
            if (!_wanted) return;
            LaunchLocked(channel);
        }
        finally { _launchGate.Release(); }
    }

    async Task Watchdog(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await Task.Delay(2000, ct);
            if (!_wanted) continue;
            // Snapshots: Relaunch swaps the processes on another thread (Codex review #11).
            var radioDown = _daemons.RadioDown;
            var awdldDown = State is RadioState.On or RadioState.Error && _daemons.AwdlDown;
            // A radio that never says "ready" would hold Starting for good (Codex review #12).
            var startStuck = State == RadioState.Starting && _launchGate.CurrentCount > 0 &&
                             DateTime.UtcNow - _startedAt > TimeSpan.FromSeconds(60);
            lock (_lock)
            {
                if (_scanBusy && DateTime.UtcNow - _scanStartedAt > TimeSpan.FromSeconds(30))
                { _scanBusy = false; _scanPending = []; }
            }
            if ((radioDown || awdldDown || startStuck) && (State != RadioState.Starting || startStuck) &&
                _launchGate.CurrentCount > 0)
            {
                bool firmwareFault;
                lock (_lock)
                {
                    firmwareFault = _earlyFirmwareError;
                    if (firmwareFault) _holdFirmwareRetry = true;
                }
                if (firmwareFault)
                {
                    Stop("firmware error during startup; restoring the Windows driver", giveBack: true);
                    lock (_lock)
                    {
                        State = RadioState.Error;
                        _detail = "The Wi-Fi firmware stopped during startup. Select Retry to try again.";
                    }
                    Publish();
                    continue;
                }
                // Out of contiguous DMA memory (#30): six restarts 2.7 s apart all failed
                // the same way, while a start 16 s or 90 s later worked. Back off 5, 10, 20,
                // 30, 30 s before each restart, so Windows has time to free memory; every
                // other failure restarts at once as before.
                // The MT7902 reports the same transient condition using a different
                // diagnostic (#52): it needs lockable pages below 4 GiB.
                bool exhausted;
                lock (_lock)
                {
                    var dmaShortage = _detail.Contains("out of DMA memory", StringComparison.OrdinalIgnoreCase) ||
                                      _detail.Contains("DMA memory below 4 GiB: only", StringComparison.OrdinalIgnoreCase);
                    if (dmaShortage && _restarts < 5)
                    {
                        if (_retryAt == DateTime.MinValue)
                        {
                            var wait = TimeSpan.FromSeconds(Math.Min(30, 5 << _restarts));
                            _retryAt = DateTime.UtcNow + wait;
                            Say($"the radio found no contiguous DMA memory; trying again in {wait.TotalSeconds:0} s");
                        }
                        if (DateTime.UtcNow < _retryAt) continue;
                    }
                    _retryAt = DateTime.MinValue;
                    exhausted = ++_restarts > 5;
                }
                if (exhausted)
                {
                    Say("the radio keeps failing; giving the card back");
                    Stop("too many failures", giveBack: true);
                    lock (_lock) { State = RadioState.Error; _detail = "the radio keeps failing"; }
                    Publish();
                    continue;
                }
                Say(startStuck ? "the radio never became ready; restarting" : "a daemon stopped; restarting");
                Relaunch(_channel == 0 ? _cfg.StartChannel : _channel);
            }
            else if (State == RadioState.On && DateTime.UtcNow - _startedAt > TimeSpan.FromMinutes(2))
            {
                lock (_lock) _restarts = 0;
            }
            // Wi-Fi down for a while: look for a known network to join.
            var now = DateTime.UtcNow;
            var mtk = _profile.Backend == RadioBackendKind.MtkRadio;
            // A full MT792x scan takes the radio away from AWDL for ~10 seconds
            // (#54, #56). Don't start automatic retries during a transfer; if
            // no network joins, back off instead of breaking sync every 40 s.
            // An explicit Wi-Fi scan or connect is still available in the UI.
            var scanDelay = mtk ? Math.Min(300, 30 << Math.Min(_mtkBackgroundScans, 4)) : 30;
            if (EffectiveMode() == NetMode.Concurrent && State == RadioState.On && !_userOff && _wifi != "connected" &&
                !_scanBusy && now - _wifiDownSince > TimeSpan.FromSeconds(20) &&
                now - _scanAt > TimeSpan.FromSeconds(scanDelay) &&
                (!mtk || (now - _lastUse > TimeSpan.FromSeconds(10) &&
                          _known.All().Any(k => k is { HasKey: true, AutoConnect: true }))) &&
                !Wlan.WiredUp())
            {
                WifiScan(background: true);
            }
            if (EffectiveMode() == NetMode.OnDemand && State == RadioState.On &&
                DateTime.UtcNow - _lastUse > TimeSpan.FromSeconds(_cfg.IdleSeconds))
                Stop("idle", giveBack: true);
            if (DateTime.UtcNow - _probeAt >= TimeSpan.FromSeconds(15))
            {
                _probeAt = DateTime.UtcNow;
                try { await ProbeGateway(); } catch (Exception e) { Say("gateway probe: " + e.Message); }
            }
        }
    }

    DateTime _probeAt = DateTime.MinValue, _scanStartedAt = DateTime.MinValue;

    Task ProbeGateway()
    {
        bool wanted, connected;
        lock (_lock)
        {
            wanted = EffectiveMode() == NetMode.Concurrent && State == RadioState.On && !_userOff && _staSsid != "";
            connected = wanted && _wifi == "connected";
        }
        return _gateway.Check(wanted, connected);
    }

    void TakeCard(bool e138IndoorCn)
    {
        var card = Card.Find() ?? throw new InvalidOperationException(
            "no supported Wi-Fi card found (Settings > Wi-Fi card lets you choose the model by hand)");
        lock (_lock)
        {
            _profile = card.Profile;
            _cardLabel = $"{card.Profile.VendorName} {card.Profile.FamilyName}";
            _caps = card.Profile.Capabilities;
        }
        _handoff.Take(card, e138IndoorCn);
    }

    /// <summary>
    /// The "nekodrop" adapter after any wired one: with the automatic metric both
    /// got 25 and traffic could leave through Wi-Fi (issue #1).
    /// </summary>
    void SetTapMetric()
    {
        foreach (var family in new[] { "ipv4", "ipv6" })
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                foreach (var a in new[] { "interface", family, "set", "interface", "nekodrop", $"metric={TapMetric}" })
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi);
                if (p is null) continue;
                // Read before waiting: a full pipe would block netsh.
                var output = p.StandardOutput.ReadToEndAsync();
                var errors = p.StandardError.ReadToEndAsync();
                p.WaitForExit(10000);
                if (p is { HasExited: true, ExitCode: not 0 })
                {
                    // What netsh said, so the log tells a missing adapter from a refusal (issue #3).
                    var why = string.Join(" ", (output.Wait(1000) ? output.Result : "") + " " + (errors.Wait(1000) ? errors.Result : ""))
                        .Replace("\r", " ").Replace("\n", " ").Trim();
                    Say($"could not set the nekodrop adapter's {family} metric (netsh exit {p.ExitCode}): {why}");
                }
            }
            catch (Exception e) { Say("could not set the nekodrop adapter's metric: " + e.Message); }
        }
    }

    /// <summary>
    /// High enough that wired Ethernet always wins the default route: Windows
    /// often assigns RouteMetric 256 + InterfaceMetric 25 = 281 to Ethernet,
    /// which lost to nekodrop's earlier 75 + 75 = 150 (issue #11).
    /// </summary>
    const int TapMetric = 500;

    /// <summary>The card runs nekodrop's kernel Wi-Fi driver (nekodrop-wlan.sys).</summary>
    static bool KernelDriver => Card.Find() is { } k && Card.ByKernelDriver(k);

    void RestoreProfiles(string instanceId)
    {
        if (_lifecycle.ShuttingDown) WlanBackup.Restore(Say, TimeSpan.FromSeconds(60), instanceId);
        else Schedule(() => WlanBackup.Restore(Say, TimeSpan.FromSeconds(60), instanceId));
    }

    public void Suspend()
    {
        lock (_lock)
        {
            if (!_lifecycle.Suspend(_wanted)) return;
        }
        Stop("system suspend", giveBack: false);
    }

    public void Resume()
    {
        bool restart;
        lock (_lock)
        {
            if (!_lifecycle.Resume(out restart)) return;
            restart &= _cfg.Mode != NetMode.Off;
        }
        if (restart || EffectiveMode() == NetMode.Concurrent || KernelDriver) Start("system resume");
    }

    public void BeginShutdown()
    {
        lock (_lock)
        {
            if (!_lifecycle.Shutdown()) return;
            _wanted = false;
            _cts.Cancel();
        }
    }

    public void Dispose()
    {
        BeginShutdown();
        Task[] jobs;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            jobs = [.. _jobs, _watchdogTask];
        }
        try
        {
            try { Task.WhenAll(jobs).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Say("finishing service work: " + e.Message); }
            Stop("service stopping", giveBack: !KernelDriver, CancellationToken.None);
        }
        finally
        {
            _logger.Dispose();
            _cts.Dispose();
            _launchGate.Dispose();
        }
    }
}
