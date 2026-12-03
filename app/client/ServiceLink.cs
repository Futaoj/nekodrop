// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace NekoDrop;

/// <summary>The connection to NekoDropService (\\.\pipe\nekodrop), kept up for the app's lifetime.</summary>
public sealed class ServiceLink : IDisposable
{
    readonly CancellationTokenSource _cts = new();
    readonly object _sendGate = new();
    readonly SemaphoreSlim _reconnectNow = new(0, 1);
    sealed record Command(string Line, TaskCompletionSource<bool>? Written);
    static readonly Command ClientOpen = new("""{"do":"client-open"}""", null);
    static readonly Command ClientQuit = new("""{"do":"client-quit"}""", null);
    ChannelWriter<Command>? _outbox;
    int _started;
    volatile TaskCompletionSource<bool>? _quitAck;

    /// <summary>Raised on the thread pool for every "state" event.</summary>
    public event Action<JsonObject>? State;
    public event Action<bool>? Connected;
    /// <summary>Answers to commands (e.g. wifi-connect) and other non-state events.</summary>
    public event Action<JsonObject>? Reply;
    volatile JsonObject? _last;
    volatile JsonObject? _currentState;
    public JsonObject? Last => _last;
    /// <summary>The latest state from the current pipe, cleared when it disconnects.</summary>
    public JsonObject? CurrentState => _currentState;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0) _ = Task.Run(Loop);
    }

    async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", "nekodrop", PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(3000, _cts.Token);
                using var session = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                var queue = Channel.CreateBounded<Command>(new BoundedChannelOptions(64) { SingleReader = true });
                var sender = WriteCommands(pipe, queue, session.Token);
                lock (_sendGate)
                {
                    _outbox = queue.Writer;
                    // This marker must precede wakes and mode changes queued by startup.
                    queue.Writer.TryWrite(_quitAck is null ? ClientOpen : ClientQuit);
                }
                try
                {
                    Connected?.Invoke(true);
                    while (await reader.ReadLineAsync(session.Token) is string line)
                    {
                        if (JsonNode.Parse(line) is not JsonObject o) continue;
                        if ((string?)o["event"] == "state")
                        {
                            lock (_sendGate) _last = _currentState = o;
                            State?.Invoke(o);
                        }
                        else if ((string?)o["event"] == "client-quit") _quitAck?.TrySetResult(true);
                        else Reply?.Invoke(o);
                    }
                }
                finally
                {
                    lock (_sendGate)
                    {
                        _outbox = null;
                        _currentState = null;
                    }
                    queue.Writer.TryComplete();
                    session.Cancel();
                    await sender;
                }
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { break; }
            catch (Exception) { }
            Connected?.Invoke(false);
            try { await _reconnectNow.WaitAsync(2000, _cts.Token); } catch (OperationCanceledException) { break; }
        }
    }

    static async Task WriteCommands(NamedPipeClientStream pipe, Channel<Command> queue, CancellationToken token)
    {
        Command? current = null;
        try
        {
            await foreach (var command in queue.Reader.ReadAllAsync(token))
            {
                current = command;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var bytes = Encoding.UTF8.GetBytes(command.Line + "\n");
                await pipe.WriteAsync(bytes.AsMemory(), timeout.Token);
                command.Written?.TrySetResult(true);
                current = null;
            }
        }
        catch (IOException) { }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            queue.Writer.TryComplete();
            current?.Written?.TrySetResult(false);
            while (queue.Reader.TryRead(out var pending)) pending.Written?.TrySetResult(false);
            // A timed-out write can leave a partial JSON line. Reconnect with a fresh
            // queue and interrupt the read on this connection as well.
            pipe.Dispose();
        }
    }

    bool TrySend(JsonObject command, TaskCompletionSource<bool>? written = null)
    {
        lock (_sendGate)
        {
            return !_cts.IsCancellationRequested && _quitAck is null && _outbox is { } writer &&
                   writer.TryWrite(new Command(command.ToJsonString(), written));
        }
    }

    /// <summary>
    /// Requests the service to queue hand-back of the radio. Older services simply
    /// ignore this command, so the caller always gets a bounded result.
    /// </summary>
    public async Task<bool> QuitAsync()
    {
        TaskCompletionSource<bool> ack;
        ChannelWriter<Command>? writer = null;
        lock (_sendGate)
        {
            if (_quitAck is null)
            {
                _quitAck = new(TaskCreationOptions.RunContinuationsAsynchronously);
                writer = _outbox;
                _reconnectNow.Release();
            }
            ack = _quitAck;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            if (writer is not null)
            {
                try { await writer.WriteAsync(ClientQuit, timeout.Token); }
                catch (ChannelClosedException) { /* The next pipe sends Quit first. */ }
            }
            return await ack.Task.WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) { return false; }
    }

    public void Send(JsonObject command) => TrySend(command);

    public void Wake(bool retry = false, bool fromBle = false) =>
        Send(new JsonObject { ["do"] = "wake", ["retry"] = retry, ["fromBle"] = fromBle });
    public void Touch() => Send(new JsonObject { ["do"] = "touch" });
    public void TransferDone() => Send(new JsonObject { ["do"] = "transfer-done" });
    public void RequestStatus() => Send(new JsonObject { ["do"] = "status" });
    /// <summary>True once the complete mode command was written to the current pipe.</summary>
    public Task<bool> SetModeAsync(string mode) => WriteCommandAsync(new JsonObject { ["do"] = "mode", ["mode"] = mode });
    public void SetPanelVisible(bool visible) => Send(new JsonObject { ["do"] = "panel-visible", ["on"] = visible });

    Task<bool> WriteCommandAsync(JsonObject command)
    {
        var written = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        return TrySend(command, written) ? written.Task : Task.FromResult(false);
    }

    internal Task<bool> SetRadioSettingsAsync(JsonObject changes, string? mode)
    {
        lock (_sendGate)
        {
            // Capability belongs to this pipe. The saved snapshot can describe a different
            // service while the first state from a new connection is still pending.
            if (_currentState is not { } state) return Task.FromResult(false);
            if ((bool?)state["radioSettingsBatch"] == true)
            {
                var command = (JsonObject)changes.DeepClone();
                command["do"] = "radio-settings";
                if (mode is not null) command["mode"] = mode;
                return WriteCommandAsync(command);
            }

            // Older installed services only understand the original single-setting commands.
            List<Task<bool>> writes = [];
            if (mode is not null) writes.Add(SetModeAsync(mode));
            foreach (var (name, value) in changes)
            {
                var (command, field) = name switch
                {
                    "fastUnlock" => ("fast-unlock", "on"),
                    "coexPlan" => ("coex-plan", "on"),
                    "pinChannel" => ("pin-channel", "channel"),
                    "highThroughput" => ("high-throughput", "on"),
                    "dataPlaneAccel" => ("data-plane-accel", "on"),
                    "stationWifi6" => ("station-wifi6", "on"),
                    "keepWindowsMac" => ("keep-windows-mac", "on"),
                    "quickReleaseOnDemand" => ("quick-release-ondemand", "on"),
                    "idleSeconds" => ("idle-seconds", "seconds"),
                    _ => throw new ArgumentException($"Unknown radio setting {name}", nameof(changes))
                };
                writes.Add(WriteCommandAsync(new JsonObject { ["do"] = command, [field] = value?.DeepClone() }));
            }
            return AllWrittenAsync(writes);
        }
    }

    static async Task<bool> AllWrittenAsync(List<Task<bool>> writes) =>
        (await Task.WhenAll(writes).ConfigureAwait(false)).All(written => written);

    /// <summary>Asks for the card list and models (answered with a "cards" event).</summary>
    public void RequestCards() => Send(new JsonObject { ["do"] = "cards" });
    /// <summary>Runs `hardwareId` as `model`; "" and "" go back to automatic.</summary>
    public void SetManualCard(string hardwareId, string model) =>
        Send(new JsonObject { ["do"] = "card-manual", ["hw"] = hardwareId, ["model"] = model });

    public void Dispose() => _cts.Cancel();
}
