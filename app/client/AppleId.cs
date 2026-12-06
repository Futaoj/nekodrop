// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoDrop;

/// <summary>
/// The Apple ID AirDrop identity for Contacts Only, the way a Mac has one: an
/// Apple-signed certificate, its key, and the validation record that ties
/// them to the Apple ID, in %LocalAppData%\nekodrop\appleid\identity. The
/// engine reads that folder (installer\nekodrop_identity.py).
///
/// Two ways to get it:
/// - sign in to the Apple ID on this PC with WirDrop's appleid.exe (MIT), which
///   asks Apple for the certificate as a Mac's sharingd does, keeps it renewed
///   and reads the iCloud contacts;
/// - import what seemoo-lab's airdrop-keychain-extractor took from a Mac's
///   keychain (certificate.pem, key.pem, validation_record.cms), with the
///   contacts from a vCard file.
/// </summary>
public static partial class AppleId
{
    static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string Out => Path.Combine(LocalAppData, "nekodrop", "appleid");
    public static string Dir => Path.Combine(Out, "identity");
    public static string LogFile => Path.Combine(Out, "appleid.log");
    public static bool HasLog => File.Exists(LogFile);
    static string WirDropDevice => Path.Combine(LocalAppData, "WirDrop", "device.txt");
    static string VirtualStoreAdi => Path.Combine(LocalAppData, "VirtualStore", "ProgramData", "Apple Computer", "iTunes", "adi");
    const string WirDropRegistryKey = @"Software\WirDrop";
    static string Exe => Path.Combine(AppContext.BaseDirectory, "appleid", "appleid.exe");

    /// <summary>appleid.exe is installed (it needs Rust at build time).</summary>
    public static bool CanSignIn => File.Exists(Exe);

    /// <summary>True when either nekodrop's Apple ID folder or WirDrop's per-PC device file is on disk.</summary>
    public static bool HasLocalState => Directory.Exists(Out) || File.Exists(WirDropDevice);

    /// <summary>The experimental switch is on and there is an identity: the engine uses it.</summary>
    public static bool InUse => App.Instance.Settings.AppleIdOn && Present;

    /// <summary>Who can send to this PC right now: "off", "contacts" or "everyone".</summary>
    public static string Receiving =>
        !App.Instance.Model.Allow ? "off" : App.Instance.Settings.Receive == "contacts" && InUse ? "contacts" : "everyone";

    public static bool Present =>
        File.Exists(Path.Combine(Dir, "certificate.der")) && File.Exists(Path.Combine(Dir, "key.pk8.der")) &&
        File.Exists(Path.Combine(Dir, "validation_record.cms"));

    /// <summary>"appleid" (signed in here) or "mac" (imported), "" without one.</summary>
    public static string Source => Read("source.txt").Trim();

    /// <summary>The Apple ID's e-mail as typed at sign-in, or "" (an import has none).</summary>
    public static string Account => Read("account.txt").Trim();

    public static int ContactCount =>
        Read("contact_hashes.txt").Split('\n').Count(l => l.Trim().Length == 64);

    /// <summary>When the certificate runs out, if it can be read.</summary>
    public static DateTime? CertificateUntil
    {
        get
        {
            try { using var c = new X509Certificate2(Path.Combine(Dir, "certificate.der")); return c.NotAfter; }
            catch (Exception) { return null; }
        }
    }

    static string Read(string name)
    {
        try { return File.ReadAllText(Path.Combine(Dir, name)); }
        catch (Exception) { return ""; }
    }

    static void Write(string name, string text) => File.WriteAllText(Path.Combine(Dir, name), text, new UTF8Encoding(false));

