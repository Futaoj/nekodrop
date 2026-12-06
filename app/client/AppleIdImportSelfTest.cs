// SPDX-License-Identifier: GPL-2.0-only
using System.Formats.Asn1;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using static NekoDrop.AppleIdImportFixtures;

namespace NekoDrop;

internal static class AppleIdImportSelfTest
{
    internal static int Run()
    {
        try
        {
            var root = Directory.CreateTempSubdirectory("nekodrop-appleid-test-");
            AppleIdentity.OutForSelfTest = Path.Combine(root.FullName, "appleid");
            try
            {
                CheckContactPhones(root.FullName);
                CheckImport(root.FullName);
            }
            finally
            {
                AppleIdentity.OutForSelfTest = null;
                root.Delete(recursive: true);
            }
            CheckOptionalSample();
            Console.WriteLine("Apple ID import self-test: ok");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("FAIL " + e.Message);
            return 1;
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void CheckContactPhones(string temp)
    {
        var contacts = Path.Combine(temp, "phone-contacts.vcf");
        foreach (var (countryCode, tel, expected, unexpected) in new[]
        {
            ("1", "TEL:416-555-0123", "+14165550123", "+4165550123"),
            ("1", "TEL:1 (212) 555-0123", "+12125550123", "+8612125550123"),
            ("1", "TEL;VALUE=uri:tel:+1-416-555-0123;ext=42", "+14165550123", "+1416555012342"),
            ("1", "TEL;VALUE=uri:TEL:+1-416-555-0123;ext=42", "+14165550123", "+1416555012342"),
            ("86", "TEL:138-0013-8000", "+8613800138000", "+113800138000"),
        })
        {
            File.WriteAllText(contacts, $"BEGIN:VCARD\r\nVERSION:4.0\r\n{tel}\r\nEND:VCARD\r\n");
            var (hashes, people) = ContactsVcf.Read(contacts, countryCode);
            var values = hashes.Split('\n').ToHashSet(StringComparer.Ordinal);
            Check(people == 1 && values.Contains(Hash(expected)) && !values.Contains(Hash(unexpected)),
                $"unexpected phone hashes in country code {countryCode}: {tel}");
        }

        static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    static CertificateRequest Request(string name, RSA key, bool ca)
    {
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
        return request;
    }

    static void CheckImport(string temp)
    {
        var folder = Directory.CreateDirectory(Path.Combine(temp, "export")).FullName;
        var keyFile = Path.Combine(folder, "key.pem");
        var certFile = Path.Combine(folder, "certificate.pem");
        var recordFile = Path.Combine(folder, "validation_record.cms");
        var contactsFile = Path.Combine(temp, "contacts.vcf");
        var log = Path.Combine(AppleIdentity.Out, "appleid.log");
        var session = Path.Combine(AppleIdentity.Out, "session");
        Directory.CreateDirectory(AppleIdentity.Out);
        File.WriteAllText(log, "prior log");
        File.WriteAllText(session, "prior session");
        File.WriteAllText(contactsFile, "BEGIN:VCARD\r\nVERSION:3.0\r\nEMAIL:Friend@example.test\r\nEND:VCARD\r\n");
        var goodRecord = MakeRecord("ValidatedEmailHashes", $"<string>{new string('a', 64)}</string>");
        File.WriteAllBytes(recordFile, goodRecord);

        using var rootKey = RSA.Create(2048);
        using var issuerKey = RSA.Create(2048);
        using var leafKey = RSA.Create();
        leafKey.ImportFromPem(Pkcs1);
        var now = DateTimeOffset.UtcNow;
        using var root = Request("Test root", rootKey, true).CreateSelfSigned(now.AddYears(-2), now.AddYears(2));
        using var issuerCert = Request("Test issuer", issuerKey, true).Create(root, now.AddYears(-1), now.AddYears(1), [1]);
        using var issuer = issuerCert.CopyWithPrivateKey(issuerKey);
        var request = Request("Test leaf", leafKey, false);
        using var leaf = request.Create(issuer, now.AddDays(-1), now.AddDays(1), [2]);
        using var expired = request.Create(issuer, now.AddDays(-2), now.AddDays(-1), [3]);
        var chain = string.Join('\n', root.ExportCertificatePem(), issuer.ExportCertificatePem(), leaf.ExportCertificatePem());
        File.WriteAllText(certFile, chain); // The matching leaf deliberately isn't first.

        Check(MacImport.Import(folder, null) == new MacImportResult(MacImportError.MissingFile, "key.pem"),
            "the missing key file wasn't identified");
        foreach (var (name, pem, password) in new (string, string, string?)[]
        {
            ("traditional OpenSSL 3DES", Traditional3Des, Passphrase),
            ("traditional OpenSSL AES-256", TraditionalAes256, Passphrase),
            ("encrypted PKCS#8", EncryptedPkcs8, Passphrase),
            ("plain PKCS#1", Pkcs1, null),
            ("plain PKCS#8", Pkcs8, null),
        })
        {
            File.WriteAllText(keyFile, pem.ReplaceLineEndings("\r\n"));
            if (password is not null)
            {
                Expect(MacImportError.NeedsPassphrase, folder, null);
                Expect(MacImportError.WrongPassphrase, folder, "wrong-passphrase");
            }
            var result = MacImport.Import(folder, password, contactsFile);
            Check(result.Error == MacImportError.None, $"{name}: import returned {result.Error}");
            Check(AppleIdentity.Present && AppleIdentity.Source == "mac", "imported identity is not recognized");
            Check(AppleIdentity.ContactCount == 2, "optional vCard was not imported with the identity");
            Check(IdentityFileMatches("certificate.der", leaf.RawData), "matching leaf was not selected");
            Check(IdentityFileMatches("intermediate.der", issuer.RawData), "intermediate DER included the root or wrong certificate");
            Check(IdentityFileMatches("validation_record.cms", goodRecord), "validation record was not kept verbatim");
            Check(!File.Exists(Path.Combine(AppleIdentity.Dir, "hashes.txt")), "unused record hashes were written");
            Check(File.ReadAllText(log) == "prior log" && File.ReadAllText(session) == "prior session",
                "import changed the log or sign-in session");
            CheckStoredKey(leafKey);
        }
        CheckPrivateDirectory();

        File.WriteAllText(keyFile, Traditional3Des.Replace("DES-EDE3-CBC", "UNSUPPORTED", StringComparison.Ordinal));
        Expect(MacImportError.UnsupportedKey, folder, Passphrase);
        // Damage the first ciphertext block while leaving PKCS#7 padding valid.
        File.WriteAllText(keyFile, TraditionalAes256.Replace("ZA3i", "AA3i", StringComparison.Ordinal));
        Expect(MacImportError.WrongPassphrase, folder, Passphrase);

        File.WriteAllText(keyFile, Pkcs1);
        File.WriteAllText(certFile, issuer.ExportCertificatePem());
        Expect(MacImportError.KeyMismatch, folder, null);
        File.WriteAllText(certFile, expired.ExportCertificatePem());
        Expect(MacImportError.ExpiredCertificate, folder, null);
        File.WriteAllText(certFile, leaf.ExportCertificatePem());
        File.WriteAllBytes(recordFile, MakeRecord("UnrelatedHashes", $"<string>{new string('a', 64)}</string>"));
        Expect(MacImportError.BadRecord, folder, null);
        File.WriteAllBytes(recordFile, MakeRecord("ValidatedPhoneHashes", $"<data>{Convert.ToBase64String(new byte[32])}</data>"));
        Check(MacImport.Import(folder, null, Path.Combine(temp, "missing.vcf")).Error == MacImportError.ContactsUnreadable,
            "unreadable optional contacts did not fail the import");

        // Fail during staging, after the new key has already been written into the private directory.
        var oldContacts = Path.Combine(AppleIdentity.Dir, ContactsVcf.HashFile);
        using (File.Open(oldContacts, FileMode.Open, FileAccess.Read, FileShare.None))
            Expect(MacImportError.WriteFailed, folder, null);
        Check(IdentityFileMatches("certificate.der", leaf.RawData) && IdentityFileMatches("intermediate.der", issuer.RawData) &&
            IdentityFileMatches("validation_record.cms", goodRecord) && AppleIdentity.ContactCount == 2,
            "a failed import changed the previous identity");
        CheckStoredKey(leafKey);
        Check(File.ReadAllText(log) == "prior log" && File.ReadAllText(session) == "prior session",
            "a failed import changed the log or sign-in session");
        Check(Directory.GetDirectories(AppleIdentity.Out).SequenceEqual(new[] { AppleIdentity.Dir }),
            "an import left a staging or backup directory behind");

        Expect(MacImportError.None, folder, null); // The phone hash is enough; a missing issuer is allowed.
        Check(!File.Exists(Path.Combine(AppleIdentity.Dir, "intermediate.der")), "old intermediate was left behind");
        Check(AppleIdentity.ContactCount == 2, "re-import without a vCard did not keep previously imported contacts");
    }

    static void Expect(MacImportError expected, string folder, string? password)
    {
        var actual = MacImport.Import(folder, password).Error;
        Check(actual == expected, $"expected {expected}, got {actual}");
    }

    static bool IdentityFileMatches(string name, byte[] data) =>
        File.ReadAllBytes(Path.Combine(AppleIdentity.Dir, name)).AsSpan().SequenceEqual(data);

    static void CheckStoredKey(RSA leaf)
    {
        using var stored = RSA.Create();
        var der = File.ReadAllBytes(Path.Combine(AppleIdentity.Dir, "key.pk8.der"));
        try
        {
            stored.ImportPkcs8PrivateKey(der, out var used);
            Check(used == der.Length && stored.ExportRSAPublicKey().AsSpan().SequenceEqual(leaf.ExportRSAPublicKey()),
                "the stored PKCS#8 key does not match");
        }
        finally { CryptographicOperations.ZeroMemory(der); }
    }

    static void CheckPrivateDirectory()
    {
        using var user = WindowsIdentity.GetCurrent();
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var acl = new DirectoryInfo(AppleIdentity.Dir).GetAccessControl(AccessControlSections.Access);
        var identities = acl.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().Select(rule => rule.IdentityReference).ToHashSet();
        Check(acl.AreAccessRulesProtected && user.User is { } sid && identities.SetEquals([sid, system]),
            "the identity directory isn't restricted to the current user and SYSTEM");
    }

    static byte[] MakeRecord(string field, string value)
    {
        // A DER CMS SignedData envelope with embedded plist and no signatures.
        // The import only looks for fields in the plist, as the engine does.
        var writer = new AsnWriter(AsnEncodingRules.DER);
        var content = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier("1.2.840.113549.1.7.2"); // signedData
            using (writer.PushSequence(content))
            using (writer.PushSequence())
            {
                writer.WriteInteger(1);
                using (writer.PushSetOf()) { }
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier("1.2.840.113549.1.7.1"); // data
                    using (writer.PushSequence(content))
                        writer.WriteOctetString(Encoding.UTF8.GetBytes($"<plist><dict><key>{field}</key><array>{value}</array></dict></plist>"));
                }
                using (writer.PushSetOf()) { }
            }
        }
        return writer.Encode();
    }

    static void CheckOptionalSample()
    {
        if (Environment.GetEnvironmentVariable("NEKODROP_APPLEID_SAMPLE") is not { Length: > 0 } folder) return;
        var cert = Path.Combine(folder, "certificate.pem");
        var record = Path.Combine(folder, "validation_record.cms");
        if (!File.Exists(cert) || !File.Exists(record)) return;
        var certificates = new X509Certificate2Collection();
        try
        {
            certificates.ImportFromPemFile(cert);
            Check(certificates.Count >= 2 && certificates.Any(leaf => MacImport.FindIssuer(leaf, certificates) is not null),
                "the sample did not yield a certificate and its issuer");
            Check(MacImport.HasRecordHashes(File.ReadAllBytes(record)), "the sample did not yield record hashes");
            Console.WriteLine("sample certificate chain and validation record parsed");
        }
        finally { foreach (var certificate in certificates) certificate.Dispose(); }
    }
}
