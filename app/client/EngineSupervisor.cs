// SPDX-License-Identifier: GPL-2.0-only

namespace NekoDrop;

internal sealed class EngineSupervisor(App app)
{
    internal void Start()
    {
        if (app.Engine.Running) return;
        try { Identity.Ensure(); } catch (Exception e) { app.Model.Detail = L.T("err.identity") + e.Message; }
        _engineIf = AwdlIndex();
        _notReceivingSince = null;
        if (!app.Engine.Start(app.Settings, out var error)) app.Model.Detail = L.T("err.engine") + error;
    }

    int _engineIf = -1;

    /// <summary>awdl0's interface index (-1 when absent): a new one means awdld re-created it.</summary>
    static int AwdlIndex()
    {
        try
        {
            foreach (var n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                if (n.Name == "awdl0" && n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
                    return n.GetIPProperties().GetIPv6Properties().Index;
        }
        catch (Exception) { }
        return -1;
    }

    /// <summary>
    /// Keeps AirDrop discoverable without anyone restarting anything: the engine
    /// comes back if it exits, and starts over when awdl0 is re-created (a radio
    /// restart gives it a new interface the old sockets do not belong to).
    /// </summary>
    internal void Tick()
    {
        if (!app.Settings.Discoverable || (string?)app.Service.Last?["radio"] != "on") return;
        var now = AwdlIndex();
        if (now < 0) return; /* no awdl0 yet: wait for awdld */
        if (!app.Engine.Running)
        {
            Start();
        }
        else if (_engineIf < 0)
        {
            // The engine started before awdl0 existed and binds to it by itself (its
            // link watcher polls every second). Restarting it here killed it just as
            // the iPhone that woke the card had found it: the PC dropped out of the
            // share sheet until it was reopened (#32, #35).
            _engineIf = now;
        }
        else if (now != _engineIf
                 || _notReceivingSince is { } since && DateTime.UtcNow - since > TimeSpan.FromSeconds(30))
        {
            app.Engine.Dispose();
            Start();
        }
    }

    DateTime? _notReceivingSince;

    /// <summary>The engine again (a new identity, or Contacts Only switched): it reads both when it starts.</summary>
    internal void Restart()
    {
        app.Engine.Dispose();
        if (app.Settings.Discoverable) Start();
    }

    System.Windows.Threading.DispatcherTimer? _appleIdTimer;

    /// <summary>
    /// Keeps a signed-in Apple ID's certificate and record fresh (appleid.exe
    /// renews them ahead of expiry, and re-reads the iCloud contacts): soon
    /// after start, then every 12 hours. A new certificate restarts the engine.
    /// </summary>
    internal void KeepAppleIdFresh()
    {
        _appleIdTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _appleIdTimer.Tick += async (_, _) =>
        {
            _appleIdTimer.Interval = TimeSpan.FromHours(12);
            if (!app.Settings.AppleIdOn || AppleId.Source != "appleid") return;
            var before = AppleId.CertificateUntil;
            var result = await AppleId.Refresh();
            if (result == 0 && AppleId.CertificateUntil != before) Restart();
        };
        _appleIdTimer.Start();
    }

    internal bool WaitingForInterface => app.Engine.Running && _engineIf < 0;

    internal void ObserveReceiving(bool on) => _notReceivingSince = on ? null : _notReceivingSince ?? DateTime.UtcNow;
}
