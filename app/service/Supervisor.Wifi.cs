// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json.Nodes;

namespace NekoDrop.Service;

public sealed partial class Supervisor
{
    void RadioCommand(string line) => _daemons.Send(line);

    /// <summary>Refreshes the list; `ssid` makes it a directed scan (hidden networks).</summary>
    public void WifiScan(string? ssid = null, bool background = false)
    {
        bool mtkBackground;
        lock (_lock)
        {
            if (State != RadioState.On || _profile.Backend == RadioBackendKind.Mt7925 || (background && _scanBusy)) return;
            mtkBackground = background && _profile.Backend == RadioBackendKind.MtkRadio;
            if (mtkBackground && _mtkBackgroundScans < 4) _mtkBackgroundScans++;
            _scanPending = [];
            _scanBusy = true;
            _scanStartedAt = DateTime.UtcNow;
            _mtkBackgroundScanSsid = mtkBackground ? ssid : null;
        }
        var cmd = mtkBackground ? "scan-bg" : "scan";
        RadioCommand(string.IsNullOrEmpty(ssid) ? cmd : cmd + " " + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(ssid)));
        Publish();
    }

    /// <summary>Joins `ssid` (from the last scan). Returns "" or why not.</summary>
    public string WifiConnect(string ssid, string? password, bool? autoConnect, bool hidden)
    {
        if (!Wlan.ValidStationField(ssid) || !Wlan.ValidStationField(password))
            return "Wi-Fi credentials contain a control character";
        // Only Concurrent runs a station beside AirDrop. In On demand / Off the
        // relaunch below joined nothing and only restarted the radio, which
        // reset discovery each time the user tried again (#11).
        if (EffectiveMode() != NetMode.Concurrent) return "needs concurrent mode";
        JsonObject? target;
        bool stale;
        lock (_lock)
        {
            target = _scan.FirstOrDefault(n => (string?)n["ssid"] == ssid);
            stale = DateTime.UtcNow - _scanAt > StaleScan;
        }
        // An iPhone hotspot comes back with a new BSSID: joining the address
        // from an old scan sent every authentication into the void until a later
        // scan happened to catch the new one (#27). Look by name again first.
        var isHidden = hidden || _known.Find(ssid)?.Hidden == true;
        if (target is not null && stale && !_scanBusy && State == RadioState.On)
        {
            lock (_lock) _pendingConnect = (ssid, password, autoConnect);
            WifiScan(ssid);
            return "";
        }
        if (target is null)
        {
            if (_scanBusy)
            {
                if (!isHidden) return "still scanning; try again in a moment";
                // Queue directed scan after the active wildcard scan finishes (#50).
                lock (_lock) _pendingConnect = (ssid, password, autoConnect);
                return "";
            }
            // Not in the list (hidden, or out of the last scan): look for it by name first.
            lock (_lock) _pendingConnect = (ssid, password, autoConnect);
            WifiScan(ssid);
            return "";
        }
        var reason = _station.Prepare(target, ssid, password, autoConnect, hidden, out var net);
        if (reason.Length != 0) return reason;
        lock (_lock)
        {
            _net = net;
            _userChose = true;
            _userOff = false;
            _wifiError = "";
            _staSsid = ssid;
        }
        Say($"Wi-Fi: joining \"{ssid}\" (chosen in nekodrop)");
        Schedule(() => Relaunch(_channel == 0 ? _cfg.StartChannel : _channel));
        return "";
    }

    public void WifiDisconnect()
    {
        lock (_lock)
        {
            _userOff = true;
            _userChose = false;
            _net = null;
            _staSsid = "";
            _wifi = "";
        }
        Say("Wi-Fi: disconnected by the user");
        Publish();
        Schedule(() => Relaunch(_channel == 0 ? _cfg.StartChannel : _channel));
    }

    public void WifiForget(string ssid)
    {
        _known.Forget(ssid);
        if (ssid == _staSsid) WifiDisconnect();
        else Publish();
    }

    public void WifiAuto(string ssid, bool on)
    {
        _known.SetAutoConnect(ssid, on);
        if (on) lock (_lock) _hiddenProbed.Remove(ssid);
        Publish();
    }

    /// <summary>After a scan: a pending connect by name, or auto-connect when Wi-Fi is down.</summary>
    void AfterScan()
    {
        (string Ssid, string? Password, bool? Auto)? pending;
        bool found = false, retry = false;
        lock (_lock)
        {
            pending = _pendingConnect;
            if (pending is { } request)
            {
                found = _scan.Any(n => (string?)n["ssid"] == request.Ssid);
                retry = !found && _pendingScans < 2;
                if (retry) _pendingScans++;
                else { _pendingScans = 0; _pendingConnect = null; }
            }
        }
        if (pending is { } pc)
        {
            // A scan hears a DFS channel's access point only by its beacons, and
            // one scan in three missed the MT7902's 5 GHz one: look twice more.
            if (retry)
            {
                WifiScan(pc.Ssid);
                return;
            }
            var why = found ? WifiConnect(pc.Ssid, pc.Password, pc.Auto, false) : $"\"{pc.Ssid}\" was not found";
            if (why != "") lock (_lock) _wifiError = why;
            Publish();
            return;
        }
        if (_userOff || EffectiveMode() != NetMode.Concurrent || _wifi == "connected") return;
        // Auto-join can restart the radio. Don't do that to an AirDrop transfer
        // that started during the scan's home windows (#54/#56).
        if (_profile.Backend == RadioBackendKind.MtkRadio &&
            DateTime.UtcNow - _lastUse <= TimeSpan.FromSeconds(10)) return;
        if (DateTime.UtcNow - _wifiDownSince < TimeSpan.FromSeconds(20)) return;
        // Beside a wired connection Wi-Fi is joined only from the Wi-Fi window (issue #1).
        if (Wlan.WiredUp()) return;
        JsonObject? best;
        lock (_lock)
            best = _scan.Where(n => WifiStationCoordinator.Joinable.Contains((string?)n["security"] ?? "") &&
                                    _known.Find((string?)n["ssid"] ?? "") is { HasKey: true, AutoConnect: true })
                        .OrderByDescending(n => (int?)n["dbm"] ?? -127).FirstOrDefault();
        if (best is null)
        {
            string? nextHidden = null;
            lock (_lock)
            {
                nextHidden = _known.All()
                    .FirstOrDefault(k => k is { HasKey: true, AutoConnect: true, Hidden: true } && !_hiddenProbed.Contains(k.Ssid))
                    ?.Ssid;
                if (nextHidden is not null) _hiddenProbed.Add(nextHidden);
            }
            if (nextHidden is not null) WifiScan(nextHidden, background: true);
            return;
        }
        var ssid = (string?)best["ssid"] ?? "";
        Say($"Wi-Fi: auto-connecting to \"{ssid}\"");
        WifiConnect(ssid, null, null, false);
    }
}
