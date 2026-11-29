// SPDX-License-Identifier: GPL-2.0-only
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Channels;
using System.Text.Json.Nodes;

namespace NekoDrop.Service;

/// <summary>
/// \\.\pipe\nekodrop: one JSON object a line in each direction. Commands:
/// {"do":"status"}, {"do":"mode","mode":"concurrent|ondemand|off"},
/// {"do":"wake"}, {"do":"touch"}, {"do":"stop"}. Events: "state", "log".
/// Interactive users and SYSTEM may connect; nothing from the network can.
/// </summary>
public sealed class ControlPipe(Supervisor sup)
{
    const string Name = "nekodrop";
    const int MaxClients = 8;
    readonly HashSet<Client> _clients = [];

    public async Task Run(CancellationToken ct)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pipes = new List<NamedPipeServerStream>();
        sup.Changed += Broadcast;
        sup.Log += BroadcastLog;
        try
        {
            // Keep every instance open across disconnects, including the first.
            // The pipe name remains ours even when the last client leaves.
            for (int i = 0; i < MaxClients; i++) pipes.Add(Create(i == 0));
            await Task.WhenAll(pipes.Select(p => Listen(p, stopping.Token)));
        }
        finally
        {
            sup.Changed -= Broadcast;
            sup.Log -= BroadcastLog;
            stopping.Cancel();
            foreach (var pipe in pipes) pipe.Dispose();
        }
    }

    async Task Listen(NamedPipeServerStream pipe, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool accepted = false;
            try
            {
                await pipe.WaitForConnectionAsync(ct);
                accepted = true;
                await Serve(pipe, ct);
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            finally { if (accepted) pipe.Disconnect(); }
        }
    }

    internal static PipeSecurity Security()
    {
        var security = new PipeSecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.ReadWrite | PipeAccessRights.ReadPermissions, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }

    static NamedPipeServerStream Create(bool first) =>
        NamedPipeServerStreamAcl.Create(Name, PipeDirection.InOut, MaxClients,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | (first ? PipeOptions.FirstPipeInstance : 0), 4096, 4096, Security());

    async Task Serve(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var client = new Client(pipe, closed);
        var reader = new PipeLines(pipe);
        var sending = client.WriteLoop();
        lock (_clients) _clients.Add(client);
        try
        {
            client.Send(sup.Snapshot());
            while (!closed.IsCancellationRequested)
            {
                var line = await reader.ReadAsync(closed.Token);
                if (line is null) break;
                JsonObject? cmd;
                try { cmd = JsonNode.Parse(line) as JsonObject; }
                catch (System.Text.Json.JsonException) { continue; }
                string? action = (string?)cmd?["do"];
                if (NeedsAdmin(action) && !IsAdministrator(pipe))
                {
                    client.Send(new JsonObject { ["event"] = action, ["error"] = "Administrator approval is required", ["code"] = "admin-required" });
                    continue;
                }
                switch (action)
                {
                    case "status": client.Send(Status(sup.Snapshot(), cmd)); break;
                    case "wake": sup.Wake(retry: (bool?)cmd?["retry"] == true); break;
                    case "touch": sup.Touch(); break;
                    case "stop": sup.Stop("asked by the client", giveBack: true); break;
                    case "mode":
                        if (Enum.TryParse<NetMode>((string?)cmd?["mode"], true, out var m) && Enum.IsDefined(m)) sup.SetMode(m);
                        break;
                    case "fast-unlock": sup.SetFastUnlock((bool?)cmd?["on"] ?? false); break;
                    case "coex-plan": sup.SetCoexPlan((bool?)cmd?["on"] ?? false); break;
                    case "high-throughput": sup.SetHighThroughput((bool?)cmd?["on"] ?? false); break;
                    case "e138-indoor-cn": sup.SetE138IndoorCn((bool?)cmd?["on"] == true); break;
                    case "cards":
                    {
                        // For the manual choice: the PCI network controllers and the models a card can be run as.
                        var candidates = new JsonArray();
                        foreach (var c in Card.Candidates())
                            candidates.Add(new JsonObject { ["hw"] = c.HardwareId, ["name"] = c.Name, ["recognized"] = c.Recognized });
                        var models = new JsonArray();
                        foreach (var model in CardCatalog.ManualModels)
                            models.Add(new JsonObject { ["key"] = model.Key, ["name"] = model.Name, ["vendor"] = model.VendorId });
                        client.Send(new JsonObject { ["event"] = "cards", ["candidates"] = candidates, ["models"] = models });
                        break;
                    }
                    case "card-manual":
                    {
                        var why = sup.SetManualCard((string?)cmd?["hw"] ?? "", (string?)cmd?["model"] ?? "");
                        client.Send(new JsonObject { ["event"] = "card-manual", ["error"] = why });
                        break;
                    }
                    case "wifi-scan": sup.WifiScan((string?)cmd?["ssid"]); break;
                    case "wifi-connect":
                    {
                        var why = sup.WifiConnect((string?)cmd?["ssid"] ?? "", (string?)cmd?["password"],
                                                  (bool?)cmd?["auto"], (bool?)cmd?["hidden"] ?? false);
                        client.Send(new JsonObject { ["event"] = "wifi-connect", ["ssid"] = (string?)cmd?["ssid"], ["error"] = why });
                        break;
                    }
                    case "wifi-disconnect": sup.WifiDisconnect(); break;
                    case "wifi-forget": sup.WifiForget((string?)cmd?["ssid"] ?? ""); break;
                    case "wifi-auto": sup.WifiAuto((string?)cmd?["ssid"] ?? "", (bool?)cmd?["on"] ?? true); break;
                }
            }
        }
        catch (IOException) { }
        catch (OperationCanceledException) { }
        catch (InvalidDataException) { }
        catch (InvalidOperationException) { }
        catch (FormatException) { }
        finally
        {
            lock (_clients) _clients.Remove(client);
            closed.Cancel();
            await sending;
        }
    }

    internal static JsonObject Status(JsonObject snapshot, JsonObject? command)
    {
        if (command?["token"] is JsonValue value && value.TryGetValue<string>(out var token)
            && token.Length == 32 && Guid.TryParseExact(token, "N", out _))
            snapshot["token"] = token;
        return snapshot;
    }

    internal static bool NeedsAdmin(string? action) => action is "mode" or "card-manual" or "wifi-forget"
        or "fast-unlock" or "coex-plan" or "high-throughput" or "e138-indoor-cn";

    internal static bool IsAdministrator(NamedPipeServerStream pipe)
    {
        bool admin = false;
        try
        {
            pipe.RunAsClient(() =>
            {
                using var identity = WindowsIdentity.GetCurrent(true);
                admin = identity is not null && new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            });
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        return admin;
    }

    sealed class Client(NamedPipeServerStream pipe, CancellationTokenSource closed)
    {
        readonly Channel<string> _out = Channel.CreateBounded<string>(new BoundedChannelOptions(64) { SingleReader = true });

        public void Send(JsonObject value) => Send(value.ToJsonString());
        public void Send(string line)
        {
            if (!_out.Writer.TryWrite(line)) closed.Cancel();
        }

        public async Task WriteLoop()
        {
            try
            {
                await foreach (string line in _out.Reader.ReadAllAsync(closed.Token))
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), timeout.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            finally { closed.Cancel(); }
        }
    }

    void BroadcastLog(string line) => Broadcast(new JsonObject { ["event"] = "log", ["line"] = line });
    void Broadcast(JsonObject value)
    {
        var line = value.ToJsonString();
        lock (_clients) foreach (var client in _clients) client.Send(line);
    }
}

internal sealed class PipeLines(Stream stream)
{
    internal const int Limit = 8192;
    readonly byte[] _buffer = new byte[Limit + 1];
    int _start, _end;

    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        while (true)
        {
            int newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            if (newline >= 0)
            {
                int count = newline - _start;
                if (count > 0 && _buffer[newline - 1] == '\r') count--;
                var line = Encoding.UTF8.GetString(_buffer, _start, count);
                _start = newline + 1;
                return line;
            }
            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }
            if (_end > Limit) throw new InvalidDataException("Control message exceeds 8 KiB");
            int n = await stream.ReadAsync(_buffer.AsMemory(_end), ct);
            if (n == 0)
            {
                if (_end == 0) return null;
                var line = Encoding.UTF8.GetString(_buffer, 0, _end);
                _end = 0;
                return line;
            }
            _end += n;
        }
    }
}
