// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace NekoDrop;

internal static class XiaomiLyraDiagnostics
{
    internal static int LoginWindow()
    {
        try
        {
            var app = new App();
            L.Use(app.Settings.Language);
            app.ApplyTheme();
            var window = new XiaomiLyraLoginWindow();
            window.ShowDialog();
            return window.Account is null ? 2 : 0;
        }
        catch (Exception error)
        {
            XiaomiLyraLog.Write(error.ToString());
            return 1;
        }
    }

    internal static int SendNative(IEnumerable<string> paths)
    {
        return SendNativeAsync(paths).GetAwaiter().GetResult();
    }

    internal static int SendEngine(string[] arguments)
    {
        return SendEngineAsync(arguments).GetAwaiter().GetResult();
    }

    static async Task<int> SendEngineAsync(string[] arguments)
    {
        using var engine = new XiaomiLyraShareEngine();
        var completed = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Log += line => Console.WriteLine(line);
        engine.Event += value =>
        {
            Console.WriteLine(value.ToJsonString());
            if ((string?)value["event"] == "send" &&
                (string?)value["state"] is "sent" or "failed" or "cancelled")
                completed.TrySetResult((string?)value["state"] ?? "failed");
        };
        var settings = Settings.Load();
        settings.XiaomiShareOn = true;
        engine.Apply(settings);
        engine.Look(true);
        engine.SendFiles(
            "probe-" + Guid.NewGuid().ToString("N")[..12],
            arguments[0], [arguments[1]]);
        var state = await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
        return state == "sent" ? 0 : 2;
    }

    internal static int Probe(string[] arguments)
    {
        return ProbeAsync(arguments).GetAwaiter().GetResult();
    }

    static async Task<int> ProbeAsync(string[] arguments)
    {
        try
        {
            var endpoint = new XiaomiLyraEndpoint(
                arguments[0],
                int.Parse(arguments[1], System.Globalization.CultureInfo.InvariantCulture),
                arguments[2],
                byte.Parse(arguments[3], System.Globalization.CultureInfo.InvariantCulture),
                "");
            var account = XiaomiLyraAccountManager.TryLoad()
                ?? throw new InvalidOperationException("Xiaomi account is not signed in");
            await using var client = await XiaomiLyraClient.ConnectAsync(
                account, endpoint, Environment.MachineName,
                line => XiaomiLyraLog.Write(line));
            XiaomiLyraLog.Write(
                $"probe: connected to {endpoint.Name} {endpoint.Ip}:{endpoint.Port}");
            return 0;
        }
        catch (Exception error)
        {
            XiaomiLyraLog.Write("probe failed: " + error);
            return 1;
        }
    }

    internal static int SendEndpoint(string[] arguments)
    {
        return SendEndpointAsync(arguments).GetAwaiter().GetResult();
    }

    static async Task<int> SendEndpointAsync(string[] arguments)
    {
        try
        {
            var endpoint = new XiaomiLyraEndpoint(
                arguments[0],
                int.Parse(arguments[1], System.Globalization.CultureInfo.InvariantCulture),
                arguments[2],
                byte.Parse(arguments[3], System.Globalization.CultureInfo.InvariantCulture),
                "");
            var account = XiaomiLyraAccountManager.TryLoad()
                ?? throw new InvalidOperationException("Xiaomi account is not signed in");
            await using var client = await XiaomiLyraClient.ConnectAsync(
                account, endpoint, Environment.MachineName,
                line => XiaomiLyraLog.Write(line));
            await client.SendFilesAsync([arguments[4]], endpoint.Name, progress =>
                XiaomiLyraLog.Write(
                    $"send {progress.State} {progress.Done}/{progress.Total} {progress.Name}"));
            return 0;
        }
        catch (Exception error)
        {
            XiaomiLyraLog.Write("send endpoint failed: " + error);
            return 1;
        }
    }

    internal static int ReceiveEndpoint(string[] arguments)
    {
        return ReceiveEndpointAsync(arguments).GetAwaiter().GetResult();
    }

    static async Task<int> ReceiveEndpointAsync(string[] arguments)
    {
        try
        {
            var endpoint = new XiaomiLyraEndpoint(
                arguments[0],
                int.Parse(arguments[1], System.Globalization.CultureInfo.InvariantCulture),
                arguments[2],
                byte.Parse(arguments[3], System.Globalization.CultureInfo.InvariantCulture),
                "");
            var account = await XiaomiLyraAccountManager.EnsureReceiveAsync(
                    CancellationToken.None)
                ?? throw new InvalidOperationException("Xiaomi account is not signed in");
            Directory.CreateDirectory(arguments[4]);
            await using var client = await XiaomiLyraClient.ConnectAsync(
                account, endpoint, Environment.MachineName,
                line => XiaomiLyraLog.Write(line),
                publishReceive: true);
            XiaomiLyraLog.Write(
                $"receiver published on {endpoint.Name} {endpoint.Ip}:{endpoint.Port}");
            var files = await client.ReceiveFilesAsync(
                arguments[4], offer =>
                {
                    XiaomiLyraLog.Write(
                        $"receive offer from {offer.Sender}: {offer.Files.Count} file(s)");
                    return Task.FromResult(true);
                },
                (done, total, name) => XiaomiLyraLog.Write(
                    $"receive {done}/{total} {name}"),
                CancellationToken.None);
            XiaomiLyraLog.Write(
                "receive complete: " + string.Join(", ", files));
            return 0;
        }
        catch (Exception error)
        {
            XiaomiLyraLog.Write("receive endpoint failed: " + error);
            return 1;
        }
    }

    static async Task<int> SendNativeAsync(IEnumerable<string> paths)
    {
        try
        {
            var account = XiaomiLyraAccountManager.TryLoad()
                ?? throw new InvalidOperationException("Xiaomi account is not signed in");
            var devices = await XiaomiLyraDiscovery.DiscoverAsync(TimeSpan.FromSeconds(5));
            var phone = devices
                .Where(item => item.DeviceType is not 4 and not 21)
                .OrderBy(item => item.DeviceType == 1 ? 0 : 1)
                .ThenBy(item => item.Ip)
                .FirstOrDefault()
                ?? throw new InvalidOperationException("No Xiaomi phone was discovered");
            await using var client = await XiaomiLyraClient.ConnectAsync(
                account, phone, Environment.MachineName, null);
            await client.SendFilesAsync(paths, phone.Name);
            return 0;
        }
        catch (Exception error)
        {
            XiaomiLyraLog.Write(error.ToString());
            return 1;
        }
    }

    internal static int Discover(string outputPath)
    {
        try
        {
            var devices = XiaomiLyraDiscovery.DiscoverAsync(
                TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            var text = new StringBuilder();
            foreach (var device in devices)
                text.AppendLine(
                    $"{device.Name}\t{device.Ip}:{device.Port}\ttype={device.DeviceType}\t{device.Instance}");
            if (devices.Count == 0) text.AppendLine("no Xiaomi Lyra devices found");
            File.WriteAllText(outputPath, text.ToString(), new UTF8Encoding(false));
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(outputPath, error.ToString(), new UTF8Encoding(false));
            return 1;
        }
    }
}
