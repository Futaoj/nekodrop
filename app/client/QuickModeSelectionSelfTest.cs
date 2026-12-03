// SPDX-License-Identifier: GPL-2.0-only
using System.Windows.Threading;

namespace NekoDrop;

internal static class QuickModeSelectionSelfTest
{
    internal static int Run()
    {
        var frame = new DispatcherFrame();
        var result = 0;
        Dispatcher.CurrentDispatcher.BeginInvoke(new Action(async () =>
        {
            try { await CheckRapidSelection(); await CheckDisconnect(); await CheckCombinedSettings(); }
            catch (Exception e) { Console.Error.WriteLine("FAIL " + e.Message); result = 1; }
            finally { frame.Continue = false; }
        }));
        Dispatcher.PushFrame(frame);
        return result;
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static async Task CheckRapidSelection()
    {
        var writes = new List<string>();
        int statusRequests = 0;
        var lastSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        QuickModeSelection selection = null!;
        selection = new(mode =>
        {
            writes.Add(mode);
            if (mode == "off") selection.Observe(mode); // Buffered snapshot arrives before the write completes.
            return Task.FromResult(true);
        }, () => { if (++statusRequests == 2) lastSent.SetResult(); });
        selection.Changed += () => { if (selection.Requested == null) confirmed.TrySetResult(); };

        selection.Select("off");
        Check(selection.Requested == "off" && statusRequests == 1, "A pre-write snapshot confirmed the selection.");
        selection.Select("ondemand");
        selection.Select("concurrent");
        Check(selection.Requested == "concurrent" && writes.SequenceEqual(["off"]),
              "Rapid edits must show the last choice while the first acknowledgement is pending.");

        selection.Observe("off");
        await lastSent.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(writes.SequenceEqual(["off", "concurrent"]), "An intermediate edit was sent.");
        selection.Observe("concurrent");
        await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(selection.Requested == null && selection.ErrorKey == null, "The last choice was not confirmed.");
    }

    static async Task CheckDisconnect()
    {
        var write = new TaskCompletionSource<bool>();
        var writes = new List<string>();
        int statusRequests = 0;
        var selection = new QuickModeSelection(mode => { writes.Add(mode); return write.Task; }, () => ++statusRequests);
        selection.Select("off");
        selection.Select("ondemand");
        selection.Disconnected();
        selection.Observe("concurrent"); // First snapshot on the new connection.
        write.SetResult(true); // Late completion on the old connection.
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(selection.Requested == null && selection.ErrorKey == "mode.notSent" &&
              writes.SequenceEqual(["off"]) && statusRequests == 0, "A disconnected edit was kept or replayed.");

        selection.Select("concurrent");
        Check(writes.SequenceEqual(["off", "concurrent"]) && statusRequests == 1 && selection.ErrorKey == null,
              "A new selection after reconnect was not sent.");
        selection.Observe("concurrent");
    }

    static async Task CheckCombinedSettings()
    {
        var written = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int modeWrites = 0;
        var selection = new QuickModeSelection(_ => { modeWrites++; return Task.FromResult(true); }, () => ready.TrySetResult());
        selection.Changed += () => { if (selection.Requested == null) confirmed.TrySetResult(); };

        selection.Select("concurrent", written.Task);
        Check(selection.Requested == "concurrent" && modeWrites == 0 && !ready.Task.IsCompleted,
              "A combined settings edit must show the requested mode without a second pipe command.");
        written.SetResult(true);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        selection.Observe("concurrent");
        await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Check(selection.ErrorKey == null && modeWrites == 0, "The combined mode write was not confirmed.");
    }
}
