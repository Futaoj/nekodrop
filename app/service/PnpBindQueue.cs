// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop.Service;

internal sealed class PnpBindQueue(Func<string, string, bool> bind)
{
    readonly object _lock = new();
    Task _tail = Task.CompletedTask;
    Task<bool>? _lastCall;
    string _hardwareId = "", _inf = "";

    public Task WhenIdle() { lock (_lock) return _tail; }

    public Task<bool> Enqueue(string hardwareId, string inf)
    {
        lock (_lock)
        {
            if (_lastCall is { IsCompleted: false } && _hardwareId.Equals(hardwareId, StringComparison.OrdinalIgnoreCase)
                && _inf.Equals(inf, StringComparison.OrdinalIgnoreCase)) return _lastCall;
            _hardwareId = hardwareId;
            _inf = inf;
            var call = _lastCall = _tail.ContinueWith(_ => bind(hardwareId, inf), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            _tail = call.ContinueWith(t =>
            {
                if (t.Exception is { } error)
                    System.Diagnostics.Trace.TraceError("Binding {0} failed: {1}", Path.GetFileName(inf), error.GetBaseException().Message);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return call;
        }
    }
}
