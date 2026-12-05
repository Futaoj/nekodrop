// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoDrop;

/// <summary>A module offered online: its manifest (the same plugin.json), where to get it and from whom.</summary>
public sealed record StoreEntry(
    PluginManifest Manifest,
    string Download,
    string Sha256,
    long Size,
    /// <summary>"official" for the reviewed store, else the source ("owner/repo").</summary>
    string Source,
    /// <summary>True only for entries of the official index whose signature checked out.</summary>
    bool Reviewed,
    /// <summary>The module's own repository, when it has one.</summary>
    string Repo);

/// <summary>
/// The online plugin store (docs/MODULE-GUIDE.md). The official index lives in
/// the nekodrop-store repository: modules get there only through a pull request
/// the maintainer reviews and merges, and CI signs index.json. nekodrop checks
/// that signature with the public key below, so a mirror can serve the bytes
/// but cannot change the list. Users may also add their own sources, any GitHub
/// repository that is a module (plugin.json at its root and a .nekoplugin in its
/// latest release) or a catalog (index.json at its root); those are shown as not
/// reviewed.
/// </summary>
public static class StoreCatalog
{
    public const string OfficialRepo = "zheznanohana/nekodrop-store";
    public const string Official = "official";
    const string Raw = "https://raw.githubusercontent.com/";
    /// <summary>
    /// ECDSA P-256 public keys (SubjectPublicKeyInfo) trusted to sign the official
    /// index.json; one signature from any of them is enough. The first is the key CI
    /// signs with (secret STORE_SIGNING_KEY); the second is a backup kept offline,
    /// never in CI. If the first is lost or leaked: sign with the backup, ship a
    /// release that drops the old key and adds a new backup, then retire the old
    /// key from CI. Old clients keep working through the backup until they update.
    /// </summary>
    internal static readonly string[] PublicKeys =
    [
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAELKLEF5nUI+qxa132QWpPheErEKl4fkqoe2fqhUFYxwthDmu3IM+UP0CGRWC28ccovWd0yhnaxON3QGFP/9/Cng==",
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE1UzFpMABlE+j2FHIALNuPZeaLXCZsj6r4LvBCQxCLdllUkIVLJOi3NZNyUkKP5BBgX7HwUGbtGhKFJwkqlCO8A==",
    ];
    static readonly Regex RepoPattern = new(@"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9._-]{1,100}$", RegexOptions.CultureInvariant);
    static readonly Regex HexPattern = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    /// <summary>"owner/repo" from what a user typed (also a github.com URL), or null.</summary>
    public static string? NormalizeRepo(string text)
    {
        var t = text.Trim().TrimEnd('/');
        foreach (var prefix in new[] { "https://github.com/", "http://github.com/", "github.com/" })
            if (t.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) t = t[prefix.Length..];
        if (t.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) t = t[..^4];
        return RepoPattern.IsMatch(t) && !t.Contains("..") ? t : null;
    }

