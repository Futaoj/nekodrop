// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json.Nodes;

namespace NekoDrop.Service;

static class RadioSettingsSelfTest
{
    public static List<string> Run()
    {
        var failures = new List<string>();
        void Check(bool ok, string why) { if (!ok) failures.Add("radio settings: " + why); }

        var cfg = new ServiceConfig { PeerChannel = 149, CoexPlan = true, IdleSeconds = 30 };
        int saves = 0;
        List<RadioSettingsRestart> restarts = [];
        var settings = new RadioSettingsState();
        void Submit(RadioSettingsPatch patch, Supervisor.RadioState state, bool wanted = true, bool stationTransition = false) =>
            settings.Apply(cfg, patch, () => saves++, epoch: 8,
                Supervisor.CanRestartForRadioSettings(wanted, state, stationTransition), restarts.Add);

        var batch = RadioSettingsPatch.Parse(JsonNode.Parse("""
            {"do":"radio-settings","pinChannel":44,"fastUnlock":true,"highThroughput":true,"keepWindowsMac":false}
            """)!.AsObject())!;
        Submit(batch, Supervisor.RadioState.On);
        var applied = RadioLaunchSettings.Read(cfg);
        Check(saves == 1 && restarts.Count == 1, "one active save persists and requests one restart");
        Check(applied.PinChannel == 44 && applied.FastUnlock && applied.HighThroughput && !applied.KeepWindowsMac &&
              applied.CoexPlan && cfg.PeerChannel == 0 && cfg.IdleSeconds == 30,
              "the launch reads the final batch, clears the learned peer, and preserves omitted settings");
        Submit(batch, Supervisor.RadioState.On);
        Check(saves == 1 && restarts.Count == 1, "saving identical values is a no-op");

        Submit(new(StationWifi6: true), Supervisor.RadioState.Off, wanted: false);
        Check(saves == 2 && restarts.Count == 1 && cfg.StationWifi6, "saving while off persists without starting the radio");
        Submit(new(QuickReleaseOnDemand: true, IdleSeconds: 900), Supervisor.RadioState.On);
        Check(saves == 3 && restarts.Count == 1 && cfg.QuickReleaseOnDemand && cfg.IdleSeconds == 600,
              "idle and hand-back preferences keep their old validation and do not restart");
        Check(!Supervisor.CanRestartForRadioSettings(true, Supervisor.RadioState.On, stationTransition: true) &&
              !Supervisor.CanRestartForRadioSettings(false, Supervisor.RadioState.Starting, stationTransition: false),
              "a station transition or a pending stop skips a settings restart");

        var old = restarts[0];
        Submit(new(PinChannel: 149), Supervisor.RadioState.Starting);
        var current = restarts[^1];
        Check(!settings.NeedsRestart(old, 8) && settings.NeedsRestart(current, 8) &&
              !settings.NeedsRestart(current, 9),
              "only the latest unapplied request for this start/stop epoch can restart");
        Check(RadioLaunchSettings.Read(cfg).ResolveChannel(44, 6, 0, settings.PinChanged) == 149 && cfg.FastUnlock,
              "a later pin-only change uses the latest channel and keeps the other launch options");
        settings.Launched(settings.Revision);
        Check(!settings.NeedsRestart(current, 8), "a startup already using the new settings satisfies the pending restart");

        Submit(new(PinChannel: 0), Supervisor.RadioState.On);
        Check(RadioLaunchSettings.Read(cfg).ResolveChannel(149, 6, 149, settings.PinChanged) == 6,
              "unpinning a running radio starts on the default channel");

        Check(RadioSettingsPatch.Parse(JsonNode.Parse("""{"pinChannel":36,"fastUnlock":false}""")!.AsObject()) is null &&
              RadioSettingsPatch.Parse(JsonNode.Parse("""{"pinChannel":6,"fastUnlock":"false"}""")!.AsObject()) is null,
              "reject an invalid channel or field type as a whole");

        try
        {
            _ = new RadioSettingsPatch(FastUnlock: false, PinChannel: 44).Apply(cfg, () => throw new IOException("test"));
            Check(false, "a persistence error must reach the caller");
        }
        catch (IOException)
        {
            Check(cfg.FastUnlock && cfg.PinChannel == 0, "a failed save restores the previous settings");
        }

        var station = new RadioSettingsState();
        var retainedCfg = new ServiceConfig();
        List<RadioSettingsRestart> stationRestarts = [];
        bool FullResume(NetMode selected = NetMode.Concurrent, NetMode mode = NetMode.Concurrent, bool current = true) =>
            Supervisor.NeedsStationRestartForSettings(selected, mode, current, station.HasUnappliedChanges);
        Check(!FullResume(), "resume unchanged settings on the retained station");

        station.Apply(retainedCfg, new(PinChannel: 44), () => { }, 11, canRestart: false, stationRestarts.Add);
        Check(stationRestarts.Count == 0 && FullResume() && retainedCfg.PinChannel == 44,
              "saving while Off leaves the station alone and a later resume needs a fresh launch");
        Check(!FullResume(selected: NetMode.Off, mode: NetMode.Off) && !FullResume(mode: NetMode.Off) &&
              !FullResume(current: false),
              "a pause or superseded resume cannot restart for pending settings");
        station.Launched(station.Revision);

        Check(!FullResume(), "the resume can begin with settings matching the radio");
        station.Apply(retainedCfg, new(FastUnlock: true), () => { }, 12, canRestart: false, stationRestarts.Add);
        Check(stationRestarts.Count == 0 && FullResume() && retainedCfg.FastUnlock,
              "a patch saved during warm attachment requires one fresh launch on completion");
        station.Launched(station.Revision);
        Check(!FullResume(), "starting the latest settings clears the replacement launch");

        var modeCfg = new ServiceConfig { Mode = NetMode.Off };
        modeCfg.UnsupportedNetworks["test"] = new UnsupportedNetwork { Reason = "test" };
        var modePatch = RadioSettingsPatch.Parse(JsonNode.Parse("""
            {"do":"radio-settings","mode":"concurrent","pinChannel":44,"stationWifi6":true}
            """)!.AsObject())!;
        var modeState = new RadioSettingsState();
        int modeSaves = 0;
        modeState.Apply(modeCfg, modePatch, () =>
        {
            modeSaves++;
            Check(modeCfg.Mode == NetMode.Concurrent && modeCfg.PinChannel == 44 && modeCfg.StationWifi6 &&
                  modeCfg.UnsupportedNetworks.Count == 0, "the mode and wireless fields are persisted together");
        }, epoch: 13, canRestart: false, _ => Check(false, "mode startup must own the combined launch"));
        Check(modeSaves == 1 && RadioLaunchSettings.Read(modeCfg).ResolveChannel(null, 6, 149, modeState.PinChanged) == 44,
              "the first launch in Concurrent mode uses the pinned channel from the combined save");
        Check(RadioSettingsPatch.Parse(JsonNode.Parse("""{"mode":"invalid","pinChannel":44}""")!.AsObject()) is null,
              "a combined command rejects an unknown mode");

        return failures;
    }
}
