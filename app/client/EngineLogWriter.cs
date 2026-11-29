// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Threading.Channels;

namespace NekoDrop;

internal sealed class EngineLogWriter
{
    readonly Channel<string> _lines = Channel.CreateBounded<string>(new BoundedChannelOptions(1024)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.DropOldest,
    });
    readonly Task _worker;

    internal EngineLogWriter() => _worker = Task.Run(Write);
    internal void Append(string line) => _lines.Writer.TryWrite(DateTime.Now.ToString("HH:mm:ss.fff ") + line);
    internal void Close()
    {
        _lines.Writer.TryComplete();
        _worker.Wait(TimeSpan.FromSeconds(2));
    }

    async Task Write()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nekodrop");
        var path = Path.Combine(dir, "engine.log");
        StreamWriter? writer = null;
        try
        {
            while (await _lines.Reader.WaitToReadAsync())
            {
                while (_lines.Reader.TryRead(out var line))
                {
                    try
                    {
                        if (writer?.BaseStream.Length > 1024 * 1024)
                        {
                            writer.Dispose();
                            writer = null;
                            File.Move(path, path + ".old", true);
                        }
                        if (writer is null)
                        {
                            Directory.CreateDirectory(dir);
                            writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write,
                                FileShare.ReadWrite | FileShare.Delete));
                        }
                        writer.WriteLine(line);
                    }
                    catch (IOException) { writer?.Dispose(); writer = null; }
                    catch (UnauthorizedAccessException) { writer?.Dispose(); writer = null; }
                }
                writer?.Flush();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { writer?.Dispose(); }
    }
}