    /// <summary>
    /// True when <paramref name="signatures"/> holds a signature of <paramref name="data"/>
    /// by one of the trusted keys: one base64 DER signature per line (index.json.sig
    /// may carry several while keys are being rotated).
    /// </summary>
    public static bool Verify(byte[] data, string signatures, IEnumerable<string>? publicKeys = null)
    {
        var lines = signatures.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var publicKey in publicKeys ?? PublicKeys)
            foreach (var line in lines.Take(8))
                try
                {
                    using var key = ECDsa.Create();
                    key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
                    if (key.VerifyData(data, Convert.FromBase64String(line), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                        return true;
                }
                catch (Exception e) when (e is FormatException or CryptographicException) { }
        return false;
    }

    /// <summary>
    /// Reads an index.json: {"format": 1, "plugins": [{"manifest": {plugin.json},
    /// "download": "https://…", "sha256": "…", "size": n, "repo": "owner/name"}]}.
    /// Entries that do not check out are skipped, and why goes to <paramref name="problems"/>.
    /// </summary>
    public static List<StoreEntry> ParseIndex(string json, string source, bool reviewed, List<string>? problems = null)
    {
        var list = new List<StoreEntry>();
        if (JsonNode.Parse(json) is not JsonObject root || root["plugins"] is not JsonArray plugins)
            throw new FormatException("index.json has no plugins list");
        foreach (var node in plugins)
        {
            try
            {
                if (node is not JsonObject o || o["manifest"] is not JsonObject manifest) throw new FormatException("an entry has no manifest");
                var m = PluginManifest.Parse(manifest.ToJsonString());
                var download = (string?)o["download"] ?? "";
                var sha = ((string?)o["sha256"] ?? "").ToLowerInvariant();
                long size = o["size"] is JsonValue sv && sv.TryGetValue<long>(out var n) ? n : 0;
                var repo = NormalizeRepo((string?)o["repo"] ?? "") ?? "";
                if (!Uri.TryCreate(download, UriKind.Absolute, out var uri) || uri.Scheme != "https") throw new FormatException($"{m.Id}: the download must be an https link");
                if (!HexPattern.IsMatch(sha)) throw new FormatException($"{m.Id}: no SHA-256");
                if (size < 0 || size > PluginInstaller.MaxPackageBytes) throw new FormatException($"{m.Id}: size");
                if (list.Any(e => e.Manifest.Id == m.Id)) continue;
                list.Add(new StoreEntry(m, download, sha, size, source, reviewed, repo));
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException) { problems?.Add(e.Message); }
        }
        return list;
    }

    /// <summary>A module repository: plugin.json at its root, a .nekoplugin in the latest release with GitHub's SHA-256 digest.</summary>
    public static StoreEntry ParseModuleRepo(string repo, string pluginJson, string releaseJson)
    {
        var m = PluginManifest.Parse(pluginJson);
        if (JsonNode.Parse(releaseJson) is not JsonObject release || release["assets"] is not JsonArray assets)
            throw new FormatException($"{repo}: no release");
        foreach (var a in assets.OfType<JsonObject>())
        {
            var name = (string?)a["name"] ?? "";
            if (!name.EndsWith(".nekoplugin", StringComparison.OrdinalIgnoreCase)) continue;
            var digest = (string?)a["digest"] ?? "";
            if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || !HexPattern.IsMatch(digest[7..].ToLowerInvariant()))
                throw new FormatException($"{repo}: the release gives no SHA-256 for {name}");
            var url = (string?)a["browser_download_url"] ?? "";
            if (!url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) throw new FormatException($"{repo}: download link");
            long size = a["size"] is JsonValue sv && sv.TryGetValue<long>(out var n) ? n : 0;
            return new StoreEntry(m, url, digest[7..].ToLowerInvariant(), size, repo, false, repo);
        }
        throw new FormatException($"{repo}: the latest release has no .nekoplugin");
    }

