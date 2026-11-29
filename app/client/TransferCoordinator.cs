// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json.Nodes;

namespace NekoDrop;

internal sealed class TransferCoordinator(App app, EngineSupervisor supervisor)
{
    readonly Dictionary<string, Request> _requests = [];
    readonly Dictionary<string, string> _askSender = [];
    readonly Dictionary<string, string> _askIcon = [];
    readonly Dictionary<string, List<string>> _recentBatches = [];
    readonly Dictionary<string, (string DeviceId, string DeviceName, List<string> Files)> _sendInfo = [];
    readonly Dictionary<string, SpeedMeter> _rxSpeed = [];
    readonly Dictionary<string, SpeedMeter> _txSpeed = [];

    sealed class SpeedMeter
    {
        readonly long _startMs;
        long _lastMs;
        double _lastBytes;
        double _smoothedBps;
        bool _hasRate;

        public SpeedMeter(double initialBytes, long nowMs)
        {
            _startMs = nowMs;
            _lastMs = nowMs;
            _lastBytes = initialBytes;
        }

        public double? Sample(double doneBytes, long nowMs)
        {
            var dt = nowMs - _lastMs;
            if (doneBytes > _lastBytes && dt >= 250)
            {
                var inst = (doneBytes - _lastBytes) * 1000.0 / dt;
                _smoothedBps = _hasRate ? _smoothedBps * 0.65 + inst * 0.35 : inst;
                _hasRate = true;
                _lastBytes = doneBytes;
                _lastMs = nowMs;
            }
            if (_hasRate) return _smoothedBps;
            var totalDt = nowMs - _startMs;
            return doneBytes > 0 && totalDt >= 250 ? doneBytes * 1000.0 / totalDt : null;
        }
    }

    static string? UpdateSpeed(Dictionary<string, SpeedMeter> map, string id, double doneBytes)
    {
        var now = Environment.TickCount64;
        if (!map.TryGetValue(id, out var meter))
        {
            meter = new SpeedMeter(doneBytes, now);
            map[id] = meter;
        }
        var bps = meter.Sample(doneBytes, now);
        if (bps is null || bps.Value < 1024) return null;
        return bps.Value >= 1024 * 1024
            ? $"{bps.Value / (1024.0 * 1024.0):0.0} MB/s"
            : $"{bps.Value / 1024.0:0.0} KB/s";
    }

    internal void Answer(string id, bool accept, bool remember = false)
    {
        if (remember && accept && _requests.TryGetValue(id, out var sender))
        {
            var key = $"{sender.Sender}|{sender.Model}";
            if (!app.Settings.AlwaysAccept.Contains(key))
            {
                app.Settings.AlwaysAccept.Add(key);
                app.Settings.Save();
            }
        }
        app.Engine.Answer(id, accept);
        if (_requests.TryGetValue(id, out var r))
        {
            r.Status = accept ? L.T("req.receiving") : L.T("req.declined");
            r.Receiving = accept;
        }
        if (!accept && _requests.Remove(id, out var gone)) { app.Model.Requests.Remove(gone); DetachAsk(gone); }
    }

    /// <summary>
    /// A request goes under its sender's icon on the radar: the device of the
    /// same name, or one put there for it (the sender was not among the devices found).
    /// </summary>
    void AttachAsk(Request r)
    {
        var d = app.Model.Devices.FirstOrDefault(x => string.Equals(x.Name, r.Sender, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Model, r.Model, StringComparison.OrdinalIgnoreCase) && x.Ask is null);
        if (d is null) app.Model.Devices.Add(d = new Device { Id = "ask:" + r.Id, Name = r.Sender, Model = r.Model, ForAsk = true });
        d.Ask = r;
    }

    void DetachAsk(Request r)
    {
        var d = app.Model.Devices.FirstOrDefault(x => x.Ask == r);
        if (d is null) return;
        d.Ask = null;
        if (d.ForAsk) app.Model.Devices.Remove(d);
    }

