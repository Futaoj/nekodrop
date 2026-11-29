// SPDX-License-Identifier: GPL-2.0-only
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NekoDrop.Service;

/// <summary>
/// The Wi-Fi networks nekodrop can join itself, like Windows' saved networks:
/// imported from Windows' profiles while Intel's driver has the card, and
/// added when the user connects with a password. Stored encrypted with DPAPI
/// (machine scope) in a file only SYSTEM and Administrators can open, since
/// once nekodrop owns the card Windows' own profiles can no longer be read.
/// </summary>
public sealed class KnownNetworks
{
    public sealed record NetworkInfo(string Ssid, bool Open, bool AutoConnect, bool Hidden, DateTime LastUsed, bool HasKey);

    sealed record Entry
    {
        public string Ssid { get; set; } = "";
        public string? Passphrase { get; set; }
        public string? PskHex { get; set; }
        public byte[]? ProtectedKey { get; set; }
        public bool Open { get; set; }
        public bool AutoConnect { get; set; } = true;
        public bool Hidden { get; set; }
        public DateTime LastUsed { get; set; }
        [JsonIgnore] public NetworkInfo Info => new(Ssid, Open, AutoConnect, Hidden, LastUsed, Open || ProtectedKey is not null);
    }

    internal sealed record Credentials(string? Passphrase, string? PskHex);
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("nekodrop/network-store/v1");
    readonly object _lock = new();
    readonly string _filePath;
    List<Entry> _entries = [];

    KnownNetworks(string path) => _filePath = path;

    bool _preserveUnreadableStore;

    public static KnownNetworks Load()
    {
        var path = Path.Combine(ServiceConfig.Folder, "networks.dat");
        try { return Load(path); }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Cannot read saved networks: {0}", e.Message);
            return new KnownNetworks(path) { _preserveUnreadableStore = true };
        }
    }

    internal static KnownNetworks Load(string path)
    {
        var store = new KnownNetworks(path);
        ServiceConfig.RejectReparsePoint(Path.GetDirectoryName(path)!);
        ServiceConfig.RejectReparsePoint(path);
        if (!File.Exists(path)) return store;
        byte[] encrypted = File.ReadAllBytes(path), plain;
        try { plain = ProtectedData.Unprotect(encrypted, Entropy, DataProtectionScope.LocalMachine); }
        catch (CryptographicException)
        {
            // Existing installations stored the entire array with no optional entropy.
            plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.LocalMachine);
        }
        try
        {
            store._entries = JsonSerializer.Deserialize<List<Entry>>(plain) ?? [];
            foreach (var e in store._entries)
            {
                if (e is null || string.IsNullOrEmpty(e.Ssid)) throw new JsonException("Invalid saved network entry");
                if (e.Passphrase is null && e.PskHex is null) continue;
                e.ProtectedKey = Protect(new Credentials(e.Passphrase, e.PskHex));
                e.Passphrase = e.PskHex = null;
            }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
        return store;
    }

    static byte[] Protect<T>(T value)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(value);
        try { return ProtectedData.Protect(plain, Entropy, DataProtectionScope.LocalMachine); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal Credentials? ReadCredentials(string ssid)
    {
        lock (_lock)
        {
            if (_entries.FirstOrDefault(e => e.Ssid == ssid)?.ProtectedKey is not { } key) return null;
            var plain = ProtectedData.Unprotect(key, Entropy, DataProtectionScope.LocalMachine);
            try { return JsonSerializer.Deserialize<Credentials>(plain); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
    }

    void Save(List<Entry> entries)
    {
        ServiceConfig.EnsureSecureDirectory(Path.GetDirectoryName(_filePath)!);
        if (_preserveUnreadableStore && File.Exists(_filePath))
        {
            ServiceConfig.RejectReparsePoint(_filePath);
            SecureFile.Write(_filePath + "." + Guid.NewGuid().ToString("N") + ".bak", File.ReadAllBytes(_filePath));
            _preserveUnreadableStore = false;
        }
        SecureFile.Write(_filePath, Protect(entries));
        _entries = entries;
    }

    public NetworkInfo? Find(string ssid)
    {
        lock (_lock) return _entries.FirstOrDefault(e => e.Ssid == ssid)?.Info;
    }

    public List<NetworkInfo> All()
    {
        lock (_lock) return [.. _entries.OrderByDescending(e => e.LastUsed).Select(e => e.Info)];
    }

    /// <summary>Adds or updates a network (a new password replaces the old one).</summary>
    public void Remember(string ssid, string? passphrase, string? pskHex, bool open,
                         bool? autoConnect = null, bool used = true, bool? hidden = null)
    {
        lock (_lock)
        {
            var entries = new List<Entry>(_entries);
            int index = entries.FindIndex(x => x.Ssid == ssid);
            var e = index < 0 ? new Entry { Ssid = ssid } : entries[index] with { };
            if (passphrase is not null || pskHex is not null || open)
            {
                e.ProtectedKey = open ? null : Protect(new Credentials(passphrase, pskHex));
                e.Open = open;
            }
            if (autoConnect is bool a) e.AutoConnect = a;
            if (hidden is bool h) e.Hidden = h;
            if (used) e.LastUsed = DateTime.UtcNow;
            if (index < 0) entries.Add(e); else entries[index] = e;
            Save(entries);
        }
    }

    public bool Forget(string ssid)
    {
        lock (_lock)
        {
            var entries = _entries.Where(e => e.Ssid != ssid).ToList();
            var removed = entries.Count != _entries.Count;
            if (removed) Save(entries);
            return removed;
        }
    }

    public void SetAutoConnect(string ssid, bool on)
    {
        lock (_lock)
        {
            int index = _entries.FindIndex(e => e.Ssid == ssid);
            if (index >= 0)
            {
                var entries = new List<Entry>(_entries);
                entries[index] = entries[index] with { AutoConnect = on };
                Save(entries);
            }
        }
    }

    /// <summary>Windows' saved profiles (only while Intel's driver has the card).</summary>
    public int ImportFromWindows()
    {
        var n = 0;
        foreach (var p in Wlan.SavedProfiles())
        {
            if (Find(p.Ssid) is { HasKey: true } existing)
            {
                if (p.Hidden && !existing.Hidden)
                    Remember(p.Ssid, null, null, false, used: false, hidden: true);
                continue;
            }
            Remember(p.Ssid, p.Passphrase, p.PskHex, p.Open, autoConnect: p.AutoConnect, used: false, hidden: p.Hidden);
            n++;
        }
        return n;
    }
}