    /// <summary>GitHub URLs and the same through the updater's mirrors (they only carry bytes that are checked).</summary>
    static IEnumerable<string> Candidates(string url) =>
        url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) || url.StartsWith(Raw, StringComparison.OrdinalIgnoreCase)
            ? new[] { url }.Concat(Updater.Mirrors.Select(m => m.TrimEnd('/') + "/" + url))
            : [url];

    static HttpClient Client(TimeSpan timeout)
    {
        var c = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10) })
        { Timeout = timeout };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("nekodrop-store");
        return c;
    }

    /// <summary>The text at a URL (GitHub first, then mirrors), or null when none answered; 404 is null at once.</summary>
    static async Task<byte[]?> Get(HttpClient http, string url, bool mirrors = true)
    {
        foreach (var candidate in mirrors ? Candidates(url) : [url])
        {
            try
            {
                using var resp = await http.GetAsync(candidate);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotFound && candidate == url) return null;
                if (!resp.IsSuccessStatusCode) continue;
                var bytes = await resp.Content.ReadAsByteArrayAsync();
                if (bytes.Length > 4 * 1024 * 1024) return null;
                return bytes;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { }
        }
        return null;
    }

    /// <summary>
    /// Everything the store offers: the official index (signed) and each source the
    /// user added. Problems (unreachable, bad signature, bad entries) come back as text.
    /// </summary>
    public static async Task<(List<StoreEntry> Entries, List<string> Problems)> Load(IEnumerable<string> sources)
    {
        var entries = new List<StoreEntry>();
        var problems = new List<string>();
        using var http = Client(TimeSpan.FromSeconds(20));

        var index = await Get(http, $"{Raw}{OfficialRepo}/main/index.json");
        var sig = await Get(http, $"{Raw}{OfficialRepo}/main/index.json.sig");
        if (index is null) problems.Add(L.T("store.online.unreachable"));
        else if (sig is null || !Verify(index, Encoding.ASCII.GetString(sig))) problems.Add(L.T("store.online.badSignature"));
        else
            try { entries.AddRange(ParseIndex(Encoding.UTF8.GetString(index), Official, reviewed: true, problems)); }
            catch (Exception e) when (e is FormatException or JsonException) { problems.Add(e.Message); }

        foreach (var repo in sources.Select(NormalizeRepo).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var catalog = await Get(http, $"{Raw}{repo}/HEAD/index.json");
                if (catalog is not null)
                {
                    foreach (var e in ParseIndex(Encoding.UTF8.GetString(catalog), repo, reviewed: false, problems))
                        if (!entries.Any(x => x.Manifest.Id == e.Manifest.Id)) entries.Add(e);
                    continue;
                }
                var plugin = await Get(http, $"{Raw}{repo}/HEAD/plugin.json");
                if (plugin is null) { problems.Add(L.F("store.online.notModule", repo)); continue; }
                var release = await Get(http, $"https://api.github.com/repos/{repo}/releases/latest", mirrors: false);
                if (release is null) { problems.Add(L.F("store.online.noRelease", repo)); continue; }
                var entry = ParseModuleRepo(repo, Encoding.UTF8.GetString(plugin), Encoding.UTF8.GetString(release));
                if (!entries.Any(x => x.Manifest.Id == entry.Manifest.Id)) entries.Add(entry);
            }
            catch (Exception e) when (e is FormatException or JsonException or InvalidOperationException) { problems.Add($"{repo}: {e.Message}"); }
        }
        return (entries, problems);
    }

    /// <summary>Downloads an entry's package into <paramref name="folder"/> and checks size and SHA-256; null when it failed.</summary>
    public static async Task<string?> Download(StoreEntry entry, string folder, IProgress<int>? progress)
    {
        var path = Path.Combine(folder, $"{entry.Manifest.Id}-{entry.Manifest.Version}.nekoplugin");
        using var http = Client(TimeSpan.FromMinutes(30));
        foreach (var candidate in Candidates(entry.Download))
        {
            try
            {
                using var resp = await http.GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead);
                if (!resp.IsSuccessStatusCode) continue;
                var total = resp.Content.Headers.ContentLength ?? entry.Size;
                if (total > PluginInstaller.MaxPackageBytes) return null;
                await using (var src = await resp.Content.ReadAsStreamAsync())
                await using (var dst = File.Create(path))
                {
                    var buffer = new byte[81920];
                    long done = 0;
                    int read;
                    while ((read = await src.ReadAsync(buffer)) > 0)
                    {
                        done += read;
                        if (done > PluginInstaller.MaxPackageBytes) throw new IOException("too large");
                        await dst.WriteAsync(buffer.AsMemory(0, read));
                        if (total > 0) progress?.Report((int)(done * 100 / total));
                    }
                }
                if (string.Equals(PluginInstaller.Sha256(path), entry.Sha256, StringComparison.OrdinalIgnoreCase)) return path;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { }
            try { File.Delete(path); } catch (Exception) { }
        }
        return null;
    }

    /// <summary>
    /// Makes a .nekoplugin from a module folder (plugin.json at its root), as
    /// scripts\pack-plugin.ps1 does; checks the manifest first. Returns the file.
    /// </summary>
    public static string Pack(string folder, string outFolder)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        var m = PluginManifest.Parse(File.ReadAllText(Path.Combine(folder, PluginManifest.FileName)));
        if (!File.Exists(Path.Combine(folder, m.Entry))) throw new FormatException($"plugin.json: the entry {m.Entry} is not in the folder");
        Directory.CreateDirectory(outFolder);
        var target = Path.Combine(outFolder, $"{m.Id}-{m.Version}.nekoplugin");
        if (File.Exists(target)) File.Delete(target);
        using var zip = System.IO.Compression.ZipFile.Open(target, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var rel = file[(folder.Length + 1)..];
            if (rel.Split('\\').Any(p => p is "__pycache__" or ".git")) continue;
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, file, rel.Replace('\\', '/'), System.IO.Compression.CompressionLevel.Optimal);
        }
        return target;
    }

    /// <summary>
    /// The page in the store repository where a module is submitted from the app
    /// (an issue form; its fields are filled in, the user drops the file in).
    /// Only the module's id, version and SHA-256 go into the link.
    /// </summary>
    public static string SubmitUrl(PluginManifest m, string sha256) =>
        $"https://github.com/{OfficialRepo}/issues/new?template=submit.yml" +
        $"&title={Uri.EscapeDataString($"Submit {m.Id} {m.Version}")}" +
        $"&id={Uri.EscapeDataString(m.Id)}&version={Uri.EscapeDataString(m.Version)}&sha256={sha256}";
}