    internal void SendTo(Device d)
    {
        if (app.Model.Files.Count == 0) return;
        var id = Guid.NewGuid().ToString("N")[..12];
        var files = app.Model.Files.ToList();
        _sendInfo[id] = (d.Id, d.Name, files);
        d.Busy = true;
        d.State = "asking";
        d.Status = L.T("send.asking");
        d.Progress = 0;
        app.Service.Touch();
        app.Engine.SendFiles(id, d.Id, files);
    }

    internal void OnEngine(JsonObject o)
    {
        var ev = (string?)o["event"];
        var id = (string?)o["id"] ?? "";
        switch (ev)
        {
            case "ready":
                /* A new engine (the watchdog starts one over when the radio
                 * moves channel and re-creates awdl0) knows no peers and is not
                 * looking: the old one's devices go, and an open window looks
                 * again (#9: the send window stayed empty after a move to 149). */
                foreach (var stale in app.Model.Devices.Where(x => !x.Busy).ToList()) app.Model.Devices.Remove(stale);
                app.Model.DiscoveryBeaconUnavailable = false;
                if (app.DiscoveryWindowOpen) app.Engine.Look(true);
                break;
            case "receiving":
                /* Not receiving (ports or mDNS held, a socket error): the watchdog starts over after a while. */
                supervisor.ObserveReceiving((bool?)o["on"] == true);
                break;
            case "peer":
            {
                var d = app.Model.Devices.FirstOrDefault(x => x.Id == id);
                if (d is null) app.Model.Devices.Add(d = new Device { Id = id });
                d.Name = (string?)o["name"] ?? L.T("dev.apple");
                d.Model = (string?)o["model"] ?? "";
                break;
            }
            case "peer_gone":
                var gone = app.Model.Devices.FirstOrDefault(x => x.Id == id);
                if (gone is not null && !gone.Busy && gone.Ask is null) app.Model.Devices.Remove(gone);
                break;
            case "asked":
            {
                app.Service.Touch();
                var sender = (string?)o["sender"] ?? L.T("dev.someone");
                var model = (string?)o["model"] ?? "";
                var files = o["files"] as JsonArray;
                var linkCount = (int?)o["links"] ?? 0;
                var urls = o["urls"] as JsonArray;
                var waits = (bool?)o["waits"] ?? true;
                var isContact = (bool?)o["contact"] == true;
                var preview = MediaHelper.PrepareToastPreview((string?)o["icon"]);
                var what = Describe(files, linkCount, urls);
                _askSender[id] = sender;
                if (!string.IsNullOrEmpty(preview)) _askIcon[id] = preview;
                var key = $"{sender}|{model}";
                // Remembered for Settings > Always accept from > Add (#45).
                if (app.Settings.RecentSenders.FirstOrDefault() != key)
                {
                    app.Settings.RecentSenders.Remove(key);
                    app.Settings.RecentSenders.Insert(0, key);
                    if (app.Settings.RecentSenders.Count > 8) app.Settings.RecentSenders.RemoveRange(8, app.Settings.RecentSenders.Count - 8);
                    app.Settings.Save();
                }
                var autoAccept = !waits ||
                                 app.Settings.AutoAcceptMode == "everyone" ||
                                 (app.Settings.AutoAcceptMode == "contacts" && isContact) ||
                                 app.Settings.AlwaysAccept.Contains(key);
                var r = new Request
                {
                    Id = id,
                    Sender = sender,
                    Model = model,
                    What = what,
                    Receiving = autoAccept,
                    Status = autoAccept ? L.T("req.receiving") : L.T("req.waiting"),
                };
                _requests[id] = r;
                app.Model.Requests.Insert(0, r);
                AttachAsk(r);
                if (autoAccept)
                {
                    if (waits) app.Engine.Answer(id, true);
                }
                else
                {
                    Shell.AskToast(id, sender, what, preview);
                }
                break;
            }
            case "incoming":
                if (!_requests.TryGetValue(id, out var inc))
                {
                    inc = new Request
                    {
                        Id = id,
                        Sender = _askSender.GetValueOrDefault(id, L.T("dev.someone")),
                        Model = "",
                        What = L.T("what.some"),
                        Receiving = true,
                        Status = L.T("req.receiving"),
                    };
                    _requests[id] = inc;
                    app.Model.Requests.Insert(0, inc);
                    AttachAsk(inc);
                }
                var incDone = (double?)o["done"] ?? 0;
                var incTotal = (double?)o["total"] ?? 0;
                inc.Progress = incTotal > 0 ? Math.Clamp(incDone / incTotal, 0, 1) : 0;
                var rxBase = incTotal > 0 ? L.F("req.receivingPct", inc.Progress) : L.T("req.receiving");
                var rxRate = app.Settings.ShowTransferSpeed ? UpdateSpeed(_rxSpeed, id, incDone) : null;
                inc.Status = rxRate is not null ? $"{rxBase} · {rxRate}" : rxBase;
                inc.Receiving = true;
                app.Service.Touch();
                break;
            case "stored":
            {
                _rxSpeed.Remove(id);
                var folder = (string?)o["folder"] ?? app.Settings.SaveFolder;
                var from = _requests.TryGetValue(id, out var st) ? st.Sender : _askSender.GetValueOrDefault(id, "AirDrop");
                var askIcon = _askIcon.GetValueOrDefault(id);
                _askSender.Remove(id);
                _askIcon.Remove(id);
                if (st is not null) { _requests.Remove(id); app.Model.Requests.Remove(st); DetachAsk(st); }
                var names = new List<string>();
                if ((o["names"] as JsonArray ?? o["files"] as JsonArray) is { } stored)
                    foreach (var f in stored)
                    {
                        var name = f is JsonObject fo ? (string?)fo["name"] ?? "" : (string?)f ?? "";
                        if (MediaHelper.ReceivedName(name) is { } leaf) names.Add(leaf);
                    }
                var livePairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var pairedMovies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (o["live"] is JsonArray liveArr)
                    foreach (var entry in liveArr)
                        if (entry is JsonArray pair && pair.Count >= 2 &&
                            pair[0] is JsonValue pairStill && pairStill.TryGetValue<string>(out var rawStill) &&
                            pair[1] is JsonValue pairMov && pairMov.TryGetValue<string>(out var rawMov) &&
                            MediaHelper.ReceivedName(rawStill) is { } still && MediaHelper.ReceivedName(rawMov) is { } mov)
                        {
                            livePairs[still] = mov;
                            pairedMovies.Add(mov);
                        }
                // Also pair same-stem still + .mov/.mp4 within the same transfer if engine didn't tag .pvt.
                foreach (var n in names)
                {
                    if (!MediaHelper.IsImage(n) || livePairs.ContainsKey(n)) continue;
                    var stem = Path.GetFileNameWithoutExtension(n);
                    var mov = names.FirstOrDefault(m => MediaHelper.IsMotion(m) &&
                                                        string.Equals(Path.GetFileNameWithoutExtension(m), stem, StringComparison.OrdinalIgnoreCase));
                    if (mov is not null && pairedMovies.Add(mov)) livePairs[n] = mov;
                }
                _ = HandleStoredAsync(id, from, folder, names, livePairs, pairedMovies, askIcon);
                break;
            }
            case "lost":
                _rxSpeed.Remove(id);
                _askSender.Remove(id);
                _askIcon.Remove(id);
                if (_requests.Remove(id, out var lost))
                {
                    app.Model.Requests.Remove(lost);
                    DetachAsk(lost);
                    var reason = (string?)o["reason"] ?? "";
                    app.AddHistory(new TransferRecord
                    {
                        Direction = "received",
                        Peer = lost.Sender,
                        Name = lost.What,
                        Status = "failed",
                        Error = reason,
                    });
                    Shell.DoneToast(id, L.F("done.lost", lost.Sender), reason, null);
                }
                break;
            case "send":
            {
                if (!_sendInfo.TryGetValue(id, out var info)) break;
                var d = app.Model.Devices.FirstOrDefault(x => x.Id == info.DeviceId);
                var state = (string?)o["state"];
                if (d is not null)
                {
                    d.State = state is "done" ? "sent" : state ?? "";
                    var total = (double?)o["total"] ?? 0;
                    var done = (double?)o["done"] ?? (double?)o["sent"] ?? 0;
                    d.Progress = total > 0 ? done / total : d.Progress;
                    var txRate = state == "sending" && app.Settings.ShowTransferSpeed ? UpdateSpeed(_txSpeed, id, done) : null;
                    d.Status = state switch
                    {
                        "asking" => L.T("send.asking"),
                        "sending" => txRate is not null ? $"{L.F("send.sending", d.Progress)} · {txRate}" : L.F("send.sending", d.Progress),
                        "sent" or "done" => L.T("send.sent"),
                        "declined" => L.T("send.declined"),
                        "failed" => L.T("send.failed") + ((string?)o["reason"] ?? ""),
                        _ => state ?? "",
                    };
                }
                if (state is "sent" or "done" or "declined" or "failed")
                {
                    _txSpeed.Remove(id);
                    _sendInfo.Remove(id);
                    if (d is not null)
                    {
                        d.Busy = false;
                        // A device that took the files is ready for more a moment later.
                        if (state is "sent" or "done")
                            _ = Task.Delay(TimeSpan.FromSeconds(3.5)).ContinueWith(_ => app.Dispatcher.BeginInvoke(() =>
                            {
                                if (d.State != "sent") return;
                                d.State = "";
                                d.Progress = 0;
                                d.Status = L.T("dev.ready");
                            }));
                    }
                    var firstName = info.Files.Count > 0 ? Path.GetFileName(info.Files[0].TrimEnd('\\')) : L.T("what.some");
                    var summary = info.Files.Count <= 1 ? firstName : L.F("send.summary", firstName, info.Files.Count, info.Files.Count - 1);
                    app.AddHistory(new TransferRecord
                    {
                        Direction = "sent",
                        Peer = d?.Name ?? info.DeviceName,
                        Name = summary,
                        Paths = [.. info.Files],
                        Bytes = MediaHelper.SumBytes(info.Files),
                        Status = state is "sent" or "done" ? "done" : state,
                        Error = state == "failed" ? (string?)o["reason"] ?? "" : "",
                    });
                    if (state is "sent" or "done") Shell.DoneToast(id, L.F("done.sent", d?.Name ?? info.DeviceName), summary, null);
                }
                app.Service.Touch();
                break;
            }
            case "looking":
                app.Model.Looking = (bool?)o["on"] ?? false;
                app.Model.DiscoveryBeaconUnavailable = app.Model.Looking && (bool?)o["beacon"] == false;
                break;
            case "link":
                if ((bool?)o["up"] == true) app.Model.Detail = app.Model.Detail.Replace(L.T("err.engine"), "");
                break;
            case "fatal":
                app.Model.Detail = L.T("err.engineStopped") + ((string?)o["detail"] ?? (string?)o["reason"] ?? "");
                break;
        }
    }

