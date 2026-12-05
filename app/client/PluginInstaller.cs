// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoDrop;

/// <summary>
/// Installs and removes plugins and optional modules. The store (non-elevated)
/// starts nekodrop.exe --plugin-op ... elevated (UAC); that run writes under
/// {app} and the firewall, then exits. Every check that matters is made again in
/// the elevated run, on its own copy of the file: what the user saw (manifest,
/// SHA-256) is what gets installed.
///   --plugin-op install &lt;file.nekoplugin&gt; &lt;sha256&gt; --result &lt;file&gt;
///   --plugin-op remove &lt;id&gt; --result &lt;file&gt;
///   --plugin-op modules &lt;name,name,...&gt; [&lt;folder with module packages&gt;] --result &lt;file&gt;
/// </summary>
internal static class PluginInstaller
{
    public const long MaxPackageBytes = 512L * 1024 * 1024;
    const int MaxEntries = 20000;
    public const string FirewallGroup = "nekodrop plugins";

    /// <summary>
    /// Optional modules that bring files: module -> top-level names in {app} that
    /// only it has. Keep in step with $NekoModules in installer/install.ps1
    /// (--plugin-selftest compares them). pydeps is shared by the Python workers.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> ModuleFiles = new Dictionary<string, string[]>
    {
        [Modules.QuickShare] = ["quickshare"],
        [Modules.Huawei] = ["huaweishare"],
        [Modules.Clash] = ["nekodrop-flclash-link.*"],
    };
    public static readonly string[] SharedPythonFiles = ["pydeps"];

    /// <summary>A module that needs a downloaded package to be added.</summary>
    public static bool HasFiles(string module) => ModuleFiles.ContainsKey(module);

    static string App => AppContext.BaseDirectory.TrimEnd('\\');

    public static int Run(string[] args)
    {
        string? result = null;
        int r = Array.IndexOf(args, "--result");
        if (r >= 0 && r + 1 < args.Length) { result = args[r + 1]; args = args.Where((_, i) => i != r && i != r + 1).ToArray(); }
        int op = Array.IndexOf(args, "--plugin-op");
        var rest = op >= 0 ? args[(op + 1)..] : [];
        string message;
        int code;
        try
        {
            message = rest switch
            {
                ["install", var file, var sha] => Install(file, sha),
                ["remove", var id] => Remove(id),
                ["modules", var list] => SetModules(list, null),
                ["modules", var list, var folder] => SetModules(list, folder),
                _ => throw new InvalidOperationException("usage: --plugin-op install|remove|modules ..."),
            };
            code = 0;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            message = e.Message;
            code = 1;
        }
        if (result is not null)
            try { File.WriteAllText(result, message, new UTF8Encoding(false)); } catch (Exception) { }
        return code;
    }

    // ---- third-party plugins

    /// <summary>Reads the manifest of a package without unpacking it (the store shows it before asking).</summary>
    public static PluginManifest ReadManifest(string package)
    {
        using var zip = ZipFile.OpenRead(package);
        var entry = zip.GetEntry(PluginManifest.FileName) ?? throw new FormatException("the package has no plugin.json at its root");
        if (entry.Length > 64 * 1024) throw new FormatException("plugin.json is too large");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return PluginManifest.Parse(reader.ReadToEnd());
    }

