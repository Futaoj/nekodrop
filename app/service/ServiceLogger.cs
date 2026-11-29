// SPDX-License-Identifier: GPL-2.0-only
using System.Threading.Channels;

namespace NekoDrop.Service;

internal sealed class ServiceLogger : IDisposable
{
    const long Limit = 8 * 1024 * 1024;
    readonly Channel<string> _lines = Channel.CreateBounded<string>(new BoundedChannelOptions(2048)
        { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    readonly Task _worker;

    public ServiceLogger() => _worker = Task.Run(Run);

    public void Write(string line) => _lines.Writer.TryWrite($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}");

    async Task Run()
    {
        var path = Path.Combine(ServiceConfig.Folder, "service.log");
        StreamWriter? writer = null;
        try
        {
            while (await _lines.Reader.WaitToReadAsync())
            {
                try
                {
                    if (writer is null)
                    {
                        ServiceConfig.EnsureSecureDirectory();
                        ServiceConfig.RejectReparsePoint(path);
                        writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read));
                    }
                    while (_lines.Reader.TryRead(out var line))
                    {
                        await writer.WriteLineAsync(line);
                        if (writer.BaseStream.Position >= Limit) break;
                    }
                    await writer.FlushAsync();
                    if (writer.BaseStream.Position >= Limit)
                    {
                        await writer.DisposeAsync();
                        writer = null;
                        ServiceConfig.RejectReparsePoint(path + ".1");
                        File.Move(path, path + ".1", true);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    try { writer?.Dispose(); } catch (IOException) { }
                    writer = null;
                    while (_lines.Reader.TryRead(out _)) { }
                    await Task.Delay(250);
                }
            }
        }
        finally { if (writer is not null) await writer.DisposeAsync(); }
    }

    public void Dispose()
    {
        _lines.Writer.TryComplete();
        _worker.GetAwaiter().GetResult();
    }
}
