// SPDX-License-Identifier: GPL-2.0-only
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Google.Protobuf;
using Hyperclix.Proto.Auth;
using Hyperclix.Proto.Lyra;

namespace NekoDrop;

internal static class XiaomiLyraIdentitySelfTest
{
    internal static int Run()
    {
        var directory = Directory.CreateTempSubdirectory("nekodrop-xiaomi-lyra-identity-");
        try
        {
            var fixture = CreateAccount(directory.FullName);
            var account = fixture.Account;
            account.Validate();
            var peer = CreatePeerCertificate(account, fixture.Issuer, "peer-device-42", 3);
            account.ValidatePeerCertificate(peer.Certificate, 3);
            CheckPairAuthentication(account, peer);
            CheckMiExpress();
            Console.WriteLine(
                "Xiaomi Lyra identity self-test passed (X.509/P-256, same-account peer, HKDF/AES-GCM, MiExpress).");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
        finally
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) { }
        }
    }

    static AccountFixture CreateAccount(string directory)
    {
        const string uid = "test-user-0001";
        const string deviceId = "windows-selftest-device";
        const int type = 4;
        var now = DateTimeOffset.UtcNow;
        var accountKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var accountRequest = new CertificateRequest(
            "CN=nekodrop test account", accountKey, HashAlgorithmName.SHA256);
        accountRequest.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(true, false, 0, true));
        accountRequest.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.DigitalSignature, true));
        var cert2 = accountRequest.CreateSelfSigned(
            now.AddDays(-1), now.AddYears(2));
        using var deviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = XiaomiLyraAccountManager.DeviceSubject(uid, deviceId, type);
        var deviceRequest = new CertificateRequest(
            new X500DistinguishedName("CN=" + subject),
            deviceKey, HashAlgorithmName.SHA256);
        using var cert3 = deviceRequest.Create(
            cert2, now.AddDays(-1), now.AddMonths(6),
            RandomNumberGenerator.GetBytes(16));

        File.WriteAllBytes(Path.Combine(directory, "credentials.json"),
            JsonSerializer.SerializeToUtf8Bytes(new XiaomiLyraCredentials
            {
                Sid = "miconnect",
                UserId = uid,
                CUserId = "c-user",
                Security = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
                ServiceToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)),
            }));
        File.WriteAllBytes(Path.Combine(directory, "device.json"),
            JsonSerializer.SerializeToUtf8Bytes(new XiaomiLyraDevice
            {
                DeviceId = deviceId,
                DeviceType = type,
                CreatedEpoch = now.ToUnixTimeSeconds(),
            }));
        File.WriteAllText(
            Path.Combine(directory, "device-key.pem"), deviceKey.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(Path.Combine(directory, "cert2.pem"), cert2.ExportCertificatePem());
        File.WriteAllText(Path.Combine(directory, "cert3.pem"), cert3.ExportCertificatePem());
        return new AccountFixture(XiaomiLyraAccount.Load(directory), cert2);
    }

    static PeerCertificate CreatePeerCertificate(
        XiaomiLyraAccount account, X509Certificate2 issuer,
        string deviceId, int deviceType)
    {
        var now = DateTimeOffset.UtcNow;
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = XiaomiLyraAccountManager.DeviceSubject(
            account.Uid, deviceId, deviceType);
        var request = new CertificateRequest(
            new X500DistinguishedName("CN=" + subject),
            key, HashAlgorithmName.SHA256);
        var certificate = request.Create(
            issuer, now.AddDays(-1), now.AddMonths(6),
            RandomNumberGenerator.GetBytes(16));
        return new PeerCertificate(key, certificate);
    }

    static void CheckPairAuthentication(
        XiaomiLyraAccount account, PeerCertificate peer)
    {
        using var client = new XiaomiLyraAuth(
            account, 3, XiaomiLyraAccount.ShortIdForCertificate(peer.Certificate));
        using var serverKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var serverPoint = ExportPoint(serverKey.ExportParameters(false));
        var serverNonce = RandomNumberGenerator.GetBytes(32);
        var clientNotify = AuthEnvelope.Parser.ParseFrom(client.ClientNotify());
        var clientSuite = clientNotify.Pair.Notify.Suite;
        var clientPoint = clientSuite.Point.Data.ToByteArray();
        var clientNonce = clientSuite.Nonce.ToByteArray();
        using var clientPublic = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint
            {
                X = clientPoint.AsSpan(1, 32).ToArray(),
                Y = clientPoint.AsSpan(33, 32).ToArray(),
            },
        });
        var shared = serverKey.DeriveRawSecretAgreement(clientPublic.PublicKey);
        var serverCredential = new Credential
        {
            Certificate = ByteString.CopyFrom(peer.Certificate.RawData),
            Signature = ByteString.CopyFrom(peer.Key.SignData(
                Combine(serverPoint, clientPoint), HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence)),
        };
        var notify = new AuthEnvelope
        {
            Family = 2,
            Subkind = 4,
            Pair = new PairAuthMessage
            {
                Kind = 2,
                Reply = new PairServerNotify
                {
                    Suite = new EncryptionSuite
                    {
                        Id = 1,
                        Nonce = ByteString.CopyFrom(serverNonce),
                        Capability = 16,
                        Cipher = 8,
                        Point = new KeyPoint
                        {
                            Kind = 1,
                            Data = ByteString.CopyFrom(serverPoint),
                        },
                    },
                    EncryptedCredential = ByteString.CopyFrom(
                        XiaomiLyraCrypto.Encrypt(shared, serverCredential.ToByteArray())),
                },
            },
        }.ToByteArray();
        var finished = client.Handle(notify)
            ?? throw new InvalidOperationException("Lyra Pair client did not answer");
        var pending = XiaomiLyraCrypto.Hkdf(
            shared, Combine(clientNonce, serverNonce),
            Convert.FromHexString(
                "329bfc53393655d75ab08398ca9191effaa337f2e0beb573b1f9a3d015576480"));
        var clientFinished = AuthEnvelope.Parser.ParseFrom(finished);
        var encryptedClientCredential =
            clientFinished.Pair.Finished.EncryptedCredential.ToByteArray();
        var clearClientCredential =
            XiaomiLyraCrypto.Decrypt(shared, encryptedClientCredential);
        var own = Credential.Parser.ParseFrom(clearClientCredential);
        using var ownCertificate = X509Certificate2.CreateFromPem(
            PemEncoding.WriteString("CERTIFICATE", own.Certificate.ToByteArray()));
        account.ValidatePeerCertificate(ownCertificate, account.DeviceType);
        using var ownKey = ownCertificate.GetECDsaPublicKey()!;
        if (!ownKey.VerifyData(
                Combine(clientPoint, serverPoint), own.Signature.ToByteArray(),
                HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new InvalidOperationException("Lyra Pair client signature is invalid");

        var proof = new AuthEnvelope
        {
            Family = 2,
            Subkind = 4,
            Pair = new PairAuthMessage
            {
                Kind = 4,
                Proof = new PairServerFinished
                {
                    EncryptedProof = ByteString.CopyFrom(
                        XiaomiLyraCrypto.Encrypt(pending, Combine(shared, serverPoint))),
                },
            },
        }.ToByteArray();
        client.Handle(proof);
        if (!client.Complete || !client.Key!.AsSpan().SequenceEqual(pending))
            throw new InvalidOperationException("Lyra Pair key confirmation failed");
        var message = Encoding.UTF8.GetBytes("nekodrop pair authenticated");
        if (!XiaomiLyraCrypto.Decrypt(
                pending, client.Encrypt(message)).AsSpan().SequenceEqual(message))
            throw new InvalidOperationException("Lyra per-session AES-GCM failed");
    }

    static byte[] ExportPoint(ECParameters parameters)
    {
        var point = new byte[65];
        point[0] = 4;
        parameters.Q.X!.CopyTo(point, 1);
        parameters.Q.Y!.CopyTo(point, 33);
        return point;
    }

    static byte[] Combine(params byte[][] parts)
    {
        var output = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(output, offset);
            offset += part.Length;
        }
        return output;
    }

    static void CheckMiExpress()
    {
        var sdkId = 0x1234_5678u;
        var serverInfo = XiaomiLyraMedia.ServerInfo(sdkId);
        var server = XiaomiLyraMedia.Decode(serverInfo);
        if (serverInfo.Length != 42 || server.Kind != 4 || server.Id != sdkId)
            throw new InvalidOperationException(
                "SDK media server_info did not round-trip");

        var bytes = XiaomiMiExpress.Bytes(7, [1, 2, 3]);
        var decoded = XiaomiMiExpress.Decode(bytes);
        if (decoded.Kind != XiaomiExpressEventKind.Bytes ||
            decoded.Serial != 7 || decoded.Value != 1 ||
            !decoded.Data.SequenceEqual(new byte[] { 1, 2, 3 }))
            throw new InvalidOperationException("MiExpress control packet did not round-trip");

        var key = RandomNumberGenerator.GetBytes(16);
        var payload = RandomNumberGenerator.GetBytes(4096);
        var packet = XiaomiMiExpress.TcpPacket(key, 3, 8192, payload);
        var chunk = XiaomiMiExpress.DecodeTcp(key, packet.AsSpan(10));
        if (chunk.Id != 3 || chunk.Offset != 8192 || !chunk.Data.SequenceEqual(payload))
            throw new InvalidOperationException("MiExpress encrypted TCP chunk did not round-trip");
    }

    sealed record PeerCertificate(ECDsa Key, X509Certificate2 Certificate);
    sealed record AccountFixture(XiaomiLyraAccount Account, X509Certificate2 Issuer);
}
