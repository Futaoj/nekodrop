// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using YamlDotNet.RepresentationModel;

namespace NekoDrop.FlClashLink;

sealed record ProxyEndpoint(string CorePath, string? Pipe, int Port = 0, string? Secret = null)
{
    internal Controller Connect() => Pipe is null ? new(Port, CorePath, Secret!) : new(Pipe, CorePath);
}

static class ProxyDiscovery
{
    static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    const string LocalPipe = @"\\.\pipe\";
    // Generated profiles can include many proxy entries. Cache only the controller
    // fields and re-read when the profile is replaced.
    readonly record struct EndpointConfig(string? Pipe, int Port, string? Secret);
    static readonly Dictionary<string, (DateTime Stamp, long Length, EndpointConfig Config)> Profiles =
        new(StringComparer.OrdinalIgnoreCase);

    internal static ProxyEndpoint? Verge() => DiscoverVerge(Path.Combine(Roaming,
        "io.github.clash-verge-rev.clash-verge-rev", "clash-verge.yaml"));

    internal static ProxyEndpoint? DiscoverVerge(string profile)
    {
        var endpoint = Read(profile);
        if (endpoint is null) return null;
        string? pipe = endpoint.Value.Pipe;
        ProxyEndpoint? tcp = null;
        foreach (var name in new[] { "verge-mihomo", "verge-mihomo-alpha" })
        {
            if (!IsRunning(name)) continue;
            // In service mode the core runs as SYSTEM, so a standard user can neither read its
            // image nor, on some installs, see the file under C:\ProgramData\clash-verge-service
            // (#301). The pipe branch can still use the path derived from the registered service:
            // Controller.TrustedCore checks the pipe server's PID against the service helper.
            string? running = FindProcess(name);
            string? derived = running ?? VergeServiceCore(name);
            if (derived is null) continue;
            if (pipe is not null && pipe.StartsWith("verge-mihomo", StringComparison.OrdinalIgnoreCase))
            {
                // Service mode may use its production pipe instead of the sidecar
                // pipe written to the GUI's generated profile.
                var production = pipe.Replace("-sidecar-release-", "-production-", StringComparison.Ordinal)
                                     .Replace("-sidecar-alpha-", "-production-", StringComparison.Ordinal);
                if (production != pipe && PipeReady(production)) return new(derived, production);
                if (PipeReady(pipe)) return new(derived, pipe);
            }
            string? executable = running ?? (File.Exists(derived) ? derived : null);
            if (executable is not null && endpoint.Value.Port != 0)
                tcp ??= new(executable, null, endpoint.Value.Port, endpoint.Value.Secret);
        }
        return tcp;
    }

