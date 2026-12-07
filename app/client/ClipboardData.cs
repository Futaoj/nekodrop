// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NekoDrop;

/// <summary>
/// Explicit clipboard paste helper (Ctrl+V / Paste button) without any
/// background clipboard monitoring:
///   1. Copied files (FileDrop, blank entries filtered)
///   2. Copied image / screenshot (raw PNG stream or BitmapSource -> temp .png)
///   3. Pure single http(s) URL (sent natively on AirDrop / LocalSend / Quick Share)
///   4. Plain or mixed text (preserved verbatim as UTF-8 .txt)
/// </summary>
static class ClipboardData
{
    const long MaxImageBytes = 64L * 1024 * 1024;

    /// <summary>
    /// Lightweight format-only check for enabling the Paste button when a window
    /// opens or activates (never reads clipboard content or listens in the background).
    /// </summary>
    public static bool CanPaste()
    {
        try
        {
            return Clipboard.ContainsFileDropList()
                || Clipboard.ContainsImage()
                || Clipboard.ContainsText();
        }
        catch (Exception) { return false; }
    }

    public static string[] ExtractClipboard()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null) return [];
            BitmapSource? image = null;
            if (!data.GetDataPresent(DataFormats.FileDrop) && !data.GetDataPresent("PNG") && Clipboard.ContainsImage())
                try { image = Clipboard.GetImage(); } catch (Exception) { }
            return ExtractClipboardData(data, image);
        }
        catch (Exception) { return []; }
    }

    internal static string[] ExtractClipboardData(IDataObject data, BitmapSource? image = null)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop)
                && data.GetData(DataFormats.FileDrop) is string[] files
                && files.Length > 0)
            {
                var valid = files.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
                if (valid.Length > 0) return valid;
            }

            if (data.GetDataPresent("PNG")
                && ReadBytes(data.GetData("PNG"), MaxImageBytes) is { Length: > 0 } pngBytes)
                return [Shell.WriteShared("clipboard", "image", ".png", pngBytes)];

            if (image is not null)
            {
                var encoded = EncodePng(image);
                if (encoded is { Length: > 0 })
                    return [Shell.WriteShared("clipboard", "image", ".png", encoded)];
            }

            string? text = null;
            if (data.GetDataPresent(DataFormats.UnicodeText)) text = data.GetData(DataFormats.UnicodeText) as string;
            else if (data.GetDataPresent(DataFormats.Text)) text = data.GetData(DataFormats.Text) as string;
            if (!string.IsNullOrWhiteSpace(text))
            {
                var trimmed = text.Trim();
                if (SendRules.IsSendableUrl(trimmed)) return [trimmed];
                var title = FirstNonEmptyLine(text, 36);
                return [Shell.WriteShared(title, "text", ".txt", Encoding.UTF8.GetBytes(text))];
            }
        }
        catch (Exception) { }
        return [];
    }

    static byte[]? ReadBytes(object? raw, long maxBytes)
    {
        if (raw is byte[] arr) return arr.Length <= maxBytes ? arr : null;
        if (raw is MemoryStream ms) return ms.Length <= maxBytes ? ms.ToArray() : null;
        if (raw is Stream s)
        {
            try
            {
                if (s.CanSeek) s.Position = 0;
                using var copy = new MemoryStream();
                var buf = new byte[16384];
                int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (copy.Length + n > maxBytes) return null;
                    copy.Write(buf, 0, n);
                }
                return copy.ToArray();
            }
            catch (Exception) { return null; }
        }
        return null;
    }

    static byte[]? EncodePng(BitmapSource image)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(RepairClipboardBitmapAlpha(image)));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.Length <= MaxImageBytes ? ms.ToArray() : null;
        }
        catch (Exception) { return null; }
    }

    static BitmapSource RepairClipboardBitmapAlpha(BitmapSource image)
    {
        if (image.Format != PixelFormats.Bgra32 && image.Format != PixelFormats.Pbgra32)
            return image;

        // A legacy 32-bit clipboard bitmap may have RGB values and an unused
        // fourth byte. WPF can expose those bytes as a completely transparent image.
        var stride = checked(image.PixelWidth * 4);
        var row = new byte[stride];
        var hasColor = false;
        for (var y = 0; y < image.PixelHeight; y++)
        {
            image.CopyPixels(new Int32Rect(0, y, image.PixelWidth, 1), row, stride, 0);
            for (var x = 0; x < stride; x += 4)
            {
                if (row[x + 3] != 0) return image;
                hasColor |= (row[x] | row[x + 1] | row[x + 2]) != 0;
            }
        }
        if (!hasColor) return image;

        var pixels = new byte[checked(stride * image.PixelHeight)];
        image.CopyPixels(pixels, stride, 0);
        return BitmapSource.Create(image.PixelWidth, image.PixelHeight, image.DpiX, image.DpiY,
            PixelFormats.Bgr32, null, pixels, stride);
    }

    static string FirstNonEmptyLine(string text, int maxLen)
    {
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            return line.Length > maxLen ? line[..maxLen].Trim() : line;
        }
        return "text";
    }

    public static int SelfTest()
    {
        // 1. FileDrop
        var clipFiles = new DataObject();
        clipFiles.SetData(DataFormats.FileDrop, new[] { @"C:\a.png", " ", @"C:\b.pdf" });
        var c0 = ExtractClipboardData(clipFiles);
        if (c0.Length != 2 || c0[0] != @"C:\a.png" || c0[1] != @"C:\b.pdf")
            throw new Exception("clipboard FileDrop failed");

        // 2. Pure URL stays native URL
        var clipUrl = new DataObject();
        clipUrl.SetData(DataFormats.UnicodeText, "  https://github.com/zheznanohana/nekodrop  ");
        var c1 = ExtractClipboardData(clipUrl);
        if (c1.Length != 1 || c1[0] != "https://github.com/zheznanohana/nekodrop")
            throw new Exception("clipboard pure URL failed");

        // 3. Mixed text+URL preserves full verbatim text as .txt
        var clipMixed = new DataObject();
        var mixedText = "https://example.org/doc\r\nMeeting notes";
        clipMixed.SetData(DataFormats.UnicodeText, mixedText);
        var c2 = ExtractClipboardData(clipMixed);
        if (c2.Length != 1 || !File.Exists(c2[0]) || !c2[0].EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            throw new Exception("clipboard mixed text failed");
        try
        {
            if (File.ReadAllText(c2[0], Encoding.UTF8) != mixedText) throw new Exception("clipboard mixed text mismatch");
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(c2[0])!, true); } catch (Exception) { } }

        // 4. Explicit PNG bytes take priority over text and keep their alpha.
        using var png = new MemoryStream();
        var pngEncoder = new PngBitmapEncoder();
        pngEncoder.Frames.Add(BitmapFrame.Create(
            BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 12, 34, 56, 0 }, 4)));
        pngEncoder.Save(png);
        var rawPng = png.ToArray();
        var clipPng = new DataObject();
        clipPng.SetData("PNG", png);
        clipPng.SetData(DataFormats.UnicodeText, "https://ignored-when-png-present.example");
        var c3 = ExtractClipboardData(clipPng);
        if (c3.Length != 1 || !File.Exists(c3[0]) || !c3[0].EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new Exception("clipboard PNG stream failed");
        try
        {
            if (!File.ReadAllBytes(c3[0]).SequenceEqual(rawPng)) throw new Exception("clipboard PNG bytes mismatch");
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(c3[0])!, true); } catch (Exception) { } }

        // A screenshot can have RGB data but no initialized alpha bytes.
        CheckBitmapPaste(PixelFormats.Bgra32, [17, 29, 41, 0, 51, 63, 75, 0],
            [17, 29, 41, 255, 51, 63, 75, 255]);
        CheckBitmapPaste(PixelFormats.Pbgra32, [17, 29, 41, 0, 51, 63, 75, 0],
            [17, 29, 41, 255, 51, 63, 75, 255]);
        // A real alpha channel must survive, including invisible pixels on the first row.
        CheckBitmapPaste(PixelFormats.Bgra32, [0, 0, 0, 0, 51, 63, 75, 128],
            [0, 0, 0, 0, 51, 63, 75, 128]);
        CheckBitmapPaste(PixelFormats.Bgra32, [0, 0, 0, 0, 0, 0, 0, 0],
            [0, 0, 0, 0, 0, 0, 0, 0]);

        Console.WriteLine("PASS ClipboardData self-test (FileDrop, pure URL, verbatim mixed text, raw PNG, BitmapSource)");
        return 0;
    }

    static void CheckBitmapPaste(PixelFormat format, byte[] pixels, byte[] expected)
    {
        var bitmap = BitmapSource.Create(1, 2, 96, 96, format, null, pixels, 4);
        var files = ExtractClipboardData(new DataObject(), bitmap);
        if (files.Length != 1 || !files[0].EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new Exception("clipboard BitmapSource encode failed");
        try
        {
            using var stream = File.OpenRead(files[0]);
            var frame = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            var decoded = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var actual = new byte[expected.Length];
            decoded.CopyPixels(actual, 4, 0);
            if (!actual.SequenceEqual(expected))
                throw new Exception($"clipboard pixels changed: {Convert.ToHexString(actual)}, expected {Convert.ToHexString(expected)}");
        }
        finally { Directory.Delete(Path.GetDirectoryName(files[0])!, true); }
    }
}
