// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoDrop;

/// <summary>
/// plugin.json, the manifest at the root of a .nekoplugin package (docs/PLUGINS.md).
/// Third-party plugins are share protocols that run out of process and speak the
/// bridge protocol (JSON lines on stdin/stdout), like Quick Share and Huawei Share.
/// </summary>
public sealed record PluginManifest(
    string Id,
    IReadOnlyDictionary<string, string> Name,
    IReadOnlyDictionary<string, string> Description,
    string Version,
    string Kind,
    string Category,
    string MinNekodrop,
    string EntryType,
    string Entry,
    IReadOnlyList<string> Args,
    IReadOnlyList<string> Permissions,
    IReadOnlyList<string> Requires,
    IReadOnlyList<(string Protocol, string Ports)> Firewall,
    string Publisher,
    string Homepage)
{
    public const string FileName = "plugin.json";
    public static readonly string[] Categories = ["ui", "protocol", "account", "integration", "tool"];
    static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9.-]{2,63}$", RegexOptions.CultureInvariant);
    static readonly Regex VersionPattern = new(@"^\d{1,4}(\.\d{1,4}){1,3}$", RegexOptions.CultureInvariant);
    static readonly Regex PortsPattern = new(@"^\d{1,5}(-\d{1,5})?$", RegexOptions.CultureInvariant);
    static readonly Regex EntryPattern = new(@"^[A-Za-z0-9_.\-/\\]{1,120}$", RegexOptions.CultureInvariant);

    /// <summary>The name in the UI language (zh, zh-Hant, en, ...), falling back to English, then the id.</summary>
    public string DisplayName => Pick(Name) ?? Id;
    public string DisplayDescription => Pick(Description) ?? "";

    static string? Pick(IReadOnlyDictionary<string, string> texts)
    {
        foreach (var key in new[] { L.Code, L.Code.Split('-')[0], "en" })
            if (texts.TryGetValue(key, out var t) && t.Length > 0) return t;
        return texts.Values.FirstOrDefault(t => t.Length > 0);
    }

    /// <summary>Reads and checks a manifest. Throws <see cref="FormatException"/> with the reason.</summary>
    public static PluginManifest Parse(string json)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException e) { throw new FormatException("plugin.json is not valid JSON: " + e.Message); }
        if (node is not JsonObject o) throw new FormatException("plugin.json must be an object");

        string Str(string key, bool required = true)
        {
            var v = o[key] is JsonValue jv && jv.TryGetValue<string>(out var s) ? s.Trim() : "";
            if (required && v.Length == 0) throw new FormatException($"plugin.json: \"{key}\" is missing");
            return v;
        }
        IReadOnlyDictionary<string, string> Texts(string key, bool required)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (o[key] is JsonValue jv && jv.TryGetValue<string>(out var one)) d["en"] = one.Trim();
            else if (o[key] is JsonObject map)
                foreach (var (lang, v) in map)
                    if (v is JsonValue t && t.TryGetValue<string>(out var s) && s.Trim().Length > 0)
                        d[lang] = s.Trim().Length > 400 ? s.Trim()[..400] : s.Trim();
            if (required && d.Count == 0) throw new FormatException($"plugin.json: \"{key}\" is missing");
            return d;
        }
        List<string> List(JsonNode? n) => n is JsonArray a
            ? a.OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s.Trim() : "").Where(s => s.Length > 0).ToList()
            : [];

        var id = Str("id");
        if (!IdPattern.IsMatch(id)) throw new FormatException($"plugin.json: id \"{id}\" must be 3-64 of a-z 0-9 . -");
        var version = Str("version");
        if (!VersionPattern.IsMatch(version)) throw new FormatException($"plugin.json: version \"{version}\" must look like 1.2.3");
        var kind = Str("kind");
        if (kind != "transport") throw new FormatException($"plugin.json: kind \"{kind}\" is not supported (only \"transport\")");
        var category = Str("category", required: false);
        if (category.Length == 0) category = "protocol";
        if (!Categories.Contains(category)) throw new FormatException($"plugin.json: category \"{category}\" is unknown");
        var min = Str("minNekodrop", required: false);
        if (min.Length > 0 && !VersionPattern.IsMatch(min)) throw new FormatException("plugin.json: minNekodrop must look like 3.0.0");

        if (o["entry"] is not JsonObject entry) throw new FormatException("plugin.json: \"entry\" is missing");
        var type = entry["type"] is JsonValue tv && tv.TryGetValue<string>(out var ts) ? ts : "";
        var file = entry[type == "python" ? "script" : "program"] is JsonValue fv && fv.TryGetValue<string>(out var fs) ? fs.Trim() : "";
        if (type is not ("python" or "exe")) throw new FormatException("plugin.json: entry.type must be \"python\" or \"exe\"");
        if (!EntryPattern.IsMatch(file) || file.Contains("..") || Path.IsPathRooted(file))
            throw new FormatException("plugin.json: the entry must be a file inside the plugin folder");
        if (type == "python" && !file.EndsWith(".py", StringComparison.OrdinalIgnoreCase)) throw new FormatException("plugin.json: entry.script must be a .py file");
        if (type == "exe" && !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) throw new FormatException("plugin.json: entry.program must be an .exe file");
        var args = List(entry["args"]);
        if (args.Count > 16 || args.Any(a => a.Length > 200)) throw new FormatException("plugin.json: entry.args is too long");

        var firewall = new List<(string, string)>();
        foreach (var rule in List(o["firewall"]))
        {
            var parts = rule.Split(':');
            if (parts.Length != 2 || parts[0] is not ("tcp" or "udp") || !PortsPattern.IsMatch(parts[1]))
                throw new FormatException($"plugin.json: firewall rule \"{rule}\" must look like tcp:49152-49160");
            var ports = parts[1].Split('-').Select(int.Parse).ToArray();
            if (ports.Any(p => p < 1024 || p > 65535) || ports.Length == 2 && ports[1] < ports[0])
                throw new FormatException($"plugin.json: firewall ports \"{parts[1]}\" must be 1024-65535");
            firewall.Add((parts[0], parts[1]));
        }
        if (firewall.Count > 8) throw new FormatException("plugin.json: at most 8 firewall rules");

        var requires = List(o["requires"]);
        if (requires.Any(r => !IdPattern.IsMatch(r))) throw new FormatException("plugin.json: requires lists plugin ids");

        return new PluginManifest(id, Texts("name", true), Texts("description", false), version, kind, category, min,
            type, file.Replace('/', '\\'), args, List(o["permissions"]), requires, firewall,
            Str("publisher", required: false), Str("homepage", required: false));
    }

    /// <summary>True when this nekodrop is at least <see cref="MinNekodrop"/>.</summary>
    public bool FitsVersion(Version running) =>
        MinNekodrop.Length == 0 || !System.Version.TryParse(MinNekodrop, out var need) || running >= need;
}