    /// <summary>
    /// Forgets the identity, the sign-in session, and the per-PC Anisette
    /// registration (device.txt, HKCU\Software\WirDrop, and CoreADI's
    /// VirtualStore adi folder) so the next sign-in provisions a fresh device
    /// identity. Keeps %LocalAppData%\WirDrop\icloud so it is not re-downloaded.
    /// </summary>
    public static void SignOut()
    {
        StopHelpers();
        if (Directory.Exists(Out)) Directory.Delete(Out, true);
        if (File.Exists(WirDropDevice)) File.Delete(WirDropDevice);
        if (Directory.Exists(VirtualStoreAdi)) Directory.Delete(VirtualStoreAdi, true);
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(WirDropRegistryKey, throwOnMissingSubKey: false);
    }

    static void StopHelpers()
    {
        var toolDir = Path.GetDirectoryName(Exe);
        if (string.IsNullOrEmpty(toolDir)) return;
        foreach (var name in new[] { "appleid", "appleid-anisette" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (p.MainModule?.FileName is { } path && path.StartsWith(toolDir, StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(3000);
                    }
                }
                catch (Exception) { }
                finally { p.Dispose(); }
            }
        }
    }

    /// <summary>The country of phone numbers written without one, for the contact hashes.</summary>
    static string CountryCode()
    {
        var region = RegionInfo.CurrentRegion.TwoLetterISORegionName;
        return region switch { "TW" => "886", "HK" => "852", "MO" => "853", "SG" => "65", "US" or "CA" => "1", "JP" => "81", "KR" => "82", _ => "86" };
    }

    static ProcessStartInfo Info(params string[] args)
    {
        Directory.CreateDirectory(Out);
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(Exe)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["APPLEID_OUT"] = Out;
        psi.Environment["APPLEID_LOG"] = LogFile;
        psi.Environment["APPLEID_CC"] = CountryCode();
        // Hand-set sign-in headers (Settings → Apple ID → Advanced); unset keeps the defaults.
        var s = App.Instance.Settings;
        if (CleanHeader(s.AppleIdClientInfo) is { } clientInfo) psi.Environment["APPLEID_CLIENT_INFO"] = clientInfo;
        if (CleanHeader(s.AppleIdUserAgent) is { } userAgent) psi.Environment["APPLEID_USER_AGENT"] = userAgent;
        return psi;
    }

    /// <summary>appleid's built-in User-Agent (WirDrop gsa::AGENT), shown in the settings as the default.</summary>
    public const string DefaultUserAgent = "akd/1.0 CFNetwork/3860.100.1 Darwin/25.7.0";
    /// <summary>The newer macOS akd Client Info SideStore users reported working (SideStore#1793); also the last automatic profile.</summary>
    public const string SuggestedClientInfo = "<MacBookPro13,3> <Mac OS X;27.2;26B118> <com.apple.AuthKit/1 (com.apple.akd/1.0)>";

    /// <summary>A header value from the settings: trimmed, one line, at most 256 characters; null if empty or unusable.</summary>
    internal static string? CleanHeader(string? value)
    {
        var v = value?.Trim();
        if (string.IsNullOrEmpty(v) || v.Length > 256 || v.Any(char.IsControl)) return null;
        return v;
    }

