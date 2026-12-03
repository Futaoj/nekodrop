// SPDX-License-Identifier: GPL-2.0-only
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace NekoDrop.Service;

internal readonly record struct RadioLaunchSettings(
    bool FastUnlock, bool CoexPlan, int PinChannel, bool HighThroughput, bool DataPlaneAccel,
    bool StationWifi6, bool KeepWindowsMac)
{
    public static RadioLaunchSettings Read(ServiceConfig cfg) =>
        new(cfg.FastUnlock, cfg.CoexPlan, cfg.PinChannel, cfg.HighThroughput, cfg.DataPlaneAccel,
            cfg.StationWifi6, cfg.KeepWindowsMac);

    public void Store(ServiceConfig cfg)
    {
        cfg.FastUnlock = FastUnlock;
        cfg.CoexPlan = CoexPlan;
        cfg.PinChannel = PinChannel;
        cfg.HighThroughput = HighThroughput;
        cfg.DataPlaneAccel = DataPlaneAccel;
        cfg.StationWifi6 = StationWifi6;
        cfg.KeepWindowsMac = KeepWindowsMac;
    }

    public int ResolveChannel(int? requested, int start, int peer, bool pinChanged) =>
        PinChannel != 0 ? PinChannel : pinChanged ? start : requested ?? (peer != 0 ? peer : start);
}

internal sealed record RadioSettingsPatch(
    bool? FastUnlock = null, bool? CoexPlan = null, int? PinChannel = null, bool? HighThroughput = null,
    bool? DataPlaneAccel = null, bool? StationWifi6 = null, bool? KeepWindowsMac = null,
    bool? QuickReleaseOnDemand = null, int? IdleSeconds = null, NetMode? Mode = null)
{
    static readonly JsonSerializerOptions PipeOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<NetMode>(allowIntegerValues: false) }
    };

    public static bool ValidChannel(int channel) => channel is 0 or 6 or 44 or 149;

    public static RadioSettingsPatch? Parse(JsonObject command)
    {
        try
        {
            var patch = command.Deserialize<RadioSettingsPatch>(PipeOptions);
            return patch?.PinChannel is int c && !ValidChannel(c) ? null : patch;
        }
        catch (JsonException) { return null; }
    }

    public readonly record struct Change(bool Restart, bool PinChanged, bool CancelQuickRelease);

    // The supervisor holds its state lock across applying, persisting, and queuing this change.
    public Change? Apply(ServiceConfig cfg, Action save)
    {
        var before = RadioLaunchSettings.Read(cfg);
        var after = before with
        {
            FastUnlock = FastUnlock ?? before.FastUnlock,
            CoexPlan = CoexPlan ?? before.CoexPlan,
            PinChannel = PinChannel ?? before.PinChannel,
            HighThroughput = HighThroughput ?? before.HighThroughput,
            DataPlaneAccel = DataPlaneAccel ?? before.DataPlaneAccel,
            StationWifi6 = StationWifi6 ?? before.StationWifi6,
            KeepWindowsMac = KeepWindowsMac ?? before.KeepWindowsMac
        };
        var oldQuick = cfg.QuickReleaseOnDemand;
        var oldIdle = cfg.IdleSeconds;
        var oldPeer = cfg.PeerChannel;
        var oldMode = cfg.Mode;
        var oldUnsupported = cfg.UnsupportedNetworks;
        var quick = QuickReleaseOnDemand ?? oldQuick;
        var idle = IdleSeconds is int seconds ? Math.Clamp(seconds, 15, 600) : oldIdle;
        var mode = Mode ?? oldMode;
        bool modeChanged = Mode.HasValue && (mode != oldMode || oldUnsupported.Count != 0);
        if (before == after && oldQuick == quick && oldIdle == idle && !modeChanged) return null;

        var pinChanged = before.PinChannel != after.PinChannel;
        after.Store(cfg);
        cfg.QuickReleaseOnDemand = quick;
        cfg.IdleSeconds = idle;
        if (pinChanged && after.PinChannel != 0) cfg.PeerChannel = 0;
        if (modeChanged)
        {
            cfg.Mode = mode;
            cfg.UnsupportedNetworks = new();
        }
        try { save(); }
        catch
        {
            before.Store(cfg);
            cfg.QuickReleaseOnDemand = oldQuick;
            cfg.IdleSeconds = oldIdle;
            cfg.PeerChannel = oldPeer;
            cfg.Mode = oldMode;
            cfg.UnsupportedNetworks = oldUnsupported;
            throw;
        }
        return new(before != after, pinChanged, oldQuick && !quick);
    }
}

internal readonly record struct RadioSettingsRestart(int Epoch, int Revision);

// The supervisor accesses the revisions under its state lock, including at the radio spawn.
internal sealed class RadioSettingsState
{
    int _launchedRevision, _pinRevision;

    public int Revision { get; private set; }
    public bool HasUnappliedChanges => Revision != _launchedRevision;
    public bool PinChanged => _pinRevision > _launchedRevision;

    public RadioSettingsPatch.Change? Apply(ServiceConfig cfg, RadioSettingsPatch patch, Action save,
        int epoch, bool canRestart, Action<RadioSettingsRestart> queueRestart)
    {
        var change = patch.Apply(cfg, save);
        if (change is { Restart: true } radioChange)
        {
            var request = new RadioSettingsRestart(epoch, ++Revision);
            if (radioChange.PinChanged) _pinRevision = Revision;
            if (canRestart) queueRestart(request);
        }
        return change;
    }

    public bool NeedsRestart(RadioSettingsRestart request, int epoch) =>
        request.Epoch == epoch && request.Revision == Revision && request.Revision != _launchedRevision;

    public void Launched(int revision) => _launchedRevision = revision;
}