/// <summary>A third-party share protocol: the plugin's worker on the bridge protocol.</summary>
public sealed class PluginBridgeEngine : BridgeEngine
{
    /// <summary>Ids from plugin workers get these prefixes in nekodrop, so they never pass for AirDrop's (or each other's).</summary>
    public const string PeerPrefix = "plugin:";
    public const string RequestPrefix = "pluginreq:";
    static readonly HashSet<string> Events = ["peer", "peer_gone", "asked", "incoming", "stored", "lost", "send"];
    static readonly HashSet<string> PeerEvents = ["peer", "peer_gone"];
    static readonly HashSet<string> RequestEvents = ["asked", "incoming", "stored", "lost"];

    readonly string _peer, _request;
    public PluginManifest Manifest { get; }
    public string Directory { get; }
    public string Protocol => "plugin:" + Manifest.Id;

    public PluginBridgeEngine(PluginManifest manifest, string directory)
    {
        Manifest = manifest;
        Directory = directory;
        _peer = $"{PeerPrefix}{manifest.Id}:";
        _request = $"{RequestPrefix}{manifest.Id}:";
    }

    protected override string Label => Manifest.DisplayName;
    protected override string Folder => "";
    protected override string Script => Manifest.Entry;
    protected override string Root => Directory;
    public override string StoppedEvent => "plugin-stopped:" + Manifest.Id;
    protected override bool Enabled(Settings settings) => !settings.PluginsOff.Contains(Manifest.Id);
    protected override IEnumerable<string> ExtraArgs(int prefix) => ["--prefix", prefix.ToString()];
    protected override void Configure(ProcessStartInfo start) => start.WorkingDirectory = Directory;

