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
    /// <summary>In a plugin's folder: where the store got it ({"source": "official" | "owner/repo", "reviewed": bool}).</summary>
    public const string SourceFile = ".nekodrop-source.json";

    /// <summary>
    /// Optional modules that bring files: module -> top-level names in {app} that
    /// only it has. Keep in step with $NekoModules in installer/install.ps1
    /// (--plugin-selftest compares them). Setup always installs these files;
    /// modules.json only says which modules are on.
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> ModuleFiles =>
        Modules.Manifests.Where(m => m.Files.Count > 0).ToDictionary(m => m.Module, m => m.Files.ToArray());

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
                ["install", var file, var sha] => Install(file, sha, null, false),
                ["install", var file, var sha, var source, var reviewed] => Install(file, sha, source, reviewed == "reviewed"),
                ["remove", var id] => Remove(id),
                ["modules", var list] => SetModules(list),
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

    static string Install(string package, string sha, string? source, bool reviewed)
    {
        // Only the official index is reviewed; a source is a name, never a path.
        if (source is not null && source != StoreCatalog.Official && StoreCatalog.NormalizeRepo(source) is null)
            throw new InvalidOperationException("not a store source: " + source);
        if (source != StoreCatalog.Official) reviewed = false;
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
            if (source is not null)
                File.WriteAllText(Path.Combine(target, SourceFile),
                    new JsonObject { ["source"] = source, ["reviewed"] = reviewed }.ToJsonString(), new UTF8Encoding(false));
            AddPluginFirewall(manifest, target);
            // Without the rule (the firewall service is off) the module still has the LAN of private networks.
            try { ModuleFirewall.KeepToLan(manifest); } catch (InvalidOperationException) { }
            // Turned off as well when an update no longer asks for it: the exemption outlives the files.
            bool local = manifest.Has(PluginPermissions.LocalApps);
            if (!ModuleSandbox.SetLoopback(manifest.Id, local) && local)
                throw new InvalidOperationException("could not let the module connect to programs on this PC");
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
        ModuleSandbox.SetLoopback(id, false);
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        ModuleSandbox.Delete(id); // its sandbox profile; its --data folder stays
        return "removed " + id;
    }

    // ---- first-party modules

    /// <summary>
    /// Turns modules on and off: writes {app}\modules.json. Their files are always
    /// installed by Setup, so nothing is downloaded or deleted here.
    /// </summary>
    static string SetModules(string list)
    {
        var chosen = list.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(m => m.Trim().ToLowerInvariant()).Where(Modules.All.Contains).Distinct().ToList();
        if (!chosen.Any(Modules.Views.Contains)) chosen.Add(Modules.ViewRadar);
        var ordered = Modules.All.Where(chosen.Contains).ToArray();
        File.WriteAllText(Path.Combine(App, "modules.json"),
            new JsonObject { ["modules"] = new JsonArray(ordered.Select(m => (JsonNode?)m).ToArray()) }.ToJsonString(),
            new UTF8Encoding(false));
        return "modules: " + string.Join(",", ordered);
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
        if (m.Firewall.Count == 0 || !m.Has(PluginPermissions.Lan)) return;
        // The module runs in its own AppContainer, so a rule must name that container
        // (INetFwRule3.LocalAppPackageId); rules for the program alone do not apply to it.
        string program = m.EntryType == "exe" ? Path.Combine(folder, m.Entry) : Path.Combine(App, "python", "python.exe");
        var container = ModuleSandbox.ContainerSid(m.Id);
        var policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2") ?? throw new InvalidOperationException("Windows Firewall is not available");
        var ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule") ?? throw new InvalidOperationException("Windows Firewall is not available");
        try
        {
        dynamic policy = Activator.CreateInstance(policyType)!;
        foreach (var (protocol, ports) in m.Firewall)
        {
            dynamic rule = Activator.CreateInstance(ruleType)!;
            rule.Name = RuleName(m.Id, protocol, ports);
            rule.Description = FirewallGroup;
            rule.Protocol = protocol == "tcp" ? 6 : 17;
            rule.LocalPorts = ports;
            rule.RemoteAddresses = "LocalSubnet";
            rule.Direction = 1;  // NET_FW_RULE_DIR_IN
            rule.Action = 1;     // NET_FW_ACTION_ALLOW
            rule.ApplicationName = program;
            rule.LocalAppPackageId = container;
            rule.Profiles = 0x7FFFFFFF;
            rule.Enabled = true;
            policy.Rules.Add(rule);
        }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        { throw new InvalidOperationException("could not add the firewall rules: " + e.Message); }
    }

    static void RemovePluginFirewall(string id)
    {
        // Rule names carry the id; netsh deletes by name, so list ours first.
        var names = RuleNames().Where(n => n.StartsWith($"nekodrop plugin {id} ", StringComparison.Ordinal)).Distinct();
        foreach (var name in names) Netsh("advfirewall", "firewall", "delete", "rule", $"name={name}");
        ModuleFirewall.Remove(id);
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
