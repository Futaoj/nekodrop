// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop.Service;

internal sealed class DriverHandoffManager(string root, ServiceConfig config, object configLock, Action<string> say,
                                          Action<string> restoreProfiles)
{
    public string? Mt7925Instance { get; private set; }

    public void Take(Card.Info card, bool e138IndoorCn)
    {
        if (card.Profile.Backend == RadioBackendKind.Mt7925)
        {
            TakeMt7925(card, e138IndoorCn);
            return;
        }
        if (Card.TakenByProxy(card)) return;
        // Only the vendor's INF is the one to give the card back to, never the proxy's (issue #12).
        // Not checked against the vendor's provider names: OEM repackages of
        // Intel's driver carry other names, and refusing them would leave the
        // card with no driver to go back to.
        if (card.InfPath != "" && !Card.BoundToProxy(card))
        {
            lock (configLock) { config.VendorInf = card.InfPath; config.Save(); }
        }
        // Windows' saved networks live under its WLAN interface, which goes away
        // with the card and may come back with a new GUID: put back any that
        // went missing, then back them all up before taking the card.
        if (!Card.BoundToProxy(card))
        {
            WlanBackup.Restore(say, TimeSpan.Zero, card.InstanceId);
            WlanBackup.Save(say, card.InstanceId);
        }
        var inf = Path.Combine(root, "driver", card.Profile.ProxyInfName);
        say($"taking the card from {Path.GetFileName(card.InfPath)}");
        try { Card.Bind(card.HardwareId, inf); }
        catch (CardBindException e)
        {
            // A failed bind can leave the card with no driver at all, and so
            // Windows without Wi-Fi (issue #3): give it straight back.
            say("taking the card failed: " + e.Message);
            Restore();
            throw;
        }
        // The proxy's device interface appears once the UMDF host has started.
        for (int i = 0; i < 300; i++)
        {
            var now = Card.Find(card.InstanceId);
            if (now is not null && Card.TakenByProxy(now)) return;
            Thread.Sleep(100);
        }
        // Bound but never started (issue #12: Windows 10, then "register proxy not
        // openable (error 259)" in a loop with the card held): say why, give it back.
        var after = Card.Find(card.InstanceId);
        var state = after is null ? "the card disappeared"
            : $"driver service '{after.Service}', provider '{after.Provider}', INF {Path.GetFileName(after.InfPath)}, " +
              $"Device Manager problem code {after.Problem}";
        say("the register proxy did not start: " + state);
        Restore();
        throw new CardBindException($"the register proxy was bound but did not start ({state})", new TimeoutException());
    }

    void TakeMt7925(Card.Info card, bool fast)
    {
        Mt7925Driver.RequireSingleBoard(card);
        string inf = Path.Combine(root, "driver", fast ? Mt7925RadioBackend.FastInf : card.Profile.ProxyInfName);
        string driver = Path.GetDirectoryName(inf)!;
        string driverName = Path.GetFileNameWithoutExtension(inf);
        if (fast && !File.Exists(Path.Combine(driver, "winawdl_regproxy.dll")))
            throw new FileNotFoundException("Missing the E138 register-proxy driver");
        foreach (var file in new[] { inf, Path.Combine(driver, driverName + ".sys"), Path.Combine(driver, driverName + ".cat"),
            Path.Combine(root, "radio", fast ? Mt7925RadioBackend.FastExe : RadioBackends.Get(card.Profile.Backend).ExeName),
            Path.Combine(root, "awdl", fast ? "awdld.exe" : "awdld-mt7925.exe"), Path.Combine(root, "awdl", "wintun.dll"),
            Path.Combine(Mt7925RadioBackend.FirmwareDirectory, "WIFI_MT7925_PATCH_MCU_1_1_hdr.bin"),
            Path.Combine(Mt7925RadioBackend.FirmwareDirectory, "WIFI_RAM_CODE_MT7925_1_1.bin") })
            if (!File.Exists(file)) throw new FileNotFoundException($"The installed MT7925 package is missing {file}");

        // The E138 may already have an older experimental RegProxy. Keep a compatible Windows
        // network driver for rollback even on the first session after migrating from that setup.
        bool onWindowsWifi = CardCatalog.IsVendorProviderMatch(card.Profile, card.Provider) && File.Exists(card.InfPath);
        string vendorInf = onWindowsWifi ? card.InfPath : Mt7925Driver.VendorInf(card, config.VendorInf);
        lock (configLock) { config.VendorInf = vendorInf; config.Save(); }
        Mt7925Instance = card.InstanceId;
        byte[] requestedInf = File.ReadAllBytes(inf);
        bool Matches(Card.Info active) => Mt7925Driver.MatchesPackage(active, fast ? "WUDFRd" : card.Profile.ProxyService, requestedInf);
        if (Matches(card))
        {
            // The kernel permits only one START per prepared device. A new process may
            // follow a prior session or an interrupted service without an intervening bind.
            say("restarting MT7925 device " + card.InstanceId);
            Mt7925Driver.Restart(card);
        }
        else
        {
            if (onWindowsWifi)
            {
                WlanBackup.Restore(say, TimeSpan.Zero, card.InstanceId);
                WlanBackup.Save(say, card.InstanceId);
            }
            say($"binding {Path.GetFileName(inf)} to {card.InstanceId}");
            Mt7925Driver.Bind(card, inf);
        }
        for (int i = 0; i < 300; ++i)
        {
            if (Card.Find(card.InstanceId) is { } active && Matches(active)) return;
            Thread.Sleep(100);
        }
        throw new CardBindException("MT7925 driver did not start; see Device Manager for the selected PCI instance",
            new TimeoutException());
    }

    public void Restore()
    {
        Card.WaitForPendingBind();
        var card = Card.Find(Mt7925Instance);
        if (card?.Profile.Backend == RadioBackendKind.Mt7925)
        {
            if (Card.BoundToProxy(card) || Mt7925Instance is not null ||
                card.Provider.Equals("NekoDrop MT7925 Fast", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    if (!CardCatalog.IsVendorProviderMatch(card.Profile, card.Provider) || card.Problem != 0)
                    {
                        string inf = Mt7925Driver.VendorInf(card, config.VendorInf);
                        say($"returning {card.InstanceId} to {Path.GetFileName(inf)}");
                        Mt7925Driver.Bind(card, inf);
                        restoreProfiles(card.InstanceId);
                    }
                    Mt7925Instance = null;
                }
                catch (Exception e) { say("giving the MT7925 back to Windows failed: " + e.Message); }
            }
            return;
        }
        // Ours (running or not), or left with no driver by a failed bind: the vendor's driver goes back on.
        if (card is null || (!Card.BoundToProxy(card) && card.InfPath != "")) return;
        var vendor = card.Profile.VendorName;
        if (config.VendorInf == "" || !File.Exists(config.VendorInf))
        {
            say($"cannot give the card back: {vendor}'s INF is not known; run give-card.ps1");
            return;
        }
        var fullInf = Path.GetFullPath(config.VendorInf);
        var infDir = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF"));
        var infRoot = infDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullInf.StartsWith(infRoot, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(fullInf), infDir.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
            !System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(fullInf), @"^oem\d+\.inf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase) ||
            (File.GetAttributes(fullInf) & FileAttributes.ReparsePoint) != 0)
        {
            say($"refusing untrusted VendorInf path: {config.VendorInf}");
            return;
        }
        // An earlier build recorded the proxy's own INF as Intel's (issue #12):
        // binding it again would keep Windows without Wi-Fi.
        try
        {
            if (File.ReadAllText(fullInf).Contains(card.Profile.ProxyInfStem, StringComparison.OrdinalIgnoreCase))
            {
                say($"{Path.GetFileName(fullInf)} on record is nekodrop's own driver, not {vendor}'s; " +
                    $"run Start menu > nekodrop - restore Windows Wi-Fi to get {vendor}'s driver back");
                lock (configLock) { config.VendorInf = ""; config.Save(); }
                return;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            say($"cannot check the recorded vendor INF: {e.Message}");
            return;
        }
        try
        {
            say($"giving the card back to {Path.GetFileName(fullInf)}");
            Card.BindNow(card.HardwareId, fullInf);
            // Once the vendor driver's WLAN interface is up, put back the saved networks it lacks.
            restoreProfiles(card.InstanceId);
        }
        catch (Exception e) { say("giving the card back failed: " + e.Message); }
    }
}
