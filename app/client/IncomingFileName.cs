// SPDX-License-Identifier: GPL-2.0-only
using System.IO;

namespace NekoDrop;

internal static class IncomingFileName
{
    // Leave room for collision suffixes and temporary file suffixes.
    const int MaxLength = 200;
    static readonly HashSet<string> DeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
    };

    internal static string Sanitize(string name, string fallback = "file")
    {
        var raw = Path.GetFileName(name.Replace('\\', '/')).Normalize();
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            var cat = char.GetUnicodeCategory(ch);
            // Strip control characters and Unicode format/Bidi overrides (e.g. U+202E RLO spoofing).
            if (cat is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format)
                continue;
            sb.Append(ch);
        }
        var leaf = sb.ToString();
        foreach (var invalid in Path.GetInvalidFileNameChars()) leaf = leaf.Replace(invalid, '_');
        leaf = leaf.Trim().TrimEnd(' ', '.');
        if (string.IsNullOrWhiteSpace(leaf)) return fallback;

        if (leaf.Length > MaxLength - 1)
        {
            var extension = Path.GetExtension(leaf);
            if (extension.Length > 50) extension = "";
            var cut = MaxLength - 1 - extension.Length;
            if (char.IsHighSurrogate(leaf[cut - 1])) cut--;
            leaf = leaf[..cut].TrimEnd(' ', '.') + extension;
        }

        var stem = leaf.Split('.', 2)[0].TrimEnd(' ');
        if (DeviceNames.Contains(stem) ||
            (stem.Length == 4 && "123456789¹²³".Contains(stem[3]) &&
             (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ||
              stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))))
            return "_" + leaf;
        return leaf;
    }
}
