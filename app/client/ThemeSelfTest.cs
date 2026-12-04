// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace NekoDrop;

/// <summary>
/// Offline verification of the generalized theme engine: built-in .nekotheme
/// resources, custom .nekotheme validation, token/brush resolution, and
/// install/uninstall round-trip.
/// </summary>
internal static class ThemeSelfTest
{
    static readonly string[] RequiredKeys =
    [
        "Accent", "AccentSubtle", "OnAccent", "Mica", "MicaSolid", "MicaAlt",
        "Card", "CardHover", "DialogSurface", "RadarBg", "Border", "BorderStrong",
        "Text", "Text2", "Text3", "Success", "SuccessBg", "Warn", "WarnBg",
        "Declined", "Failed", "FailedText", "Error", "ErrorBg",
        "AccentText", "TextSecondary", "Window", "CardStroke", "Divider", "DropWell",
        "Caution", "Critical", "Sending", "Asking", "AskingBg", "AskDisc", "SendDisc",
        "Frame", "BubbleFrame", "Halftone", "Stripe",
        "WarnPillBg", "WarnPillFg", "WarnIconBg", "WarnGlyphFill", "WarnGlyphStroke", "WarnBadgeFill", "WarnBadgeGlyph",
        "ConfirmPillBg", "ConfirmPillFg", "ConfirmTriangleFill", "ConfirmTriangleStroke", "ConfirmTriangleGlyph",
        "TrayOpenItemBg", "FloatPillBg", "FloatCardBg",
        "RelayColor1", "RelayColor2", "RelayColor3", "RelayColor4",
        "SkinOnly", "SkinLine", "SkinCardBorder", "SkinStroke", "SkinOutline", "SkinOutlineStroke",
        "UiFont", "IconFont",
    ];

