// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop.Service;

internal sealed class GatewayHealthProbe(Action<string> say, Action rejoin, Action restart)
{
    DateTime _connectedAt = DateTime.MaxValue;
    System.Net.IPAddress? _probeGateway;
    DateTime _rejoinAt = DateTime.MinValue;
    int _probeFails;
    bool _gatewayAnswered, _rejoinAsked;

    /// <summary>
    /// The link can look connected while nothing comes back from the access
    /// point (hardware, 2026-11-17: Windows lost the internet with the station
    /// still "connected"). Every 15 s the gateway on the "nekodrop" adapter is
    /// pinged; four misses in a row (a minute) make the station join again, and
    /// four more after that restart the radio. A gateway that never answered a
    /// ping since the join is not judged (some routers drop ICMP).
    /// </summary>
    public async Task Check(bool wanted, bool connected)
    {
        if (!wanted)
        {
            _connectedAt = DateTime.MaxValue;
            _probeFails = 0;
            _gatewayAnswered = _rejoinAsked = false;
            return;
        }
        if (!connected)
        {
            _connectedAt = DateTime.MaxValue;
            // A rejoin that never gets the link back escalates on its own clock (round 2 #10).
            if (_rejoinAsked && DateTime.UtcNow - _rejoinAt > TimeSpan.FromSeconds(90))
            {
                say("Wi-Fi did not come back after joining again; restarting the radio");
                _probeFails = 0;
                _rejoinAsked = false;
                restart();
                return;
            }
            // The rejoin we asked for disconnects briefly: keep the episode, so a
            // join that stays broken still escalates (Codex review #15).
            if (!_rejoinAsked)
            {
                _probeFails = 0;
                _gatewayAnswered = false;
            }
            return;
        }
        if (_connectedAt == DateTime.MaxValue) _connectedAt = DateTime.UtcNow;
        if (DateTime.UtcNow - _connectedAt < TimeSpan.FromSeconds(20)) return; /* DHCP first */
        var adapter = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(n => n.Name == "nekodrop" && n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up);
        var props = adapter?.GetIPProperties();
        static bool V4(System.Net.IPAddress a) =>
            a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !a.Equals(System.Net.IPAddress.Any);
        var gateway = props?.GatewayAddresses.Select(g => g.Address).FirstOrDefault(V4);
        var source = props?.UnicastAddresses.Select(u => u.Address).FirstOrDefault(V4);
        if (gateway is null || source is null)
        {
            // No DHCP gateway long after the join is a failure too (Codex review #18).
            if (DateTime.UtcNow - _connectedAt > TimeSpan.FromSeconds(90)) Failed("no gateway from DHCP");
            return;
        }
        if (!gateway.Equals(_probeGateway))
        {
            // Another network or router: its ICMP behaviour is learned afresh (Codex review #19).
            _probeGateway = gateway;
            _gatewayAnswered = false;
            _probeFails = 0;
        }
        var answered = false;
        for (int i = 0; i < 3 && !answered; i++)
            answered = await Task.Run(() => Icmp.Ping(source, gateway, 1000));
        if (answered)
        {
            if (_probeFails >= 4) say($"the gateway {gateway} answers again");
            _probeFails = 0;
            _gatewayAnswered = true;
            _rejoinAsked = false;
            return;
        }
        if (!_gatewayAnswered) return; /* a router that drops ICMP is not judged */
        Failed($"the gateway {gateway} does not answer");
    }

    /// <summary>One more failed probe: four in a row rejoin, four more restart the radio.</summary>
    void Failed(string why)
    {
        _probeFails++;
        if (_probeFails == 4)
        {
            say($"{why} for a minute; joining Wi-Fi again");
            _rejoinAsked = true;
            _rejoinAt = DateTime.UtcNow;
            rejoin();
        }
        else if (_probeFails >= 8)
        {
            say($"{why} after joining again; restarting the radio");
            _probeFails = 0;
            _rejoinAsked = false;
            restart();
        }
    }

}
