// SPDX-License-Identifier: GPL-2.0-only
using System.Buffers.Binary;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NekoDrop;

internal static class FileTimestampsSelfTest
{
    internal static async Task<int> RunAsync()
    {
        var dir = Directory.CreateTempSubdirectory("nekodrop-ts-test-");
        try
        {
            // 1. Single timestamp aligns CreationTime, LastWriteTime, and LastAccessTime (surviving Zone.Identifier).
            var singleFile = Path.Combine(dir.FullName, "single.txt");
            await File.WriteAllTextAsync(singleFile, "hello");
            var singleExpected = new DateTime(2023, 8, 15, 9, 30, 42, DateTimeKind.Utc);
            DownloadMarker.MarkPath(singleFile, dir.FullName);
            if (!FileTimestamps.ApplyReceived(singleFile, new FileTimestampSet(ModifiedUtc: singleExpected), allowMediaFallback: false))
                throw new InvalidOperationException("ApplyReceived failed for single mtime");
            AssertSameSecond(File.GetCreationTimeUtc(singleFile), singleExpected, "single CreationTimeUtc");
            AssertSameSecond(File.GetLastWriteTimeUtc(singleFile), singleExpected, "single LastWriteTimeUtc");
            AssertSameSecond(File.GetLastAccessTimeUtc(singleFile), singleExpected, "single LastAccessTimeUtc");

            // 2. Distinct ctime/mtime/atime are preserved individually, and CopyFromFile clones all three.
            var tripleFile = Path.Combine(dir.FullName, "triple.bin");
            var clonedFile = Path.Combine(dir.FullName, "cloned.bin");
            await File.WriteAllBytesAsync(tripleFile, [1, 2, 3]);
            await File.WriteAllBytesAsync(clonedFile, [1, 2, 3]);
            var cExpected = new DateTime(2022, 1, 10, 4, 5, 6, DateTimeKind.Utc);
            var mExpected = new DateTime(2023, 5, 20, 11, 22, 33, DateTimeKind.Utc);
            var aExpected = new DateTime(2024, 11, 3, 18, 44, 55, DateTimeKind.Utc);
            FileTimestamps.ApplyReceived(tripleFile, new FileTimestampSet(cExpected, mExpected, aExpected), allowMediaFallback: false);
            AssertSameSecond(File.GetCreationTimeUtc(tripleFile), cExpected, "triple CreationTimeUtc");
            AssertSameSecond(File.GetLastWriteTimeUtc(tripleFile), mExpected, "triple LastWriteTimeUtc");
            AssertSameSecond(File.GetLastAccessTimeUtc(tripleFile), aExpected, "triple LastAccessTimeUtc");
            FileTimestamps.CopyFromFile(tripleFile, clonedFile);
            AssertSameSecond(File.GetCreationTimeUtc(clonedFile), cExpected, "cloned CreationTimeUtc");
            AssertSameSecond(File.GetLastWriteTimeUtc(clonedFile), mExpected, "cloned LastWriteTimeUtc");
            AssertSameSecond(File.GetLastAccessTimeUtc(clonedFile), aExpected, "cloned LastAccessTimeUtc");

            // 3. MTA ZIP_STORED NTFS 0x000A round-trip preserves all three timestamps identically.
            var zipSrcDir = Directory.CreateDirectory(Path.Combine(dir.FullName, "zip-src"));
            var zipDstDir = Directory.CreateDirectory(Path.Combine(dir.FullName, "zip-dst"));
            var zipSrc = Path.Combine(zipSrcDir.FullName, "sample.dat");
            await File.WriteAllBytesAsync(zipSrc, [10, 20, 30, 40, 50]);
            FileTimestamps.SetFileTimesUtc(zipSrc, cExpected, mExpected, aExpected);

            var plan = MtaEngine.ZipStoredPlan.Build([new FileInfo(zipSrc)], default, preserveTimestamps: true);
            using var zipStream = new MemoryStream();
            await plan.StreamToAsync(zipStream, (_, _) => { }, default);
            if (zipStream.Length != plan.TotalZipSize)
                throw new InvalidOperationException($"ZipStoredPlan size mismatch: {zipStream.Length} != {plan.TotalZipSize}");

            zipStream.Position = 0;
            var unpackedTimes = new Dictionary<string, FileTimestampSet>(StringComparer.OrdinalIgnoreCase);
            var (saved, _) = await MtaEngine.TryStreamUnpackStoredZipAsync(zipStream, zipDstDir.FullName, _ => { }, default, unpackedTimes);
            if (saved is not ["sample.dat"] || !unpackedTimes.TryGetValue("sample.dat", out var parsedZipTs))
                throw new InvalidOperationException("MTA ZIP stream unpack did not recover NTFS 0x000A timestamps");
            var unpackedPath = Path.Combine(zipDstDir.FullName, "sample.dat");
            FileTimestamps.ApplyReceived(unpackedPath, parsedZipTs, allowMediaFallback: false);
            AssertSameSecond(File.GetCreationTimeUtc(unpackedPath), cExpected, "ZIP round-trip CreationTimeUtc");
            AssertSameSecond(File.GetLastWriteTimeUtc(unpackedPath), mExpected, "ZIP round-trip LastWriteTimeUtc");
            AssertSameSecond(File.GetLastAccessTimeUtc(unpackedPath), aExpected, "ZIP round-trip LastAccessTimeUtc");

            // 4. Embedded EXIF DateTimeOriginal fallback overrides an iOS on-the-fly transcode mtime (~UtcNow).
            var exifJpg = Path.Combine(dir.FullName, "transcoded.jpg");
            var exifCaptureUtc = new DateTime(2024, 3, 18, 6, 15, 20, DateTimeKind.Utc);
            WriteJpegWithExifDate(exifJpg, exifCaptureUtc);
            FileTimestamps.ApplyReceived(exifJpg, new FileTimestampSet(ModifiedUtc: DateTime.UtcNow));
            AssertSameSecond(File.GetCreationTimeUtc(exifJpg), exifCaptureUtc, "EXIF fallback CreationTimeUtc");
            AssertSameSecond(File.GetLastWriteTimeUtc(exifJpg), exifCaptureUtc, "EXIF fallback LastWriteTimeUtc");
            AssertSameSecond(File.GetLastAccessTimeUtc(exifJpg), exifCaptureUtc, "EXIF fallback LastAccessTimeUtc");

            // 5. QuickTime / MP4 moov -> mvhd creation_time extraction.
            var movFile = Path.Combine(dir.FullName, "clip.mov");
            var movCaptureUtc = new DateTime(2023, 12, 25, 14, 0, 5, DateTimeKind.Utc);
            await File.WriteAllBytesAsync(movFile, BuildMinimalMovWithMvhd(movCaptureUtc));
            FileTimestamps.ApplyReceived(movFile, default);
            AssertSameSecond(File.GetCreationTimeUtc(movFile), movCaptureUtc, "QuickTime mvhd CreationTimeUtc");
            AssertSameSecond(File.GetLastWriteTimeUtc(movFile), movCaptureUtc, "QuickTime mvhd LastWriteTimeUtc");
            AssertSameSecond(File.GetLastAccessTimeUtc(movFile), movCaptureUtc, "QuickTime mvhd LastAccessTimeUtc");

            // 6. Stored event JSON round-trip.
            var json = new JsonObject { ["sample.dat"] = new FileTimestampSet(cExpected, mExpected, aExpected).ToJson() };
            var roundTrip = FileTimestamps.ParseStoredEventTimes(json);
            if (!roundTrip.TryGetValue("sample.dat", out var rtSet))
                throw new InvalidOperationException("ParseStoredEventTimes missed entry");
            AssertSameSecond(rtSet.CreatedUtc!.Value, cExpected, "JSON ctime");
            AssertSameSecond(rtSet.ModifiedUtc!.Value, mExpected, "JSON mtime");
            AssertSameSecond(rtSet.AccessedUtc!.Value, aExpected, "JSON atime");

            Console.WriteLine("FileTimestamps self-test passed.");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
        finally { dir.Delete(recursive: true); }
    }

    static void AssertSameSecond(DateTime actualUtc, DateTime expectedUtc, string label)
    {
        if (Math.Abs((actualUtc - expectedUtc).TotalSeconds) > 1.5)
            throw new InvalidOperationException($"{label}: expected {expectedUtc:O}, got {actualUtc:O}");
    }

    static void WriteJpegWithExifDate(string path, DateTime captureUtc)
    {
        var pixels = new byte[4 * 4 * 3];
        var bmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Rgb24, null, pixels, 12);
        var meta = new BitmapMetadata("jpg");
        meta.SetQuery("/app1/ifd/exif/{ushort=36867}", captureUtc.ToString("yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));
        meta.SetQuery("/app1/ifd/exif/{ushort=36881}", "+00:00");
        var encoder = new JpegBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp, null, meta, null));
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(fs);
    }

    static byte[] BuildMinimalMovWithMvhd(DateTime captureUtc)
    {
        const ulong macEpochOffset = 2082844800UL;
        uint macSec = checked((uint)((ulong)new DateTimeOffset(captureUtc).ToUnixTimeSeconds() + macEpochOffset));
        // ftyp (20 bytes) + moov (8 + mvhd 32 = 40 bytes)
        var buf = new byte[60];
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0, 4), 20);
        "ftypqt  "u8.CopyTo(buf.AsSpan(4, 8));
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(20, 4), 40);
        "moov"u8.CopyTo(buf.AsSpan(24, 4));
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(28, 4), 32);
        "mvhd"u8.CopyTo(buf.AsSpan(32, 4));
        buf[36] = 0; // version 0
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(40, 4), macSec); // creation_time
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(44, 4), macSec); // modification_time
        return buf;
    }
}