    internal static ProxyEndpoint? Standalone()
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                string name = process.ProcessName;
                if (!(name.Equals("mihomo", StringComparison.OrdinalIgnoreCase) ||
                      name.StartsWith("mihomo-windows-", StringComparison.OrdinalIgnoreCase) ||
                      name.Equals("clash", StringComparison.OrdinalIgnoreCase) ||
                      name.StartsWith("clash-win", StringComparison.OrdinalIgnoreCase) ||
                      name.Equals("clash-meta", StringComparison.OrdinalIgnoreCase))) continue;
                string? executable = Image(process);
                if (executable is null) continue;
                DateTime started = default;
                try { started = process.StartTime; } catch (Exception) { }
                foreach (var config in StandaloneProfiles(process.Id, started, executable))
                {
                    var endpoint = Read(config);
                    if (endpoint is not { } current) continue;
                    if (current.Pipe is { } pipe && PipeReady(pipe)) return new(executable, pipe);
                    if (current.Port != 0 && System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties()
                        .GetActiveTcpListeners().Any(e => e.Port == current.Port && System.Net.IPAddress.IsLoopback(e.Address)))
                        return new(executable, null, current.Port, current.Secret);
                }
            }
        }
        return null;
    }

    static readonly Dictionary<int, (DateTime Started, string[] Args)> CommandLineCache = [];

    static IEnumerable<string> StandaloneProfiles(int pid, DateTime started, string executable)
    {
        var args = CommandLine(pid, started);
        string? directory = Argument(args, "-d");
        string? file = Argument(args, "-f");
        if (LocalPath(file))
        {
            yield return file!;
            yield break;
        }
        if (LocalPath(directory))
        {
            yield return Path.Combine(directory!, "config.yaml");
            yield break;
        }
        yield return Path.Combine(Path.GetDirectoryName(executable)!, "config.yaml");
        yield return Path.Combine(Home, ".config", "mihomo", "config.yaml");
        yield return Path.Combine(Home, ".config", "clash", "config.yaml");
        yield return Path.Combine(Roaming, "clash", "config.yaml");
    }

    static bool LocalPath(string? path) => !string.IsNullOrEmpty(path) &&
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\");

    static string? Argument(string[] args, string flag)
    {
        for (int i = 1; i < args.Length; ++i)
        {
            if (args[i] == flag && i + 1 < args.Length) return args[i + 1];
            if (args[i].StartsWith(flag + "=", StringComparison.Ordinal)) return args[i][(flag.Length + 1)..];
        }
        return null;
    }

    static string[] CommandLine(int pid, DateTime started)
    {
        lock (CommandLineCache)
        {
            if (started != default && CommandLineCache.TryGetValue(pid, out var hit) && hit.Started == started)
                return hit.Args;
            if (CommandLineCache.Count > 64) CommandLineCache.Clear();
        }
        string[] parsedArgs = [];
        using var search = new ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
        search.Options.Timeout = TimeSpan.FromSeconds(1);
        using var records = search.Get();
        foreach (ManagementObject record in records)
        {
            using (record)
            {
                if (record["CommandLine"] is not string command) continue;
                IntPtr argv = CommandLineToArgvW(command, out int count);
                if (argv == IntPtr.Zero) break;
                try
                {
                    var args = new string[count];
                    for (int i = 0; i < count; ++i)
                        args[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
                    parsedArgs = args;
                    break;
                }
                finally { LocalFree(argv); }
            }
        }
        if (started != default)
            lock (CommandLineCache) CommandLineCache[pid] = (started, parsedArgs);
        return parsedArgs;
    }

    static EndpointConfig? Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is 0 or > 8_000_000) return null;
        lock (Profiles)
        {
            if (Profiles.TryGetValue(path, out var cached) &&
                cached.Stamp == file.LastWriteTimeUtc && cached.Length == file.Length) return cached.Config;
            using var input = new StreamReader(file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var yaml = new YamlStream();
            yaml.Load(input);
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root) return null;
            string? Text(string name) => root.Children.TryGetValue(new YamlScalarNode(name), out var node)
                ? (node as YamlScalarNode)?.Value : null;
            string? rawPipe = Text("external-controller-pipe");
            string? pipe = rawPipe?.StartsWith(LocalPipe, StringComparison.OrdinalIgnoreCase) == true
                ? rawPipe[LocalPipe.Length..] : null;
            if (pipe?.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')) == true)
                pipe = null;
            string? secret = Text("secret");
            bool validSecret = string.IsNullOrEmpty(secret) || !secret.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));
            var rawAddress = (Text("external-controller") ?? "").Trim();
            int colon = rawAddress.LastIndexOf(':');
            string host = colon >= 0 ? rawAddress[..colon].Trim() : "";
            int port = colon >= 0 && host is "" or "127.0.0.1" or "localhost" or "0.0.0.0" &&
                       int.TryParse(rawAddress[(colon + 1)..], out int parsed) && parsed is >= 1 and <= 65535 &&
                       validSecret
                       ? parsed : 0;
            var result = new EndpointConfig(pipe, port, port != 0 ? (secret ?? "") : null);
            Profiles[path] = (file.LastWriteTimeUtc, file.Length, result);
            return result;
        }
    }

    static string? FindProcess(string name)
    {
        string? path = null;
        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process) path ??= Image(process);
        }
        return path;
    }

    static bool IsRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        foreach (var process in processes) process.Dispose();
        return processes.Length != 0;
    }

    static string? Image(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    static string? VergeServiceCore(string name)
    {
        if (Controller.HelperImage("clash_verge_service") is not { } helper) return null;
        string install = Path.GetDirectoryName(helper)!;
        if (Path.GetFileName(install).Equals("resources", StringComparison.OrdinalIgnoreCase))
            install = Path.GetDirectoryName(install)!;
        return Path.Combine(install, name + ".exe");
    }

    static bool PipeReady(string name) => name.Length is > 0 and < 256 && WaitNamedPipeW(LocalPipe + name, 1);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool WaitNamedPipeW(string name, uint timeout);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr memory);
}