    public static string Sha256(string file)
    {
        using var s = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    static string Install(string package, string sha)
    {
        var info = new FileInfo(package);
        if (!info.Exists) throw new IOException("the plugin file is gone");
        if (info.Length > MaxPackageBytes) throw new InvalidDataException("the plugin file is too large");
        var root = PluginHost.Root;
        Directory.CreateDirectory(root);
        var staging = Path.Combine(root, ".staging-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            // Our own copy first: the file the user picked may be changed after the check.
            var copy = Path.Combine(staging, "package.zip");
            File.Copy(package, copy);
            if (!string.Equals(Sha256(copy), sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("the plugin file changed after it was checked");
            var manifest = ReadManifest(copy);
            var running = typeof(PluginInstaller).Assembly.GetName().Version ?? new Version(0, 0);
            if (!manifest.FitsVersion(running)) throw new InvalidOperationException($"this plugin needs nekodrop {manifest.MinNekodrop} or later");
            var unpacked = Path.Combine(staging, "files");
            Extract(copy, unpacked, _ => true);
            if (!File.Exists(Path.Combine(unpacked, manifest.Entry))) throw new FormatException($"the package has no {manifest.Entry}");
            var target = Path.Combine(root, manifest.Id);
            RemovePluginFirewall(manifest.Id);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
            Directory.Move(unpacked, target);
            AddPluginFirewall(manifest, target);
            return $"installed {manifest.Id} {manifest.Version}";
        }
        finally { try { Directory.Delete(staging, recursive: true); } catch (Exception) { } }
    }

    static string Remove(string id)
    {
        var root = Path.GetFullPath(PluginHost.Root);
        var target = Path.GetFullPath(Path.Combine(root, id));
        if (id.Length == 0 || id.Contains("..") || id.IndexOfAny(['\\', '/', ':']) >= 0 ||
            !target.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("not a plugin id: " + id);
        RemovePluginFirewall(id);
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        return "removed " + id;
    }

    // ---- first-party modules

    /// <summary>The module packages of this build: module -> (file name, SHA-256), from {app}\module-hashes.json.</summary>
    public static Dictionary<string, (string File, string Sha256, long Size)> Packages(string? appDir = null)
    {
        var map = new Dictionary<string, (string, string, long)>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(appDir ?? App, "module-hashes.json");
        if (!File.Exists(path)) return map;
        if (JsonNode.Parse(File.ReadAllText(path))?["modules"] is not JsonObject modules) return map;
        foreach (var (name, v) in modules)
            if (v is JsonObject o && (string?)o["file"] is { Length: > 0 } file && (string?)o["sha256"] is { Length: 64 } sha)
                map[name] = (file, sha.ToLowerInvariant(), (long?)o["size"] ?? 0);
        return map;
    }

    static string SetModules(string list, string? folder)
    {
        var chosen = list.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(m => m.Trim().ToLowerInvariant()).Where(Modules.All.Contains).Distinct().ToList();
        if (!chosen.Any(Modules.Views.Contains)) chosen.Add(Modules.ViewRadar);
        var before = Modules.Managed ? Modules.All.Where(Modules.Has).ToHashSet() : Modules.All.ToHashSet();
        var packages = Packages();
        var log = new List<string>();

        foreach (var module in chosen.Where(m => HasFiles(m) && !before.Contains(m)).ToList())
        {
            if (folder is null || !packages.TryGetValue(module, out var pkg))
                throw new InvalidOperationException($"no package for {module}");
            var source = Path.Combine(folder, pkg.File);
            var staging = Path.Combine(App, ".staging-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                File.Copy(source, staging);
                if (!string.Equals(Sha256(staging), pkg.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"the {module} package does not match this version");
                var allowed = ModuleFiles[module].Concat(SharedPythonFiles).ToArray();
                Extract(staging, App, top => allowed.Any(a => Matches(top, a)));
                log.Add("added " + module);
            }
            finally { try { File.Delete(staging); } catch (Exception) { } }
        }

        foreach (var module in before.Where(m => HasFiles(m) && !chosen.Contains(m)))
        {
            foreach (var pattern in ModuleFiles[module]) DeleteTop(pattern);
            log.Add("removed " + module);
        }
        if (!chosen.Contains(Modules.QuickShare) && !chosen.Contains(Modules.Huawei))
            foreach (var pattern in SharedPythonFiles) DeleteTop(pattern);

        var ordered = Modules.All.Where(chosen.Contains).ToArray();
        File.WriteAllText(Path.Combine(App, "modules.json"),
            new JsonObject { ["modules"] = new JsonArray(ordered.Select(m => (JsonNode?)m).ToArray()) }.ToJsonString(),
            new UTF8Encoding(false));
        log.Add("modules: " + string.Join(",", ordered));
        return string.Join("\n", log);
    }

    static bool Matches(string name, string pattern) =>
        pattern.EndsWith(".*", StringComparison.Ordinal)
            ? name.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : string.Equals(name, pattern, StringComparison.OrdinalIgnoreCase);

    static void DeleteTop(string pattern)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(App).Where(p => Matches(Path.GetFileName(p), pattern)).ToList())
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                else File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use: the next setup takes it away */ }
        }
    }

    /// <summary>Unpacks a zip under <paramref name="target"/>; every entry must stay inside and its first folder pass <paramref name="allowTop"/>.</summary>
    public static void Extract(string zipFile, string target, Func<string, bool> allowTop)
    {
        var root = Path.GetFullPath(target).TrimEnd('\\') + "\\";
        using var zip = ZipFile.OpenRead(zipFile);
        if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("the package has too many files");
        long total = 0;
        foreach (var e in zip.Entries)
        {
            total += e.Length;
            if (total > MaxPackageBytes * 4) throw new InvalidDataException("the package unpacks too large");
            var name = e.FullName.Replace('/', '\\');
            if (name.Length == 0 || name.StartsWith('\\') || name.Contains(':') || name.Split('\\').Any(p => p == ".."))
                throw new InvalidDataException("the package has a path outside its folder: " + e.FullName);
            var full = Path.GetFullPath(Path.Combine(root, name));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("the package has a path outside its folder: " + e.FullName);
            if (!allowTop(name.Split('\\')[0])) throw new InvalidDataException("the package has a file it may not have: " + e.FullName);
        }
        foreach (var e in zip.Entries)
        {
            var full = Path.GetFullPath(Path.Combine(root, e.FullName.Replace('/', '\\')));
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(full); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            e.ExtractToFile(full, overwrite: true);
        }
    }

    // ---- firewall (local subnet only, for a plugin's own program)

    static string RuleName(string id, string protocol, string ports) => $"nekodrop plugin {id} {protocol} {ports}";

    static void AddPluginFirewall(PluginManifest m, string folder)
    {
        if (m.Firewall.Count == 0) return;
        // A Python plugin runs in nekodrop's Python, which may already take the local subnet;
        // an .exe plugin gets rules for its own program only.
        string program = m.EntryType == "exe" ? Path.Combine(folder, m.Entry) : Path.Combine(App, "python", "python.exe");
        foreach (var (protocol, ports) in m.Firewall)
            Netsh("advfirewall", "firewall", "add", "rule", $"name={RuleName(m.Id, protocol, ports)}", "dir=in", "action=allow",
                  $"program={program}", $"protocol={protocol}", $"localport={ports}", "remoteip=localsubnet", "profile=any",
                  $"description={FirewallGroup}");
    }

    static void RemovePluginFirewall(string id)
    {
        // Rule names carry the id; netsh deletes by name, so list ours first.
        var names = RuleNames().Where(n => n.StartsWith($"nekodrop plugin {id} ", StringComparison.Ordinal)).Distinct();
        foreach (var name in names) Netsh("advfirewall", "firewall", "delete", "rule", $"name={name}");
    }

    static IEnumerable<string> RuleNames()
    {
        var output = Netsh("advfirewall", "firewall", "show", "rule", "name=all", "dir=in");
        foreach (var line in output.Split('\n'))
        {
            int i = line.IndexOf("nekodrop plugin ", StringComparison.Ordinal);
            if (i >= 0) yield return line[i..].Trim();
        }
    }

    static string Netsh(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start);
        if (p is null) return "";
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(15000);
        return output;
    }
}
