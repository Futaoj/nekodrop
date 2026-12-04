// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoDrop;

internal static class XiaomiShareSelfTest
{
    internal static async Task<int> RunAsync()
    {
        var dir = Directory.CreateTempSubdirectory("nekodrop-xiaomi-test-");
        try
        {
            RunProtocolChecks(dir.FullName);
            await RunEndToEndAsync(dir.FullName);
            Console.WriteLine("Xiaomi Share self-test passed (DH, QR, encrypted request, download, MD5).");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
        finally { dir.Delete(recursive: true); }
    }

    static void RunProtocolChecks(string folder)
    {
        var (publicKey, sharedSecret) = XiaomiShareEngine.TestKeyExchange();
        if (publicKey.Length == 0 || sharedSecret.Length != 32)
            throw new InvalidOperationException("Xiaomi DH key material has the wrong size");

        var packet = """{"ping":{"type":"ping","id":"7"}}""";
        var encrypted = XiaomiShareEngine.EncryptPacket(sharedSecret, packet);
        if (XiaomiShareEngine.DecryptPacket(sharedSecret, encrypted) != packet)
            throw new InvalidOperationException("Xiaomi encrypted packet did not round-trip");

        var networkKey = Guid.NewGuid().ToString("N");
        var qr = XiaomiShareEngine.BuildPairingPayload(
            "测试电脑", "192.0.2.20", 38181, "02:11:22:33:44:55", "Home-WiFi", networkKey);
        using var outerDoc = JsonDocument.Parse(Convert.FromBase64String(qr));
        var outer = outerDoc.RootElement;
        if (outer.GetProperty("nm").GetString() != "测试电脑" ||
            outer.TryGetProperty("pt", out _))
            throw new InvalidOperationException("Xiaomi QR outer payload is wrong");
        using var apDoc = JsonDocument.Parse(Convert.FromBase64String(outer.GetProperty("ap").GetString()!));
        if (apDoc.RootElement.GetProperty("ip").GetString() != "192.0.2.20" ||
            apDoc.RootElement.GetProperty("pt").GetInt32() != 38181 ||
            apDoc.RootElement.GetProperty("ss").GetString() != "Home-WiFi" ||
            apDoc.RootElement.GetProperty("pd").GetString() != networkKey)
            throw new InvalidOperationException("Xiaomi QR Wi-Fi payload is wrong");
        using var btDoc = JsonDocument.Parse(Convert.FromBase64String(outer.GetProperty("bt").GetString()!));
        if (btDoc.RootElement.GetProperty("ad").GetString() != "02:11:22:33:44:55")
            throw new InvalidOperationException("Xiaomi QR Bluetooth payload is wrong");

        if (XiaomiShareEngine.ResolveFileUri("192.0.2.21", ":8192/files/a%20b.jpg").AbsoluteUri !=
            "http://192.0.2.21:8192/files/a%20b.jpg")
            throw new InvalidOperationException("Xiaomi relative file URI was not resolved");
        if (XiaomiShareEngine.ResolveFileUri(
                "192.0.2.21", "http://192.0.2.21:8192/file").AbsoluteUri !=
            "http://192.0.2.21:8192/file")
            throw new InvalidOperationException("Xiaomi absolute same-peer URI was rejected");
        foreach (var bad in new[]
                 {
                     "http://evil.example/file",
                     "https://192.0.2.21/file",
                     ":0/file",
                     "relative/file",
                 })
        {
            try
            {
                _ = XiaomiShareEngine.ResolveFileUri("192.0.2.21", bad);
                throw new InvalidOperationException($"Unsafe Xiaomi file URI was accepted: {bad}");
            }
            catch (InvalidDataException) { }
        }
    }

    static async Task RunEndToEndAsync(string folder)
    {
        byte[] payload = Encoding.UTF8.GetBytes("nekodrop xiaomi test payload");
        var http = new TcpListener(IPAddress.Loopback, 0);
        http.Start(1);
        int httpPort = ((IPEndPoint)http.LocalEndpoint).Port;
        var serving = Task.Run(async () =>
        {
            using var peer = await http.AcceptTcpClientAsync();
            using var stream = peer.GetStream();
            var request = new byte[4096];
            _ = await stream.ReadAsync(request);
            var head = Encoding.ASCII.GetBytes(
                $"HTTP/1.0 200 OK\r\nContent-Length: {payload.Length}\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head);
            await stream.WriteAsync(payload);
            await stream.FlushAsync();
        });

        using var engine = new XiaomiShareEngine();
        var asked = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stored = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Event += o =>
        {
            if ((string?)o["event"] == "asked") asked.TrySetResult(o);
            else if ((string?)o["event"] == "stored") stored.TrySetResult(o);
        };
        int port = engine.StartForTest(folder);
        if (port < XiaomiShareEngine.FirstPort || port > XiaomiShareEngine.LastPort)
            throw new InvalidOperationException("Xiaomi test receiver did not bind");

        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };

        var sender = XiaomiShareEngine.NewSenderKey();
        var param = Uri.EscapeDataString(JsonSerializer.Serialize(new { pk = sender.PublicKey }));
        var control = JsonSerializer.Serialize(new
        {
            iq = new
            {
                type = "set",
                xmlns = "http://www.xiaomi.com/midrop",
                action = "send_pk",
                param,
                from = "HyperOS test phone",
                profile = 0,
                versionCode = 34805,
            }
        });
        await writer.WriteLineAsync(control);
        string ack = await reader.ReadLineAsync() ?? throw new InvalidOperationException("Xiaomi test got no key ack");
        using var ackDoc = JsonDocument.Parse(ack);
        var ackParam = Uri.UnescapeDataString(
            ackDoc.RootElement.GetProperty("iq").GetProperty("param").GetString()!);
        using var ackParamDoc = JsonDocument.Parse(ackParam);
        var receiver = XiaomiShareEngine.ParsePublicKey(
            ackParamDoc.RootElement.GetProperty("pk").GetString()!);
        var shared = BigInteger.ModPow(receiver.Y, sender.PrivateKey, receiver.P).ToByteArray(true, true);
        if (shared.Length < 32)
        {
            var padded = new byte[32];
            shared.CopyTo(padded, 32 - shared.Length);
            shared = padded;
        }

        var fileParam = Uri.EscapeDataString(JsonSerializer.Serialize(new
        {
            list = new[]
            {
                new
                {
                    name = "shot.jpg",
                    sze = payload.Length,
                    md5 = Convert.ToHexString(MD5.HashData(payload)).ToLowerInvariant(),
                    uri = $":{httpPort}/file",
                    type = "image/jpeg",
                    is_dir = false,
                }
            }
        }));
        var request = JsonSerializer.Serialize(new
        {
            iq = new { action = "send_files2", param = fileParam }
        });
        await writer.WriteLineAsync(XiaomiShareEngine.EncryptPacket(shared, request));
        var askedEvent = await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        engine.Answer((string)askedEvent["id"]!, true);
        var storedEvent = await stored.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await serving.WaitAsync(TimeSpan.FromSeconds(5));
        var names = storedEvent["names"] as JsonArray;
        var saved = Path.Combine(folder, "shot.jpg");
        if (names is null || names.Count != 1 || !File.Exists(saved) ||
            !File.ReadAllBytes(saved).SequenceEqual(payload) ||
            Directory.GetFiles(folder, "*.part").Length != 0)
            throw new InvalidOperationException("Xiaomi end-to-end receive did not publish the verified file");
        http.Stop();
    }
}
