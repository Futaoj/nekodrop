// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace NekoDrop;

internal static class SingleInstanceIpc
{
    const int MaxBytes = 64 * 1024;

    internal static async Task Listen(string name, Action<string[]> received, Action<string> log, CancellationToken ct)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(identity.User!,
            PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
        var active = new List<Task>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                active.RemoveAll(task => task.IsCompleted);
                if (active.Count >= 8) await Task.WhenAny(active).WaitAsync(ct);
                var pipe = NamedPipeServerStreamAcl.Create(name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                try { await pipe.WaitForConnectionAsync(ct); }
                catch { pipe.Dispose(); throw; }
                active.Add(Receive(pipe, received, log, ct));
            }
        }
        finally { await Task.WhenAll(active); }
    }

    static async Task Receive(NamedPipeServerStream pipe, Action<string[]> received, Action<string> log, CancellationToken ct)
    {
        using (pipe)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var args = await ReadArgs(pipe, timeout.Token);
                if (args is not null) received(args);
            }
            catch (OperationCanceledException) { }
            catch (IOException e) { log(e.Message); }
            catch (DecoderFallbackException) { }
        }
    }

    internal static async Task<string[]?> ReadArgs(Stream stream, CancellationToken ct)
    {
        var chunk = new byte[2048];
        using var bytes = new MemoryStream();
        while (true)
        {
            var n = await stream.ReadAsync(chunk.AsMemory(), ct);
            if (n == 0) return null;
            var end = Array.IndexOf(chunk, (byte)'\n', 0, n);
            var count = end < 0 ? n : end;
            if (bytes.Length + count > MaxBytes) return null;
            bytes.Write(chunk, 0, count);
            if (end < 0) continue;
            var line = new UTF8Encoding(false, true).GetString(bytes.GetBuffer(), 0, (int)bytes.Length).TrimEnd('\r');
            return line.Length == 0 ? [] : line.Split('\u001f');
        }
    }

    internal static string[] ReadSelection(string id)
    {
        if (!Guid.TryParseExact(id, "B", out var guid)) return [];
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var directory = Path.Combine(local, "nekodrop", "handoff");
        var path = Path.Combine(directory, guid.ToString("B") + ".txt");
        if (!MediaHelper.IsInsideFolder(path, local)) return [];
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.DeleteOnClose);
            if (file.Length > 8 * 1024 * 1024) return [];
            using var reader = new StreamReader(file, Encoding.Unicode);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