    async Task HandleStoredAsync(string id, string from, string folder, List<string> names,
                                 Dictionary<string, string> livePairs, HashSet<string> pairedMovies, string? askIcon)
    {
        var convertHeic = app.Settings.AutoConvertHeic;
        var saveRoot = app.Settings.SaveFolder;
        if (!MediaHelper.IsInsideFolder(folder, saveRoot, includeRoot: true)) return;
        var built = await Task.Run(() =>
        {
            var records = new List<TransferRecord>();
            string? hero = null;
            foreach (var name in names)
            {
                if (pairedMovies.Contains(name)) continue;
                var full = Path.Combine(folder, name);
                if (!MediaHelper.IsInsideFolder(full, saveRoot)) continue;
                var url = TransferHistory.TryReadUrlFile(full);
                var paths = new List<string>();
                var displayName = name;
                var motion = livePairs.TryGetValue(name, out var movName) ? Path.Combine(folder, movName) : null;
                var isLive = motion is not null && MediaHelper.IsInsideFolder(motion, saveRoot);

                if (string.IsNullOrEmpty(url) && convertHeic && MediaHelper.IsHeic(full))
                {
                    if (MediaHelper.TryConvertHeicToJpg(full, out var jpgPath, out var convErr))
                    {
                        App.EngineLog($"heic: converted {name} -> {Path.GetFileName(jpgPath)}");
                        paths.Add(jpgPath);
                        displayName = Path.GetFileName(jpgPath);
                        hero ??= jpgPath;
                    }
                    else if (!string.IsNullOrEmpty(convErr))
                    {
                        App.EngineLog($"heic: skipped {name}: {convErr}");
                    }
                }

                paths.Add(full);
                if (isLive) paths.Add(motion!);
                if (hero is null && string.IsNullOrEmpty(url) && MediaHelper.IsToastPreviewable(full)) hero = full;

                records.Add(new TransferRecord
                {
                    Direction = "received",
                    Peer = from,
                    Name = string.IsNullOrEmpty(url) ? displayName : TransferHistory.ShortUrlLabel(url),
                    Paths = paths,
                    Url = url,
                    Bytes = string.IsNullOrEmpty(url) ? MediaHelper.SumBytes(paths) : 0,
                    LivePhoto = isLive,
                });
            }
            return (records, hero);
        });

        var hero = built.hero ?? askIcon;
        string? linkTitle = null;
        if (built.records.FirstOrDefault(r => r.IsLink) is { } linkRec)
        {
            var (fetchedTitle, fetchedThumb) = await MediaHelper.TryFetchLinkPreviewAsync(linkRec.Url, hero);
            if (!string.IsNullOrEmpty(fetchedTitle))
            {
                linkTitle = fetchedTitle;
                linkRec.Name = fetchedTitle;
            }
            if (!string.IsNullOrEmpty(fetchedThumb)) hero = fetchedThumb;
        }

        await app.Dispatcher.InvokeAsync(() =>
        {
            foreach (var rec in built.records) app.AddHistory(rec);
            app.Model.RaiseStored();
            if (built.records.Count == 0)
            {
                Shell.DoneToast(id, L.F("done.received", from), L.F("done.savedTo", folder), folder);
                return;
            }
            var first = built.records[0];
            if (built.records.Count == 1 && first.IsLink)
            {
                var linkBody = linkTitle ?? first.Url;
                var sub = linkTitle is not null ? TransferHistory.ShortUrlLabel(first.Url) : null;
                Shell.ReceivedToast(id, L.F("done.receivedLink", from), linkBody, folder, first.Id, hero, isLink: true, subtitle: sub);
                return;
            }
            var body = built.records.Count == 1
                ? (first.SizeText.Length > 0 ? $"{first.Name} · {first.SizeText}" : first.Name)
                : L.F("send.summary", first.Name, built.records.Count, built.records.Count - 1);
            if (built.records.Count > 1)
            {
                _recentBatches[id] = built.records.SelectMany(r => r.Paths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (_recentBatches.Count > 24) _recentBatches.Remove(_recentBatches.Keys.First());
                Shell.ReceivedToast(id, L.F("done.received", from), body, folder, first.Id, hero, batchId: id);
            }
            else
            {
                Shell.ReceivedToast(id, L.F("done.received", from), body, folder, first.Id, hero);
            }
        });
    }

    static string Describe(JsonArray? files, int linkCount = 0, JsonArray? urls = null)
    {
        int photos = 0, videos = 0, other = 0;
        if (files is not null)
        {
            foreach (var f in files)
            {
                var type = (f as JsonObject)?["type"]?.ToString() ?? "";
                if (type.Contains("image") || type.Contains("jpeg") || type.Contains("png") || type.Contains("heic")) photos++;
                else if (type.Contains("movie") || type.Contains("video") || type.Contains("mpeg")) videos++;
                else other++;
            }
        }
        var parts = new List<string>();
        if (photos > 0) parts.Add(L.F("what.photos", photos));
        if (videos > 0) parts.Add(L.F("what.videos", videos));
        if (linkCount > 0)
        {
            var host = urls is { Count: 1 } && (string?)urls[0] is { } u && Uri.TryCreate(u, UriKind.Absolute, out var uri)
                ? $" ({uri.Host})" : "";
            parts.Add(L.F("what.links", linkCount) + host);
        }
        if (other > 0) parts.Add(L.F("what.files", other));
        return parts.Count == 0 ? L.T("what.some") : string.Join(L.T("what.join"), parts);
    }

    internal List<string>? FindBatch(string id) => _recentBatches.GetValueOrDefault(id);
}