    internal static int Run()
    {
        var failed = 0;
        void Check(string name, bool ok)
        {
            if (ok) return;
            Console.Error.WriteLine("FAIL " + name);
            failed++;
        }

        // 1. All 8 built-in themes load from embedded .nekotheme manifests.
        var builtIns = Theme.BuiltInThemes;
        var expectedIds = new[] { "", "colourful", "blue", "indigo", "teal", "rose", "ink", "comic" };
        Check("built-in count is 8", builtIns.Count == expectedIds.Length);
        foreach (var id in expectedIds)
            Check($"built-in '{id}' present", builtIns.Any(t => t.Id == id));

        // 2. Every built-in theme builds cleanly (light and dark) with every required resource key.
        foreach (var t in builtIns)
        {
            foreach (var dark in new[] { false, true })
            {
                var rd = Theme.Build(t, forceDark: dark);
                foreach (var key in RequiredKeys)
                    Check($"built-in '{t.Id}' (dark={dark}) has '{key}'", rd.Contains(key) && rd[key] is not null);
                Check($"built-in '{t.Id}' swatch builds", Theme.Swatch(t, dark) is not null);
            }
        }

        // 3. Built-in parity checks for ink & comic (driven purely by .nekotheme manifests).
        var inkRd = Theme.Build("ink", forceDark: true);
        Check("ink forces light mode", !Theme.Current.Dark);
        Check("ink uses framed skin", Theme.Current.UseFramedSkin && Theme.Current.UseCatMark && !Theme.Current.UseMica);
        Check("ink shadow scale is 0", Theme.Current.ShadowScale == 0.0);
        Check("ink halftone is DrawingBrush", inkRd["Halftone"] is DrawingBrush);
        Check("ink confirm triangle is white", inkRd["ConfirmTriangleFill"] is SolidColorBrush b1 && b1.Color == Color.FromRgb(0xFF, 0xFF, 0xFF));

        var comicRd = Theme.Build("comic", forceDark: true);
        Check("comic forces light mode", !Theme.Current.Dark);
        Check("comic radar is LinearGradientBrush", comicRd["RadarBg"] is LinearGradientBrush);
        Check("comic stripe is LinearGradientBrush", comicRd["Stripe"] is LinearGradientBrush);
        Check("comic confirm triangle is yellow", comicRd["ConfirmTriangleFill"] is SolidColorBrush b2 && b2.Color == Color.FromRgb(0xF4, 0xB7, 0x40));

        var blueDark = Theme.Build("blue", forceDark: true);
        Check("blue dark uses mica", Theme.Current.UseMica && Theme.Current.Dark && !Theme.Current.UseFramedSkin);
        Check("blue dark accent matches #4CC2FF", blueDark["Accent"] is SolidColorBrush b3 && b3.Color == Color.FromRgb(0x4C, 0xC2, 0xFF));

        // 4. Custom dual-mode .nekotheme parsing, @Token references, complex brushes, and auto-propagation.
        const string customJson = """
            {
              "schemaVersion": 1,
              "id": "matcha-test",
              "name": { "zh": "抹茶测试", "en": "Matcha Test" },
              "description": "Custom theme self-test",
              "author": "selftest",
              "version": "1.0.0",
              "base": "framed",
              "mode": "auto",
              "backdrop": "solid",
              "brandMark": "cat",
              "shadowScale": 0.25,
              "swatch": ["#5B8C5A", "#D9E8D4"],
              "metrics": { "skinLine": 1.25, "skinCardBorder": "1.25,1.25,1.25,3" },
              "colors": {
                "Accent": "#5B8C5A",
                "Halftone": { "type": "dots", "color": "@Accent:0.25", "spacing": 8, "radius": 1.2 }
              },
              "light": {
                "Window": "#F5F9F2",
                "Card": "#FFFFFF",
                "Text": "#1D2B1F"
              },
              "dark": {
                "Window": "#162018",
                "Card": "#1F2D22",
                "Text": "#E8F3EA"
              },
              "relayPalette": ["@Accent", "#2F6FED", "#E5383B", "#F4B740"]
            }
            """;
        Check("custom theme parses", Theme.TryParse(customJson, allowBuiltInId: false, out var customDef, out var parseErr) && customDef is not null);
        if (customDef is not null)
        {
            var rdDark = Theme.Build(customDef, forceDark: true);
            Check("custom auto theme resolves dark", Theme.Current.Dark && !Theme.Current.UseMica && Theme.Current.ShadowScale == 0.25);
            Check("custom dark Window applied", rdDark["Window"] is SolidColorBrush wb && wb.Color == Color.FromRgb(0x16, 0x20, 0x18));
            Check("custom Accent propagated to AccentText", rdDark["AccentText"] is SolidColorBrush at && at.Color == Color.FromRgb(0x5B, 0x8C, 0x5A));
            Check("custom dots halftone built", rdDark["Halftone"] is DrawingBrush);
            Check("custom swatch bands built", Theme.Swatch(customDef, true) is LinearGradientBrush);
            foreach (var key in RequiredKeys)
                Check($"custom theme has '{key}'", rdDark.Contains(key) && rdDark[key] is not null);
        }

        // 5. Validation guards reject bad themes cleanly.
        Check("reserved id rejected", !Theme.TryParse(customJson.Replace("matcha-test", "comic"), allowBuiltInId: false, out _, out _));
        Check("bad schema rejected", !Theme.TryParse(customJson.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99"), allowBuiltInId: false, out _, out _));
        Check("bad id chars rejected", !Theme.TryParse(customJson.Replace("matcha-test", "../evil"), allowBuiltInId: false, out _, out _));
        Check("bad hex rejected", !Theme.TryParse(customJson.Replace("#5B8C5A", "not-a-color"), allowBuiltInId: false, out _, out _));
        Check("IsThemeFile matches extensions", Theme.IsThemeFile("foo.nekotheme") && Theme.IsThemeFile("bar.NEKOTHEME.JSON") && !Theme.IsThemeFile("photo.png"));

        // 6. Install -> Reload -> Find -> Uninstall round-trip in an isolated temp directory.
        var tempDir = Path.Combine(Path.GetTempPath(), "nekodrop-theme-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var srcFile = Path.Combine(tempDir, "incoming.nekotheme");
            var storeDir = Path.Combine(tempDir, "store");
            File.WriteAllText(srcFile, customJson, new UTF8Encoding(false));
            Check("TryInstallFile succeeds", Theme.TryInstallFile(srcFile, out var installed, out _, storeDir) && installed?.Id == "matcha-test");
            Check("installed theme discoverable in CustomThemes", Theme.CustomThemes.Any(t => t.Id == "matcha-test"));
            Check("UninstallCustom removes theme", Theme.UninstallCustom("matcha-test", storeDir));
            Check("uninstalled theme gone", Theme.CustomThemes.All(t => t.Id != "matcha-test"));
            Check("UninstallCustom refuses built-in", !Theme.UninstallCustom("comic", storeDir));
        }
        finally
        {
            Theme.ReloadCustomThemes();
            try { Directory.Delete(tempDir, recursive: true); } catch (Exception) { }
        }

        Console.WriteLine(failed == 0 ? "theme-selftest: OK" : $"theme-selftest: {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Validates a single .nekotheme file on disk and tests building its light/dark dictionaries.</summary>
    internal static int ValidateFile(string path)
    {
        if (!Theme.TryPreviewFile(path, out var def, out var err) || def is null)
        {
            Console.Error.WriteLine($"INVALID: {err}");
            return 1;
        }
        foreach (var dark in new[] { false, true })
        {
            var rd = Theme.Build(def, forceDark: dark);
            foreach (var key in RequiredKeys)
            {
                if (!rd.Contains(key) || rd[key] is null)
                {
                    Console.Error.WriteLine($"INVALID: missing resolved token '{key}' (dark={dark})");
                    return 1;
                }
            }
            if (Theme.Swatch(def, dark) is null)
            {
                Console.Error.WriteLine($"INVALID: swatch failed to build (dark={dark})");
                return 1;
            }
        }
        Console.WriteLine($"OK: {def.Id} ({def.DisplayName("en")}, base={def.BaseSkin}, mode={def.Mode})");
        return 0;
    }
}
