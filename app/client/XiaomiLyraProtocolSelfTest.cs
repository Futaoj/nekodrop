// SPDX-License-Identifier: GPL-2.0-only
using System.Text;
using Google.Protobuf;
using Hyperclix.Proto.Auth;
using Hyperclix.Proto.Features;
using Hyperclix.Proto.Lyra;

namespace NekoDrop;

internal static class XiaomiLyraProtocolSelfTest
{
    internal static int Run()
    {
        try
        {
            // mDNS discovery: MulticastService's type initializer needs System.Net.IPNetwork
            // from IPNetwork2. 5.x renamed that type, so discovery threw every 6 s (#310).
            try { System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Makaretu.Dns.MulticastService).TypeHandle); }
            catch (TypeInitializationException e) { throw new InvalidOperationException("mDNS cannot start: " + (e.InnerException?.Message ?? e.Message)); }

            if (XiaomiLyraDiscovery.IsVirtual("nekodrop", "TAP-Windows Adapter V9") ||
                !XiaomiLyraDiscovery.IsVirtual("VPN", "TAP-Windows Adapter V9") ||
                XiaomiLyraDiscovery.IsVirtual("WLAN", "Intel(R) Wi-Fi 6 AX200 160MHz"))
                throw new InvalidOperationException("discovery must use nekodrop's own TAP adapter and skip other TAPs (#357)");
            if (XiaomiLyraDiscovery.QueryDelay(TimeSpan.FromMilliseconds(-2)) != TimeSpan.Zero ||
                XiaomiLyraDiscovery.QueryDelay(TimeSpan.FromMilliseconds(250)) !=
                    TimeSpan.FromMilliseconds(250) ||
                XiaomiLyraDiscovery.QueryDelay(TimeSpan.FromSeconds(2)) !=
                    TimeSpan.FromMilliseconds(750))
                throw new InvalidOperationException(
                    "mDNS query delay must clamp an expired deadline to zero");

            var physical = XiaomiLyraProtocol.EncodePhysicalSync(
                "nekodrop PC", "12AB34CD", "account-id", XiaomiLyraProtocol.PcDeviceType,
                XiaomiLyraProtocol.MediumLan, 1_796_400_000_000);
            var decodedPhysical = XiaomiLyraProtocol.DecodePhysical(physical);
            if (decodedPhysical.Kind != 1 ||
                decodedPhysical.SyncRequest?.Device?.Name != "nekodrop PC" ||
                decodedPhysical.SyncRequest.Medium != XiaomiLyraProtocol.MediumLan)
                throw new InvalidOperationException("Lyra physical sync did not round-trip");

            var logical = XiaomiLyraProtocol.EncodeServiceSync(
                1, 0x12345678, XiaomiLyraProtocol.ShareTransferService,
                XiaomiLyraProtocol.MishareTrust, 30_000, "account-id");
            var decodedLogical = XiaomiLyraProtocol.DecodeLogical(logical);
            var sync = LogicalInner.Parser.ParseFrom(decodedLogical.Body.Span);
            if (decodedLogical.Full != 0x12345678 || sync.Kind != 5 ||
                sync.Sync?.Service != XiaomiLyraProtocol.ShareTransferService)
                throw new InvalidOperationException("Lyra logical sync did not round-trip");

            var networkingUserData = XiaomiLyraProtocol.EncodeServiceRequestUserData(
                XiaomiLyraProtocol.NetworkingService, []);
            var shareUserData = XiaomiLyraProtocol.EncodeServiceRequestUserData(
                XiaomiLyraProtocol.ShareTransferService,
                Encoding.UTF8.GetBytes("nekodrop-initial-link"));
            var userInfo = UserInfo.Parser.ParseFrom(shareUserData);
            if (networkingUserData.Length != 0 ||
                userInfo.Platform != XiaomiLyraProtocol.WindowsSdkPlatform ||
                userInfo.PackageName.ToStringUtf8() != "org.xconnect.lab" ||
                userInfo.UserData.ToStringUtf8() != "nekodrop-initial-link" ||
                userInfo.Version != 1)
                throw new InvalidOperationException("Lyra service user data wrapper is invalid");

            var auth = AuthEnvelope.Parser.ParseFrom(XiaomiLyraProtocol.EncodePairClientNotify());
            if (auth.Family != 2 || auth.Subkind != 4 ||
                auth.Pair?.Notify?.Suite?.Cipher != 8)
                throw new InvalidOperationException("Lyra account auth envelope did not round-trip");

