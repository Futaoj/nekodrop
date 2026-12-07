// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;

namespace NekoDrop;

/// <summary>
/// Shared drag-and-drop payload extractor for DragFloatWindow, MainWindow,
/// SendWindow, and RadarView:
///   1. Local files (FileDrop, blank entries filtered)
///   2. Browser-cached virtual files such as dragged webpage images
///      (FileGroupDescriptorW + FileContents via COM IStream/HGLOBAL,
///       skipping .url/.webloc shortcuts so link drags fall through to step 3)
///   3. Browser web URLs (UniformResourceLocatorW, text/x-moz-url,
///      UniformResourceLocator, or UnicodeText/Text)
/// CanDrop() inspects headers only and never reads FileContents or touches disk.
/// </summary>
static class DropData
{
    const int DescriptorSize = 592;       // sizeof(FILEDESCRIPTORW)
    const int AttrOffset = 36;            // dwFileAttributes
    const int NameOffset = 72;            // cFileName[260]
    const int NameBytes = 520;            // 260 * sizeof(WCHAR)
    const uint FileAttrDirectory = 0x10;
    const int MaxVirtualFiles = 16;
    const long MaxVirtualBytes = 64L * 1024 * 1024;

    static readonly Lazy<short> FileContentsFormat = new(() => unchecked((short)RegisterClipboardFormat("FileContents")));

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("ole32.dll")]
    static extern void ReleaseStgMedium(ref STGMEDIUM pmedium);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    static extern UIntPtr GlobalSize(IntPtr hMem);

    public static bool CanDrop(System.Windows.IDataObject data)
    {
        try
        {
            if (GetFileDrop(data).Length > 0) return true;
            if (ListVirtualFiles(data, out var tooMany).Count > 0 || tooMany) return true;
            return ExtractUrl(data) is not null;
        }
        catch (Exception) { return false; }
    }

    public static string[] ExtractForSend(System.Windows.IDataObject data)
    {
        var files = ExtractDropped(data, out var tooMany);
        if (tooMany)
            App.ShowSendError(new(SendProblemKind.TooManyAttachments, "", L.T("drop.tooManyTitle"),
                L.F("drop.tooManyLead", MaxVirtualFiles), L.T("drop.tooManyBody")));
        return files;
    }

    static string[] ExtractDropped(System.Windows.IDataObject data, out bool tooMany)
    {
        tooMany = false;
        try
        {
            var files = GetFileDrop(data);
            if (files.Length > 0) return files;

            var descriptors = ListVirtualFiles(data, out tooMany);
            if (tooMany) return [];
            var virtualFiles = ExtractVirtualFiles(data, descriptors);
            if (virtualFiles.Length > 0) return virtualFiles;

            if (ExtractUrl(data) is { } url) return [url];
        }
        catch (Exception) { }
        return [];
    }

    static string[] GetFileDrop(System.Windows.IDataObject data)
    {
        try
        {
            if (data.GetDataPresent(DataFormats.FileDrop)
                && data.GetData(DataFormats.FileDrop) is string[] files
                && files.Length > 0)
                return files.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray();
        }
        catch (Exception) { }
        return [];
    }

    static List<(int Index, string Name)> ListVirtualFiles(System.Windows.IDataObject data, out bool tooMany)
    {
        tooMany = false;
        var result = new List<(int Index, string Name)>();
        if (!data.GetDataPresent("FileGroupDescriptorW")) return result;
        var bytes = ReadSmallBytes(data.GetData("FileGroupDescriptorW"), 256 * 1024);
        if (bytes is null || bytes.Length < 4) return result;
        var count = BitConverter.ToInt32(bytes, 0);
        if (count <= 0) return result;
        tooMany = count > MaxVirtualFiles;
        if (tooMany) return result;
        for (int i = 0; i < count; i++)
        {
            var offset = 4 + i * DescriptorSize;
            if (offset + DescriptorSize > bytes.Length) break;
            var attrs = BitConverter.ToUInt32(bytes, offset + AttrOffset);
            if ((attrs & FileAttrDirectory) != 0) continue;
            var rawName = Encoding.Unicode.GetString(bytes, offset + NameOffset, NameBytes);
            var nul = rawName.IndexOf('\0');
            if (nul >= 0) rawName = rawName[..nul];
            var name = Path.GetFileName(rawName.Trim());
            if (string.IsNullOrEmpty(name)) continue;
            var ext = Path.GetExtension(name).ToLowerInvariant();
            // Browser address-bar and hyperlink drags carry a virtual .url shortcut;
            // skip it so we fall through to UniformResourceLocatorW and send a native URL.
            if (ext is ".url" or ".webloc") continue;
            result.Add((i, name));
        }
        return result;
    }

    static string[] ExtractVirtualFiles(System.Windows.IDataObject data, List<(int Index, string Name)> descriptors)
    {
        if (descriptors.Count == 0) return [];
        var saved = new List<string>(descriptors.Count);
        foreach (var (index, name) in descriptors)
        {
            var bytes = ReadVirtualContent(data, index);
            if (bytes is null || bytes.Length == 0) continue;
            var ext = Path.GetExtension(name);
            var stem = string.IsNullOrEmpty(ext) ? name : Path.GetFileNameWithoutExtension(name);
            if (string.IsNullOrEmpty(ext)) ext = Shell.PictureExtension(bytes);
            saved.Add(Shell.WriteShared(stem, "image", ext, bytes));
        }
        return [.. saved];
    }

    static byte[]? ReadVirtualContent(System.Windows.IDataObject data, int index)
    {
        if (data is System.Runtime.InteropServices.ComTypes.IDataObject com)
        {
            var fmt = new FORMATETC
            {
                cfFormat = FileContentsFormat.Value,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = index,
                tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL,
            };
            try
            {
                com.GetData(ref fmt, out var medium);
                try
                {
                    if (medium.tymed == TYMED.TYMED_ISTREAM && medium.unionmember != IntPtr.Zero)
                        return ReadComStream(medium.unionmember);
                    if (medium.tymed == TYMED.TYMED_HGLOBAL && medium.unionmember != IntPtr.Zero)
                        return ReadHGlobal(medium.unionmember);
                }
                finally { ReleaseStgMedium(ref medium); }
            }
            catch (Exception) { /* fall back to managed GetData below */ }
        }
        if (index == 0 && data.GetDataPresent("FileContents"))
            return ReadSmallBytes(data.GetData("FileContents"), MaxVirtualBytes);
        return null;
    }

    static byte[]? ReadComStream(IntPtr pStream)
    {
        var obj = Marshal.GetObjectForIUnknown(pStream);
        try
        {
            if (obj is not IStream stream) return null;
            using var ms = new MemoryStream();
            var buf = new byte[65536];
            var pcbRead = Marshal.AllocCoTaskMem(sizeof(int));
            try
            {
                while (true)
                {
                    stream.Read(buf, buf.Length, pcbRead);
                    var read = Marshal.ReadInt32(pcbRead);
                    if (read <= 0) break;
                    if (ms.Length + read > MaxVirtualBytes) return null;
                    ms.Write(buf, 0, read);
                }
            }
            finally { Marshal.FreeCoTaskMem(pcbRead); }
            return ms.ToArray();
        }
        finally { Marshal.ReleaseComObject(obj); }
    }

    static byte[]? ReadHGlobal(IntPtr hGlobal)
    {
        var size = (long)GlobalSize(hGlobal);
        if (size <= 0 || size > MaxVirtualBytes) return null;
        var ptr = GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(ptr, bytes, 0, (int)size);
            return bytes;
        }
        finally { GlobalUnlock(hGlobal); }
    }

    static string? ExtractUrl(System.Windows.IDataObject data)
    {
        foreach (var (fmt, enc) in new[]
                 {
                     ("UniformResourceLocatorW", Encoding.Unicode),
                     ("text/x-moz-url", Encoding.Unicode),
                     ("UniformResourceLocator", Encoding.UTF8),
                     (DataFormats.UnicodeText, Encoding.Unicode),
                     (DataFormats.Text, Encoding.UTF8),
                 })
        {
            try
            {
                if (!data.GetDataPresent(fmt)) continue;
                var raw = data.GetData(fmt);
                string? text = raw as string;
                if (text is null && ReadSmallBytes(raw, 64 * 1024) is { Length: > 0 } bytes)
                {
                    var effective = enc == Encoding.Unicode && !bytes.Contains((byte)0) ? Encoding.UTF8 : enc;
                    text = effective.GetString(bytes);
                }
                if (string.IsNullOrEmpty(text)) continue;
                var line = text.Split(['\r', '\n', '\0'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                               .FirstOrDefault();
                if (SendRules.IsSendableUrl(line)) return line;
            }
            catch (Exception) { }
        }
        return null;
    }

    static byte[]? ReadSmallBytes(object? raw, long maxBytes)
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

    public static int SelfTest()
    {
        static MemoryStream DescriptorStream(params (string Name, uint Attrs)[] entries)
        {
            var buf = new byte[4 + entries.Length * DescriptorSize];
            BitConverter.TryWriteBytes(buf.AsSpan(0, 4), entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                var off = 4 + i * DescriptorSize;
                BitConverter.TryWriteBytes(buf.AsSpan(off + AttrOffset, 4), entries[i].Attrs);
                var nameBytes = Encoding.Unicode.GetBytes(entries[i].Name);
                Array.Copy(nameBytes, 0, buf, off + NameOffset, Math.Min(nameBytes.Length, NameBytes - 2));
            }
            return new MemoryStream(buf);
        }

        // 1. Repeated CanDrop + ExtractDropped on UniformResourceLocatorW (no MemoryStream EOF drift).
        var urlObj = new DataObject();
        urlObj.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("https://www.apple.com/\0")));
        if (!CanDrop(urlObj) || !CanDrop(urlObj)) throw new Exception("UniformResourceLocatorW CanDrop failed");
        var u1 = ExtractDropped(urlObj, out _);
        if (u1.Length != 1 || u1[0] != "https://www.apple.com/") throw new Exception("UniformResourceLocatorW extract failed");

        // 2. Virtual .url shortcut is skipped so native URL wins.
        var shortcutObj = new DataObject();
        shortcutObj.SetData("FileGroupDescriptorW", DescriptorStream(("Apple.url", 0)));
        shortcutObj.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("https://www.apple.com\0")));
        if (!CanDrop(shortcutObj)) throw new Exception("virtual .url + URL CanDrop failed");
        var u2 = ExtractDropped(shortcutObj, out _);
        if (u2.Length != 1 || u2[0] != "https://www.apple.com") throw new Exception("virtual .url should fall through to native URL");

        // 3. Dragged webpage image: virtual PNG bytes extracted to temp file (with magic extension).
        var fakePng = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };
        var imgObj = new DataObject();
        imgObj.SetData("FileGroupDescriptorW", DescriptorStream(("photo", 0)));
        imgObj.SetData("FileContents", new MemoryStream(fakePng));
        imgObj.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("https://cdn.example.com/photo\0")));
        if (!CanDrop(imgObj)) throw new Exception("virtual image CanDrop failed");
        var u3 = ExtractDropped(imgObj, out _);
        if (u3.Length != 1 || !File.Exists(u3[0]) || !u3[0].EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new Exception("virtual image extraction failed");
        try
        {
            if (!File.ReadAllBytes(u3[0]).SequenceEqual(fakePng)) throw new Exception("virtual image bytes mismatch");
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(u3[0])!, true); } catch (Exception) { } }

        // 4. Reject non-http(s) URLs.
        var badObj = new DataObject();
        badObj.SetData("UniformResourceLocatorW", new MemoryStream(Encoding.Unicode.GetBytes("edge://settings\0")));
        if (CanDrop(badObj) || ExtractDropped(badObj, out _).Length != 0) throw new Exception("edge:// URL should be rejected");

        var many = new DataObject();
        many.SetData("FileGroupDescriptorW", DescriptorStream(Enumerable.Range(0, MaxVirtualFiles + 1)
            .Select(i => ($"attachment-{i}.pdf", 0u)).ToArray()));
        if (!CanDrop(many) || ExtractDropped(many, out var tooMany).Length != 0 || !tooMany)
            throw new Exception("An oversized virtual drop must be rejected as a whole");

        Console.WriteLine("PASS DropData self-test (virtual cached image, .url skip, browser URLs, non-http rejection)");
        return 0;
    }
}