    protected override (string Program, string[] Args)? Launcher()
    {
        var file = Path.GetFullPath(Path.Combine(Directory, Manifest.Entry));
        if (!file.StartsWith(Path.GetFullPath(Directory).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
            return null;
        if (Manifest.EntryType == "exe") return (file, [.. Manifest.Args]);
        string python = Path.Combine(AppContext.BaseDirectory, "python", "python.exe");
        return File.Exists(python) ? (python, ["-I", "-X", "utf8", "-u", file, .. Manifest.Args]) : null;
    }

    internal JsonObject? TestIncoming(JsonObject o) => Incoming(o);
    internal JsonObject TestOutgoing(JsonObject o) => Outgoing(o);
    internal (string Program, string[] Args)? TestLauncher() => Launcher();

    public bool IsPeer(string id) => id.StartsWith(_peer, StringComparison.Ordinal);
    public bool IsRequest(string id) => id.StartsWith(_request, StringComparison.Ordinal);

    /// <summary>
    /// Only the bridge events a share protocol has pass, its ids prefixed and its
    /// protocol stamped: a plugin cannot speak for AirDrop or another protocol.
    /// </summary>
    protected override JsonObject? Incoming(JsonObject o)
    {
        var ev = (string?)o["event"];
        if (ev is null || !Events.Contains(ev)) return null;
        var copy = (JsonObject)o.DeepClone();
        var id = copy["id"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        if (id.Length == 0 || id.Length > 200) return null;
        if (PeerEvents.Contains(ev)) copy["id"] = _peer + id;
        else if (RequestEvents.Contains(ev)) copy["id"] = _request + id;
        copy["protocol"] = Protocol;
        copy.Remove("address"); // AirDrop's link-local addresses only
        copy.Remove("folder");  // received files are in the save folder nekodrop passed with --folder
        return copy;
    }

    protected override JsonObject Outgoing(JsonObject command)
    {
        var copy = (JsonObject)command.DeepClone();
        foreach (var key in new[] { "id", "peer" })
            if (copy[key] is JsonValue v && v.TryGetValue<string>(out var s))
                copy[key] = s.StartsWith(_peer, StringComparison.Ordinal) ? s[_peer.Length..]
                          : s.StartsWith(_request, StringComparison.Ordinal) ? s[_request.Length..] : s;
        return copy;
    }
}

/// <summary>
/// The third-party plugins installed in {app}\plugins\&lt;id&gt;\ (by the store, elevated),
/// wired in beside the built-in protocols.
/// </summary>
public sealed class PluginHost : IDisposable
{
    public static string Root => Path.Combine(AppContext.BaseDirectory, "plugins");
    readonly List<PluginBridgeEngine> _engines = [];
    public IReadOnlyList<PluginBridgeEngine> Engines => _engines;
    /// <summary>Plugin folders that could not be loaded, and why (shown in the store).</summary>
    public List<(string Folder, string Error)> Broken { get; } = [];
    public event Action<JsonObject>? Event;
    public event Action<string>? Log;

    public static bool IsPluginPeer(string id) => id.StartsWith(PluginBridgeEngine.PeerPrefix, StringComparison.Ordinal);
    public static bool IsPluginRequest(string id) => id.StartsWith(PluginBridgeEngine.RequestPrefix, StringComparison.Ordinal);
    public static bool IsPluginProtocol(string protocol) => protocol.StartsWith("plugin:", StringComparison.Ordinal);

    /// <summary>"plugin:&lt;id&gt;" for a plugin's request id (ids carry the plugin id), else null.</summary>
    public static string? ProtocolOfRequest(string id)
    {
        if (!IsPluginRequest(id)) return null;
        var rest = id[PluginBridgeEngine.RequestPrefix.Length..];
        int colon = rest.IndexOf(':');
        return colon > 0 ? "plugin:" + rest[..colon] : null;
    }

    /// <summary>Reads every plugin folder. Called once at start; the store restarts nekodrop after a change.</summary>
    public void Load(string? root = null)
    {
        root ??= Root;
        if (!System.IO.Directory.Exists(root)) return;
        var running = typeof(PluginHost).Assembly.GetName().Version ?? new Version(0, 0);
        foreach (var dir in System.IO.Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(dir, PluginManifest.FileName)));
                if (!string.Equals(Path.GetFileName(dir), manifest.Id, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("the folder name is not the plugin id");
                if (!manifest.FitsVersion(running)) throw new FormatException($"needs nekodrop {manifest.MinNekodrop} or later");
                if (_engines.Any(e => e.Manifest.Id == manifest.Id)) continue;
                var engine = new PluginBridgeEngine(manifest, dir);
                engine.Event += o => Event?.Invoke(o);
                engine.Log += line => Log?.Invoke($"plugin {manifest.Id}: {line}");
                _engines.Add(engine);
            }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
            {
                Broken.Add((Path.GetFileName(dir), e.Message));
                Log?.Invoke($"plugin {Path.GetFileName(dir)} not loaded: {e.Message}");
            }
        }
    }

    public void Apply(Settings settings) { foreach (var e in _engines) e.Apply(settings); }
    public void Look(bool on) { foreach (var e in _engines) e.Look(on); }
    public PluginBridgeEngine? ForPeer(string id) => IsPluginPeer(id) ? _engines.FirstOrDefault(e => e.IsPeer(id)) : null;
    public PluginBridgeEngine? ForRequest(string id) => IsPluginRequest(id) ? _engines.FirstOrDefault(e => e.IsRequest(id)) : null;
    public PluginBridgeEngine? ForStopped(string ev) => _engines.FirstOrDefault(e => e.StoppedEvent == ev);
    public PluginBridgeEngine? ForProtocol(string protocol) => _engines.FirstOrDefault(e => e.Protocol == protocol);
    public void Dispose() { foreach (var e in _engines) e.Dispose(); }
}
