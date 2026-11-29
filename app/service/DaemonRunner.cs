// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;

namespace NekoDrop.Service;

internal sealed class DaemonRunner(Action<string> say)
{
    volatile Process? _radio, _awdld;
    readonly object _inputLock = new();
    public Process StartRadio(string exe, IEnumerable<string> args, Action<string> onLine) =>
        _radio = Spawn(exe, args, onLine);

    public Process StartAwdl(string exe, IEnumerable<string> args, Action<string> onLine, bool e138DiscoveryWindow) =>
        _awdld = Spawn(exe, args, onLine, e138DiscoveryWindow);

    public bool RadioDown => HasExited(_radio);
    public bool AwdlDown => HasExited(_awdld);
    public string? StopFile { get; set; }

    static Process Spawn(string exe, IEnumerable<string> args, Action<string> onLine, bool e138DiscoveryWindow = false)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        if (e138DiscoveryWindow) psi.Environment["NEKODROP_MT7925_DISCOVERY_WINDOW"] = "1";
        foreach (var a in args) psi.ArgumentList.Add(a);
        var p = Process.Start(psi) ?? throw new InvalidOperationException("cannot start " + exe);
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        p.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        try
        {
            p.BeginErrorReadLine();
            p.BeginOutputReadLine();
            return p;
        }
        catch
        {
            try { if (!p.HasExited) { p.Kill(entireProcessTree: true); p.WaitForExit(); } }
            finally { p.Dispose(); }
            throw;
        }
    }

    public void Stop(RadioBackendKind backend)
    {
        foreach (var p in new[] { _awdld, _radio })
        {
            try
            {
                if (p is { HasExited: false })
                {
                    // MT7921/MT7922 must finish MtkDevice::close() -> dma_disable(true) +
                    // wfsys_reset() BEFORE the process exits and frees its AWE physical pages,
                    // otherwise live WFDMA or stale firmware state can corrupt memory or wedge
                    // the vendor driver on reboot (#54, #72).
                    if (ReferenceEquals(p, _radio) && backend == RadioBackendKind.MtkRadio)
                    {
                        try
                        {
                            lock (_inputLock)
                            {
                                p.StandardInput.WriteLine("quit");
                                p.StandardInput.Flush();
                                p.StandardInput.Close();
                            }
                        }
                        catch (Exception) { }
                        if (p.WaitForExit(6000)) continue;
                        say("WARNING: mtkradio did not exit within 6 s after quit; forcing termination");
                    }
                    if (ReferenceEquals(p, _radio) && StopFile is { } stopFile)
                    {
                        try
                        {
                            File.WriteAllText(stopFile, "");
                            if (p.WaitForExit(15000)) continue;
                            say("MT7925 did not finish STOP within 15 s; closing the process before driver recovery");
                        }
                        catch (IOException e) { say("requesting MT7925 STOP: " + e.Message); }
                        catch (UnauthorizedAccessException e) { say("requesting MT7925 STOP: " + e.Message); }
                    }
                    p.Kill(entireProcessTree: true);
                    if (!p.WaitForExit(5000)) throw new TimeoutException("The radio process tree did not exit");
                }
            }
            catch (InvalidOperationException) when (HasExited(p)) { }
            finally
            {
                if (p is not null && HasExited(p))
                {
                    if (ReferenceEquals(p, _awdld)) _awdld = null;
                    if (ReferenceEquals(p, _radio)) _radio = null;
                    try { p.CancelOutputRead(); } catch (InvalidOperationException) { }
                    try { p.CancelErrorRead(); } catch (InvalidOperationException) { }
                    p.Dispose();
                }
            }
        }
        if (StopFile is { } path)
        {
            try { File.Delete(path); } catch (IOException e) { say("removing the MT7925 stop file: " + e.Message); }
            StopFile = null;
        }
    }

    public static bool HasExited(Process? p)
    {
        try { return p is null || p.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    public void Send(string line)
    {
        try
        {
            lock (_inputLock) if (_radio is { HasExited: false } r)
            {
                r.StandardInput.WriteLine(line);
                r.StandardInput.Flush();
            }
        }
        catch (Exception) { }
    }

}
