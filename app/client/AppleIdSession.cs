// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static NekoDrop.AppleIdentity;

namespace NekoDrop;

/// <summary>WirDrop's appleid.exe sign-in, renewal, sign-out and log export.</summary>
internal static partial class AppleIdSession
{
    static string LogFile => Path.Combine(Out, "appleid.log");
    internal static bool HasLog => File.Exists(LogFile);
    static string WirDropDevice => Path.Combine(LocalAppData, "WirDrop", "device.txt");
    static string VirtualStoreAdi => Path.Combine(LocalAppData, "VirtualStore", "ProgramData", "Apple Computer", "iTunes", "adi");
    const string WirDropRegistryKey = @"Software\WirDrop";
    static string Exe => Path.Combine(AppContext.BaseDirectory, "appleid", "appleid.exe");

    /// <summary>appleid.exe is installed (it needs Rust at build time).</summary>
    internal static bool CanSignIn => File.Exists(Exe);

    /// <summary>True when either nekodrop's Apple ID folder or WirDrop's per-PC device file is on disk.</summary>
    internal static bool HasLocalState => Directory.Exists(Out) || File.Exists(WirDropDevice);

    /// <summary>
    /// Forgets the identity, the sign-in session, and the per-PC Anisette
    /// registration (device.txt, HKCU\Software\WirDrop, and CoreADI's
    /// VirtualStore adi folder) so the next sign-in provisions a fresh device
    /// identity. Keeps %LocalAppData%\WirDrop\icloud so it is not re-downloaded.
    /// </summary>
    internal static void SignOut()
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
        psi.Environment["APPLEID_CC"] = ContactsVcf.CountryCode();
        return psi;
    }

    static void AppendClientLog(string op, int exitCode, string? failure, string stderr)
    {
        try
        {
            Directory.CreateDirectory(Out);
            var sb = new StringBuilder();
            var ts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            sb.AppendLine($"[{ts}] [client] {op} exit={exitCode}" + (failure is not null ? $" error={failure}" : " ok"));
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
    static string RedactLog(string text)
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
    internal static void ExportLog(string destPath)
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
    internal static async Task<string?> SignIn(string email, string password, Action<JsonObject> say, Func<bool, Task<string?>> code)
    {
        await Writer.WaitAsync();
        try { return await RunSignIn(email, password, say, code); }
        finally { Writer.Release(); }
    }

    static async Task<string?> RunSignIn(string email, string password, Action<JsonObject> say, Func<bool, Task<string?>> code)
    {
        if (!CanSignIn) return L.T("aid.noTool");
        using var p = Process.Start(Info("--json"));
        if (p is null) return L.T("aid.noTool");
        var errTask = p.StandardError.ReadToEndAsync();
        await p.StandardInput.WriteLineAsync(new JsonObject { ["email"] = email, ["password"] = password, ["model"] = "MacBookPro18,3" }.ToJsonString());
        await p.StandardInput.FlushAsync();
        string? failure = L.T("aid.ended");
        while (await p.StandardOutput.ReadLineAsync() is { } line)
        {
            JsonObject? e;
            try { e = JsonNode.Parse(line) as JsonObject; } catch (System.Text.Json.JsonException) { continue; }
            if (e is null) continue;
            say(e);
            switch ((string?)e["ev"])
            {
                case "need_code":
                    var typed = await code((bool?)e["sent"] ?? false);
                    if (typed is null) { try { p.Kill(); } catch (Exception) { } return L.T("aid.cancelled"); }
                    await p.StandardInput.WriteLineAsync(new JsonObject { ["code"] = typed }.ToJsonString());
                    await p.StandardInput.FlushAsync();
                    break;
                case "done":
                case "later":
                    failure = null;
                    break;
                case "error":
                    failure = (string?)e["msg"] ?? L.T("aid.ended");
                    if (failure.Contains("-22410", StringComparison.Ordinal))
                        failure += "\n" + L.T("aid.fidoHint");
                    break;
            }
        }
        await p.WaitForExitAsync();
        var stderr = (await errTask).Trim();
        AppendClientLog("sign-in", p.ExitCode, failure, stderr);
        if (failure is null)
        {
            Directory.CreateDirectory(Dir);
            Write("source.txt", "appleid");
            Write("account.txt", email);
        }
        return failure;
    }

    /// <summary>appleid.exe --refresh, then --contacts: 0 renewed or nothing to do, 2 signed out, 1 later.</summary>
    internal static async Task<int> Refresh()
    {
        if (!Writer.Wait(0)) return 1;
        try
        {
            if (!CanSignIn || Source != "appleid") return 0;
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
        finally { Writer.Release(); }
    }

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b")]
    private static partial Regex EmailRegex();
    [GeneratedRegex(@"(?i)([A-Z]:\\Users\\)[^\\\s""]+")]
    private static partial Regex UserPathRegex();
    [GeneratedRegex(@"(?i)((?:X-Apple-GS-Token|X-Apple-I-MD(?:-M|-RINFO)?|X-Apple-Identity-Token|Authorization|security-code|password)\s*[:=]\s*)\S+")]
    private static partial Regex SecretHeaderRegex();

}