            var request = XiaomiLyraProtocol.EncodeFileRequest(
                42, "nekodrop PC", "job-id",
                [new XiaomiWireFile("hello.txt", 5, "file-id", "hash", "text/plain")]);
            var envelope = FileSendEnvelope.Parser.ParseFrom(request);
            var body = FileSendRequestBody.Parser.ParseFrom(envelope.Body);
            if (envelope.Tag != 1 || body.RequestId != 42 ||
                body.Files.Count != 1 || body.Files[0].Name != "hello.txt")
                throw new InvalidOperationException("MiShare request did not round-trip");
            var completeRequest = FileSendEnvelope.Parser.ParseFrom(
                XiaomiLyraProtocol.EncodeCompleteRequest());
            var completeResponse = FileSendEnvelope.Parser.ParseFrom(
                XiaomiLyraProtocol.EncodeCompleteResponse(42));
            if (completeRequest.Tag != 7 ||
                completeResponse.Tag != 8 ||
                FileSendCompleteResponseBody.Parser.ParseFrom(
                    completeResponse.Body).RequestId != 42)
                throw new InvalidOperationException(
                    "MiShare completion direction or request id is invalid");

            var raw = new byte[] { 0, 0, 3, 0, 0, 0, 0, 2, 9 };
            var appData = raw.Concat(Encoding.UTF8.GetBytes("Xiaomi 14"))
                .Concat(new byte[] { 10, 3, 1, 0x88, 0x46 }).ToArray();
            var parsed = XiaomiLyraDiscovery.ParseAppData(Encoding.ASCII.GetBytes(Convert.ToBase64String(appData)));
            if (parsed is not { Port: 34886, DeviceType: 3 } || parsed.Name != "Xiaomi 14")
                throw new InvalidOperationException("Lyra mDNS AppData did not parse");

            var current = XiaomiLyraDiscovery.ParseAppData(Encoding.ASCII.GetBytes(
                "AkEBU4pAH7A2AAnZP7cFBwEHFiAKAwGl5gECASAjACMCu/8CHnVzZXItMDAwNDLnmoRYaWFvbWkgMTcgUHJvIE1heCYAJgUEIOC5XA=="));
            if (current is not { Port: 42470, DeviceType: 1 } ||
                current.Name != "user-00042的Xiaomi 17 Pro Max")
                throw new InvalidOperationException("Current Lyra mDNS AppData did not parse");

            var endpoint = new XiaomiLyraEndpoint(
                "192.0.2.42", 42470,
                "user-00042的Xiaomi 17 Pro Max", 1, "test");
            if (!XiaomiLyraShareEngine.MatchesEndpoint(
                    endpoint, "mlx:192.0.2.42:42470",
                    "user-00042的Xiaomi 17 Pro Max") ||
                !XiaomiLyraShareEngine.MatchesEndpoint(
                    endpoint, "mlx:192.0.2.42:65000",
                    "user-00042的Xiaomi 17 Pro Max") ||
                !XiaomiLyraShareEngine.MatchesEndpoint(
                    endpoint, "mlx:192.0.2.99:65000",
                    "user-00042的Xiaomi 17 Pro Max") ||
                XiaomiLyraShareEngine.MatchesEndpoint(
                    endpoint, "mlx:192.0.2.99:65000", "Another phone"))
                throw new InvalidOperationException(
                    "Lyra stale endpoint recovery matched the wrong device");
            if (XiaomiLyraShareEngine.SendStateFor(
                    XiaomiLyraSendState.WaitingForPhone) != "asking" ||
                XiaomiLyraShareEngine.SendStateFor(
                    XiaomiLyraSendState.Transferring) != "sending" ||
                XiaomiLyraShareEngine.SendStateFor(
                    XiaomiLyraSendState.Complete) != "sent")
                throw new InvalidOperationException(
                    "Lyra transfer states would show progress before phone acceptance");

            var txtData = XiaomiLyraDiscovery.JoinedAppData(
            [
                "AppData=AkEBU4pAH7A2AAnZP7cFBwEHFiAKAwGl5gECASAjACMCu/8CHnVzZXItMDAwNDLnmoRYaWFvbWkgMTcgUHJvIE1heCYAJgUEIOC5XA==",
                "MediumType=256",
                "CH=36",
            ]);
            if (XiaomiLyraDiscovery.ParseAppData(Encoding.ASCII.GetBytes(txtData))
                is not { Port: 42470, DeviceType: 1 })
                throw new InvalidOperationException(
                    "Lyra mDNS TXT keys were mixed into AppData");

            Console.WriteLine("Xiaomi Lyra self-test passed (mesh, physical, logical, user info, auth, MiShare, mDNS AppData).");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
