// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Pipes;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace NekoDrop;

/// <summary>The connection to NekoDropService (\\.\pipe\nekodrop), kept up for the app's lifetime.</summary>
public sealed class ServiceLink : IDisposable
{
    readonly CancellationTokenSource _cts = new();
    readonly object _gate = new();
    StreamWriter? _writer;

    /// <summary>Raised on the thread pool for every "state" event.</summary>
    public event Action<JsonObject>? State;
    public event Action<bool>? Connected;
    /// <summary>Answers to commands (e.g. wifi-connect) and other non-state events.</summary>
    public event Action<JsonObject>? Reply;
    public JsonObject? Last { get; private set; }

    public void Start() => _ = Task.Run(Loop);

    // GENERIC_WRITE includes FILE_CREATE_PIPE_INSTANCE. Request only the client
    // rights and READ_CONTROL so the service can reserve server instances for SYSTEM.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafePipeHandle CreateFileW(string name, PipeAccessRights access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);

    internal static NamedPipeClientStream Connect(string pipeName)
    {
        const uint openExisting = 3, overlapped = 0x40000000, identification = 0x10000, securityQos = 0x100000;
        var handle = CreateFileW(@"\\.\pipe\" + pipeName, PipeAccessRights.ReadWrite | PipeAccessRights.ReadPermissions |
            PipeAccessRights.Synchronize, 0, IntPtr.Zero, openExisting, overlapped | securityQos | identification, IntPtr.Zero);
        try
        {
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var pipe = new NamedPipeClientStream(PipeDirection.InOut, true, true, handle);
            try
            {
                var owner = (SecurityIdentifier?)pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
                if (!TrustedOwner(owner))
                    throw new UnauthorizedAccessException("Unexpected control pipe owner.");
                return pipe;
            }
            catch { pipe.Dispose(); throw; }
        }
        catch { handle.Dispose(); throw; }
    }

    internal static bool TrustedOwner(SecurityIdentifier? owner) =>
        owner?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true ||
        owner?.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) == true;

    async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = Connect("nekodrop");
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                lock (_gate) _writer = writer;
                try
                {
                    Connected?.Invoke(true);
                    while (!_cts.IsCancellationRequested)
                    {
                        var line = await reader.ReadLineAsync(_cts.Token);
                        if (line is null) break;
                        JsonObject? o;
                        try { o = JsonNode.Parse(line) as JsonObject; }
                        catch (JsonException) { continue; }
                        if (o is null) continue;
                        if ((string?)o["event"] == "state")
                        {
                            Last = o;
                            State?.Invoke(o);
                        }
                        else Reply?.Invoke(o);
                    }
                }
                finally { lock (_gate) _writer = null; }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { }
            Connected?.Invoke(false);
            try { await Task.Delay(2000, _cts.Token); } catch (OperationCanceledException) { break; }
        }
    }

    public void Send(JsonObject command)
    {
        lock (_gate)
        {
            try { _writer?.WriteLine(command.ToJsonString()); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    public void Wake(bool retry = false) => Send(new JsonObject { ["do"] = "wake", ["retry"] = retry });
    public void Touch() => Send(new JsonObject { ["do"] = "touch" });
    internal async Task<AdminResult> ApplySettings(params JsonObject[] commands)
    {
        var result = await AdminSettings.Submit(commands);
        if (result != AdminResult.Applied && result != AdminResult.CardMismatch)
            Reply?.Invoke(new JsonObject { ["event"] = "admin-settings", ["code"] = result.ToString() });
        return result;
    }
    public void SetMode(string mode) => _ = ApplySettings(new JsonObject { ["do"] = "mode", ["mode"] = mode });
    public void ForgetNetwork(string ssid) => _ = ApplySettings(new JsonObject { ["do"] = "wifi-forget", ["ssid"] = ssid });
    /// <summary>Asks for the card list and models (answered with a "cards" event).</summary>
    public void RequestCards() => Send(new JsonObject { ["do"] = "cards" });
    /// <summary>Runs `hardwareId` as `model`; "" and "" go back to automatic.</summary>
    internal Task<AdminResult> SetManualCard(string hardwareId, string model) =>
        ApplySettings(new JsonObject { ["do"] = "card-manual", ["hw"] = hardwareId, ["model"] = model });

    public void Dispose() => _cts.Cancel();
}
