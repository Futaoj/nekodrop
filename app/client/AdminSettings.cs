// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NekoDrop;

internal enum AdminResult { Applied, Cancelled, Rejected, CardMismatch, Unavailable }

// A short-lived elevated instance handles only machine settings. It never starts the
// tray, handles Explorer paths or reads the user's settings, credentials or engine.
internal static class AdminSettings
{
    public const string Switch = "--apply-radio-settings";
    static readonly Regex Hardware = new(@"\APCI\\VEN_[A-Fa-f0-9]{4}&DEV_[A-Fa-f0-9]{4}(?:&SUBSYS_[A-Fa-f0-9]{8})?(?:&REV_[A-Fa-f0-9]{2})?\z");

    static bool Text(JsonObject cmd, string key, out string value)
    {
        value = "";
        if (cmd[key] is not JsonValue node || !node.TryGetValue<string>(out var text)) return false;
        value = text;
        return true;
    }

    internal static bool Valid(JsonObject cmd)
    {
        if (!Text(cmd, "do", out var action)) return false;
        switch (action)
        {
            case "mode":
                return cmd.Count == 2 && Text(cmd, "mode", out var mode) && mode is "concurrent" or "ondemand" or "off";
            case "wifi-forget":
                return cmd.Count == 2 && Text(cmd, "ssid", out var ssid) && ssid.Length > 0 &&
                    Encoding.UTF8.GetByteCount(ssid) <= 32 && !ssid.Any(char.IsControl);
            case "card-manual":
                if (cmd.Count != 3 || !Text(cmd, "hw", out var hw) || !Text(cmd, "model", out var model)) return false;
                return hw == "" && model == "" || Hardware.IsMatch(hw) && model.Length is > 0 and <= 48 &&
                    model.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
            case "fast-unlock": case "coex-plan": case "high-throughput": case "e138-indoor-cn":
                return cmd.Count == 2 && cmd["on"] is JsonValue flag && flag.TryGetValue<bool>(out _);
            default: return false;
        }
    }

    internal static async Task<AdminResult> Submit(JsonObject[] commands)
    {
        if (commands.Length == 0) return AdminResult.Applied;
        if (commands.Length > 7 || !commands.All(Valid)) return AdminResult.Rejected;
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(commands);
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            Verb = "runas", UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory,
            ArgumentList = { Switch, Convert.ToBase64String(bytes) }
        };
        try
        {
            using var helper = await Task.Run(() => Process.Start(start));
            if (helper is null) return AdminResult.Unavailable;
            await helper.WaitForExitAsync();
            return Enum.IsDefined(typeof(AdminResult), helper.ExitCode) ? (AdminResult)helper.ExitCode : AdminResult.Unavailable;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return AdminResult.Cancelled; }
        catch (Exception) { return AdminResult.Unavailable; }
    }

    internal static async Task<AdminResult> Run(string encoded)
    {
        try
        {
            if (encoded.Length is 0 or > 8192) return AdminResult.Rejected;
            using var identity = WindowsIdentity.GetCurrent();
            if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return AdminResult.Rejected;
            if (JsonNode.Parse(Convert.FromBase64String(encoded)) is not JsonArray batch || batch.Count is 0 or > 7)
                return AdminResult.Rejected;
            if (batch.Any(c => c is not JsonObject cmd || !Valid(cmd))) return AdminResult.Rejected;
            using var pipe = ServiceLink.Connect("nekodrop");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            return await Apply(pipe, batch.Cast<JsonObject>(), timeout.Token);
        }
        catch (Exception) { return AdminResult.Unavailable; }
    }

    internal static async Task<AdminResult> Apply(Stream pipe, IEnumerable<JsonObject> commands, CancellationToken ct)
    {
        using var input = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
        var request = new StringBuilder();
        foreach (var command in commands)
            request.AppendLine(command.ToJsonString());
        string token = Guid.NewGuid().ToString("N");
        var status = new JsonObject { ["do"] = "status", ["token"] = token };
        request.AppendLine(status.ToJsonString());
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(request.ToString()), ct);
        // The service processes commands on one connection in order. Only our
        // correlated status confirms the batch, since other clients can change state.
        while (await input.ReadLineAsync(ct) is { } line)
        {
            if (JsonNode.Parse(line) is not JsonObject reply) continue;
            if ((string?)reply["code"] == "admin-required") return AdminResult.Rejected;
            if ((string?)reply["event"] == "card-manual" && !string.IsNullOrEmpty((string?)reply["error"]))
                return AdminResult.CardMismatch;
            if ((string?)reply["event"] == "state" && (string?)reply["token"] == token) return AdminResult.Applied;
        }
        return AdminResult.Unavailable;
    }
}