    static void AppendClientLog(string op, int exitCode, string? failure, string stderr)
    {
        try
        {
            Directory.CreateDirectory(Out);
            var sb = new StringBuilder();
            var ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            sb.AppendLine($"[{ts}] [client] {op} exit={exitCode}" + (failure is not null ? $" error={failure}" : " ok"));
            // Which sign-in headers were set by hand, so a log tells defaults from overrides.
            var s = App.Instance.Settings;
            if (CleanHeader(s.AppleIdClientInfo) is { } ci) sb.AppendLine($"[{ts}] [client] custom Client Info: {ci}");
            if (CleanHeader(s.AppleIdUserAgent) is { } ua) sb.AppendLine($"[{ts}] [client] custom User-Agent: {ua}");
            if (!string.IsNullOrWhiteSpace(stderr))
            {
                foreach (var line in stderr.Replace("\r\n", "\n").Split('\n'))
                {
                    if (line.Length > 0) sb.AppendLine($"[{ts}] [stderr] {line}");
                }
            }
            File.AppendAllText(LogFile, sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception) { }
    }

    /// <summary>Redacts personal identifiers and auth headers before exporting appleid.log (#42).</summary>
    public static string RedactLog(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = EmailRegex().Replace(text, "<email>");
        text = UserPathRegex().Replace(text, "$1<user>");
        text = SecretHeaderRegex().Replace(text, "$1<redacted>");
        var user = Environment.UserName;
        if (user.Length >= 2) text = text.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        var pc = Environment.MachineName;
        if (pc.Length >= 2) text = text.Replace(pc, "<pc>", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    /// <summary>Writes a redacted copy of appleid.log to <paramref name="destPath"/>.</summary>
    public static void ExportLog(string destPath)
    {
        var raw = File.Exists(LogFile) ? File.ReadAllText(LogFile, Encoding.UTF8) : "";
        var redacted = RedactLog(raw);
        File.WriteAllText(destPath, redacted, new UTF8Encoding(false));
    }

    /// <summary>
    /// Signs in (appleid.exe --json). Events go to <paramref name="say"/> as
    /// they come ("status", "need_code", "done", "later", "error");
    /// <paramref name="code"/> is asked for the verification code when Apple
    /// wants one. Returns null on success, else why not.
    /// </summary>
    public static async Task<string?> SignIn(string email, string password, Action<JsonObject> say, Func<bool, Task<string?>> code, CancellationToken cancellationToken)
    {
        var failure = await SignInOnce(email, password, say, code, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        // A stale ADI (#244): an adi.pb left by an old iTunes makes Apple answer
        // -22410 within a second, before the password is even checked. Move the
        // old ADI aside (kept, not deleted) and try once more: AOSKit registers
        // this PC again with a fresh one.
        if (failure is not null && failure.Contains("-22410", StringComparison.Ordinal) && MoveStaleAdi() is { } moved)
        {
            say(new JsonObject { ["ev"] = "status", ["msg"] = L.T("aid.adiReset") });
            AppendNote($"-22410 with an ADI older than 10 minutes: moved it to {moved}, trying again");
            failure = await SignInOnce(email, password, say, code, cancellationToken);
        }
        return failure;
    }

    /// <summary>Where Apple's ADI (adi.pb, adi-*.pb) lives: AOSKit's default, shared with iTunes.</summary>
    static string AdiFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Apple Computer", "iTunes", "adi");

    /// <summary>
    /// Moves adi*.pb into a dated backup folder next to them when none was written
    /// in the last 10 minutes (a fresh one is this PC's new registration, not a stale
    /// one). Returns the backup folder, or null when nothing was moved.
    /// </summary>
    internal static string? MoveStaleAdi(string? folder = null)
    {
        try
        {
            var dir = folder ?? AdiFolder;
            if (!Directory.Exists(dir)) return null;
            var files = Directory.GetFiles(dir, "adi*.pb");
            if (files.Length == 0 || files.Any(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < TimeSpan.FromMinutes(10))) return null;
            var backup = Path.Combine(dir, "nekodrop-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(backup);
            foreach (var f in files) File.Move(f, Path.Combine(backup, Path.GetFileName(f)));
            return backup;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppendNote("could not move the old ADI aside: " + e.Message);
            return null;
        }
    }

    /// <summary>--adi-reset-selftest: a fresh ADI stays, an old one moves aside whole.</summary>
    internal static int AdiSelfTest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nekodrop-adi-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "adi.pb"), "x");
            File.WriteAllText(Path.Combine(dir, "adi-2C7CFB60.pb"), "y");
            if (MoveStaleAdi(dir) is not null) { Console.Error.WriteLine("adi: a fresh ADI was moved"); return 1; }
            foreach (var f in Directory.GetFiles(dir, "adi*.pb")) File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-400));
            var moved = MoveStaleAdi(dir);
            if (moved is null || Directory.GetFiles(dir, "adi*.pb").Length != 0 || Directory.GetFiles(moved, "adi*.pb").Length != 2)
            { Console.Error.WriteLine("adi: a stale ADI was not moved aside whole"); return 1; }
            if (MoveStaleAdi(Path.Combine(dir, "missing")) is not null) { Console.Error.WriteLine("adi: a missing folder moved something"); return 1; }
            Console.WriteLine("adi reset self-test passed");
            return 0;
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    static void AppendNote(string text)
    {
        try
        {
            Directory.CreateDirectory(Out);
            var ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            File.AppendAllText(LogFile, $"[{ts}] [client] {text}{Environment.NewLine}", new UTF8Encoding(false));
        }
        catch (Exception) { }
    }

    static async Task<string?> SignInOnce(string email, string password, Action<JsonObject> say, Func<bool, Task<string?>> code, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CanSignIn) return L.T("aid.noTool");
        using var p = Process.Start(Info("--json"));
        if (p is null) return L.T("aid.noTool");
        var errTask = p.StandardError.ReadToEndAsync();
        try
        {
            await p.StandardInput.WriteLineAsync(new JsonObject { ["email"] = email, ["password"] = password, ["model"] = "MacBookPro18,3" }.ToJsonString().AsMemory(), cancellationToken);
            await p.StandardInput.FlushAsync(cancellationToken);
            string? failure = L.T("aid.ended");
            while (await p.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                JsonObject? e;
                try { e = JsonNode.Parse(line) as JsonObject; } catch (System.Text.Json.JsonException) { continue; }
                if (e is null) continue;
                say(e);
                switch ((string?)e["ev"])
                {
                    case "need_code":
                        var typed = await code((bool?)e["sent"] ?? false).WaitAsync(cancellationToken);
                        if (typed is null) return L.T("aid.cancelled");
                        await p.StandardInput.WriteLineAsync(new JsonObject { ["code"] = typed }.ToJsonString().AsMemory(), cancellationToken);
                        await p.StandardInput.FlushAsync(cancellationToken);
                        break;
                    case "done":
                    case "later":
                        failure = null;
                        break;
                    case "error":
                        failure = (string?)e["msg"] ?? L.T("aid.ended");
                        // Hand-set headers that don't match each other are refused like ADP (#244): say so first.
                        var custom = CleanHeader(App.Instance.Settings.AppleIdClientInfo) is not null || CleanHeader(App.Instance.Settings.AppleIdUserAgent) is not null;
                        if (custom && (failure.Contains("-22410", StringComparison.Ordinal) || failure.Contains("401", StringComparison.Ordinal)))
                            failure += "\n" + L.T("aid.headersMismatch");
                        if (failure.Contains("-22410", StringComparison.Ordinal))
                            failure += "\n" + L.T("aid.fidoHint");
                        break;
                }
            }
            await p.WaitForExitAsync(cancellationToken);
            var stderr = (await errTask).Trim();
            AppendClientLog("sign-in", p.ExitCode, failure, stderr);
            cancellationToken.ThrowIfCancellationRequested();
            if (failure is null)
            {
                Directory.CreateDirectory(Dir);
                Write("source.txt", "appleid");
                Write("account.txt", email);
            }
            return failure;
        }
        finally
        {
            // Disposing Process releases its handle but does not stop the helper.
            if (!p.HasExited)
            {
                try { p.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (p.HasExited) { }
                catch (Win32Exception) when (p.HasExited) { }
                await p.WaitForExitAsync();
            }
            await errTask;
        }
    }

    /// <summary>appleid.exe --refresh, then --contacts: 0 renewed or nothing to do, 2 signed out, 1 later.</summary>
    public static async Task<int> Refresh()
    {
        if (!CanSignIn || Source != "appleid") return 0;
        try
        {
            using var p = Process.Start(Info("--refresh"));
            if (p is null) return 1;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            p.StandardInput.Close();
            await p.WaitForExitAsync();
            await outTask;
            var stderr = (await errTask).Trim();
            if (stderr.Length > 0 || p.ExitCode != 0) AppendClientLog("refresh", p.ExitCode, null, stderr);
            if (p.ExitCode == 0)
            {
                using var c = Process.Start(Info("--contacts"));
                if (c is not null)
                {
                    var cOutTask = c.StandardOutput.ReadToEndAsync();
                    var cErrTask = c.StandardError.ReadToEndAsync();
                    c.StandardInput.Close();
                    await c.WaitForExitAsync();
                    await cOutTask;
                    var cStderr = (await cErrTask).Trim();
                    if (cStderr.Length > 0 || c.ExitCode != 0) AppendClientLog("contacts", c.ExitCode, null, cStderr);
                }
            }
            return p.ExitCode;
        }
        catch (Exception) { return 1; }
    }

    // ------------------------------------------------------- from a Mac

    /// <summary>
    /// Takes certificate.pem, key.pem and validation_record.cms from a folder
    /// (airdrop-keychain-extractor's output). Returns null when done, else why
    /// not; "need_passphrase" when the key is encrypted and none was given.
    /// </summary>
    public static string? ImportFromMac(string folder, string? passphrase)
    {
        string F(string n) => Path.Combine(folder, n);
        foreach (var n in new[] { "certificate.pem", "key.pem", "validation_record.cms" })
            if (!File.Exists(F(n))) return L.F("aid.missing", n);
        try
        {
            var certificate = X509Certificate2.CreateFromPem(File.ReadAllText(F("certificate.pem")));
            var keyText = File.ReadAllText(F("key.pem"));
            using var rsa = RSA.Create();
            if (keyText.Contains("ENCRYPTED"))
            {
                if (string.IsNullOrEmpty(passphrase)) return "need_passphrase";
                rsa.ImportFromEncryptedPem(keyText, passphrase);
            }
            else rsa.ImportFromPem(keyText);
            // The key must be the certificate's.
            using var withKey = certificate.CopyWithPrivateKey(rsa);
            var record = File.ReadAllBytes(F("validation_record.cms"));
            if (RecordHashes(record).Count == 0) return L.T("aid.badRecord");
            var contacts = Read("contact_hashes.txt");
            if (Directory.Exists(Out)) Directory.Delete(Out, true);
            Directory.CreateDirectory(Dir);
            File.WriteAllBytes(Path.Combine(Dir, "certificate.der"), certificate.RawData);
            File.WriteAllBytes(Path.Combine(Dir, "key.pk8.der"), rsa.ExportPkcs8PrivateKey());
            File.WriteAllBytes(Path.Combine(Dir, "validation_record.cms"), record);
            Write("hashes.txt", string.Join("\n", RecordHashes(record)));
            Write("source.txt", "mac");
            if (contacts.Length > 0) Write("contact_hashes.txt", contacts);
            return null;
        }
        catch (CryptographicException e) { return L.T("aid.badKey") + " " + e.Message; }
        catch (Exception e) { return e.Message; }
    }

    /// <summary>"email &lt;hex&gt;" and "phone &lt;hex&gt;" lines for the hashes a record vouches for.</summary>
    static List<string> RecordHashes(byte[] record)
    {
        var text = Encoding.Latin1.GetString(record);
        var lines = new List<string>();
        foreach (var (key, kind) in new[] { ("ValidatedEmailHashes", "email"), ("ValidatedPhoneHashes", "phone") })
        {
            var at = text.IndexOf("<key>" + key + "</key>", StringComparison.Ordinal);
            if (at < 0) continue;
            var start = text.IndexOf("<array>", at, StringComparison.Ordinal);
            var end = start < 0 ? -1 : text.IndexOf("</array>", start, StringComparison.Ordinal);
            if (end < 0) continue;
            var body = text[start..end];
            foreach (Match m in HexString().Matches(body)) lines.Add($"{kind} {m.Groups[1].Value.ToLowerInvariant()}");
            foreach (Match m in DataBlob().Matches(body))
            {
                try
                {
                    var raw = Convert.FromBase64String(Regex.Replace(m.Groups[1].Value, @"\s", ""));
                    if (raw.Length == 32) lines.Add($"{kind} {Convert.ToHexString(raw).ToLowerInvariant()}");
                }
                catch (FormatException) { }
            }
        }
        return lines;
    }

    [GeneratedRegex(@"<string>\s*([0-9A-Fa-f]{64})\s*</string>")]
    private static partial Regex HexString();
    [GeneratedRegex(@"<data>\s*([A-Za-z0-9+/=\s]+?)\s*</data>")]
    private static partial Regex DataBlob();
    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();
    [GeneratedRegex(@"(?i)([A-Z]:\\Users\\)[^\\\s""]+")]
    private static partial Regex UserPathRegex();
    [GeneratedRegex(@"(?i)((?:X-Apple-GS-Token|X-Apple-I-MD(?:-M|-RINFO)?|X-Apple-Identity-Token|Authorization|security-code|password)\s*[:=]\s*)\S+")]
    private static partial Regex SecretHeaderRegex();

    // ------------------------------------------------------ the contacts

    /// <summary>
    /// The contacts from a vCard file (exported from Contacts on a Mac or an
    /// iPhone, or from iCloud.com): SHA-256 of each e-mail address and phone
    /// number in the spellings Apple may have hashed. Returns how many people.
    /// </summary>
    public static int ImportContacts(string vcf)
    {
        var text = File.ReadAllText(vcf);
        var hashes = new HashSet<string>();
        var people = 0;
        foreach (var raw in Regex.Split(text, "\r?\n(?![ \t])")) // unfolded lines
        {
            var line = Regex.Replace(raw, @"\r?\n[ \t]", "");
            if (line.StartsWith("BEGIN:VCARD", StringComparison.OrdinalIgnoreCase)) { people++; continue; }
            var colon = line.IndexOf(':');
            if (colon < 0) continue;
            var name = line[..colon].Split(';')[0];
            var dot = name.LastIndexOf('.');
            if (dot >= 0) name = name[(dot + 1)..]; // item1.EMAIL
            var value = line[(colon + 1)..].Trim();
            if (name.Equals("EMAIL", StringComparison.OrdinalIgnoreCase))
                foreach (var s in new[] { value.ToLowerInvariant(), value }) hashes.Add(Sha(s));
            else if (name.Equals("TEL", StringComparison.OrdinalIgnoreCase))
                foreach (var s in PhoneSpellings(value.Replace("tel:", ""))) hashes.Add(Sha(s));
        }
        Directory.CreateDirectory(Dir);
        Write("contact_hashes.txt", string.Join("\n", hashes));
        return people;
    }

    static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    /// <summary>The same spellings as appleid.exe (patched by scripts\patch-appleid.py).</summary>
    static List<string> PhoneSpellings(string raw)
    {
        var digits = new string(raw.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length < 5) return [];
        var cc = CountryCode();
        string e164 = raw.TrimStart().StartsWith('+') ? "+" + digits
            : digits.StartsWith("00") ? "+" + digits[2..]
            : digits.Length == 11 && digits[0] == '1' ? "+86" + digits
            : digits.StartsWith('0') ? "+" + cc + digits[1..]
            : "+" + digits;
        var out_ = new List<string> { e164, e164[1..], digits };
        if (e164.StartsWith("+" + cc)) out_.Add("0" + e164[(cc.Length + 1)..]);
        if (e164.StartsWith("+86")) out_.Add(e164[3..]);
        return out_;
    }
}
