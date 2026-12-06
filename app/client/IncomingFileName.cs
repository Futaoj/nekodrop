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
        var leaf = Path.GetFileName(name.Replace('\\', '/'));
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
