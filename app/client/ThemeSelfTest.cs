// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NekoDrop;

/// <summary>
/// Offline verification of Theme Pack v2: built-in .nekotheme manifests (including
/// macos + sandboxed styles.xaml), ZIP packs with custom art assets, XAML sandbox
/// security guards, and install/uninstall round-trips.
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
        "Frame", "BubbleFrame", "Halftone", "Stripe", "GlassHighlight", "WindowOverlay",
        "WarnPillBg", "WarnPillFg", "WarnIconBg", "WarnGlyphFill", "WarnGlyphStroke", "WarnBadgeFill", "WarnBadgeGlyph",
        "ConfirmPillBg", "ConfirmPillFg", "ConfirmTriangleFill", "ConfirmTriangleStroke", "ConfirmTriangleGlyph",
        "TrayOpenItemBg", "FloatPillBg", "FloatCardBg",
        "RelayColor1", "RelayColor2", "RelayColor3", "RelayColor4",
        "SkinOnly", "SkinLine", "SkinCardBorder", "SkinStroke", "SkinOutline", "SkinOutlineStroke",
        "CardRadius", "DialogRadius", "PopupRadius", "ButtonRadius", "InputRadius",
        "SegmentRadius", "MenuItemRadius", "ButtonBorderThickness", "ButtonPadding", "CardPadding",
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

        // 1. All 9 built-in themes load from embedded .nekotheme (+ optional .styles.xaml) resources.
        var builtIns = Theme.BuiltInThemes;
        var expectedIds = new[] { "", "colourful", "blue", "indigo", "teal", "rose", "ink", "comic", "macos" };
        Check($"built-in count is {expectedIds.Length}", builtIns.Count == expectedIds.Length);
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

        // 3. Built-in parity checks for ink, comic, blue, and macos v2 showcase.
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

        var macLight = Theme.Build("macos", forceDark: false);
        Check("macos light chrome is macos+acrylic", Theme.Current.TitleBarStyle == "macos" && Theme.Current.BackdropMode == "acrylic" && !Theme.Current.Dark);
        Check("macos loads sandboxed styles.xaml", Theme.Current.HasStyleOverlay && Theme.CurrentStyleOverlay is not null);
        Check("macos overrides TrayMenuItem & WinToggle", Theme.CurrentStyleOverlay is { } mo && mo.Contains("TrayMenuItem") && mo.Contains("WinToggle") && mo.Contains("WinPrimary"));
        Check("macos radar is RadialGradientBrush", macLight["RadarBg"] is RadialGradientBrush);
        Check("macos buttonRadius is 14", macLight["ButtonRadius"] is CornerRadius br && br.TopLeft == 14);
        var macDark = Theme.Build("macos", forceDark: true);
        Check("macos supports dark mode", Theme.Current.Dark && macDark["Accent"] is SolidColorBrush md && md.Color == Color.FromRgb(0x0A, 0x84, 0xFF));

        // 4. ZIP .nekotheme pack with real PNG art assets + sandboxed styles.xaml referencing asset://
        var samplePng = MakeSamplePng(16, 16, Color.FromRgb(0x4A, 0x7C, 0x59));
        var phonePng = MakeSamplePng(16, 16, Color.FromRgb(0x2F, 0x6F, 0xED));
        const string zipManifest = """
            {
              "schemaVersion": 2,
              "id": "pixel-art-pack",
              "name": { "zh": "像素艺术测试包", "en": "Pixel Art Pack" },
              "author": "selftest",
              "version": "2.0.0",
              "base": "fluent",
              "mode": "dark",
              "chrome": { "titleBar": "macos", "backdrop": "solid", "corners": "square" },
              "geometry": { "cardRadius": 0, "buttonRadius": 0, "inputRadius": 0 },
              "swatch": ["#FF6B6B", "#4ECDC4"],
              "art": {
                "brandMark": "asset://brand.png",
                "hubIcon": "asset://hub.png",
                "windowBackground": { "src": "asset://bg.png", "stretch": "UniformToFill", "opacity": 0.25 },
                "radarOverlay": { "src": "asset://bg.png", "stretch": "Uniform", "opacity": 0.4 },
                "devices": {
                  "phone": "asset://devices/phone.png",
                  "default": "asset://brand.png"
                }
              },
              "colors": {
                "Accent": "#FF6B6B",
                "Window": "#14161F",
                "Card": "#1E2230",
                "DialogSurface": "#23283A",
                "Text": "#F8F9FA",
                "RadarBg": { "type": "image", "src": "asset://bg.png", "stretch": "UniformToFill", "opacity": 0.3 }
              }
            }
            """;
        const string zipStyles = """
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Style x:Key="WinButton" TargetType="Button">
                <Setter Property="Foreground" Value="{DynamicResource Text}"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="Button">
                      <Border CornerRadius="0" BorderBrush="{DynamicResource Accent}" BorderThickness="2" Padding="8,4">
                        <Border.Background>
                          <ImageBrush ImageSource="asset://bg.png" Opacity="0.25"/>
                        </Border.Background>
                        <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                      </Border>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
            </ResourceDictionary>
            """;
        var zipBytes = BuildZip(new Dictionary<string, byte[]>
        {
            ["theme.json"] = Encoding.UTF8.GetBytes(zipManifest),
            ["styles.xaml"] = Encoding.UTF8.GetBytes(zipStyles),
            ["assets/brand.png"] = samplePng,
            ["assets/hub.png"] = samplePng,
            ["assets/bg.png"] = samplePng,
            ["assets/devices/phone.png"] = phonePng,
        });
        Check("ZIP theme pack parses", Theme.TryParseZipPack(zipBytes, allowBuiltInId: false, out var zipDef, out var zipErr) && zipDef is not null);
        if (zipDef is not null)
        {
            var rdZip = Theme.Build(zipDef);
            Check("ZIP theme applies square corners & macos chrome", Theme.Current.WindowCorners == "square" && Theme.Current.TitleBarStyle == "macos");
            Check("ZIP theme resolves art slots", Theme.CurrentArt.BrandMark is not null && Theme.CurrentArt.HubIcon is not null && Theme.CurrentArt.WindowBackground is not null && Theme.CurrentArt.RadarOverlay is not null);
            Check("ZIP theme resolves device icons", Theme.CurrentArt.DeviceIcon("phone") is not null && Theme.CurrentArt.DeviceIcon("laptop") is not null);
            Check("ZIP theme loads styles.xaml with asset://", Theme.Current.HasStyleOverlay && Theme.CurrentStyleOverlay is { } zo && zo.Contains("WinButton"));
            Check("ZIP theme RadarBg is ImageBrush", rdZip["RadarBg"] is ImageBrush);
            Check("ZIP theme exposes ThemeAsset:brand.png", rdZip["ThemeAsset:brand.png"] is ImageSource);
            foreach (var key in RequiredKeys)
                Check($"ZIP theme has '{key}'", rdZip.Contains(key) && rdZip[key] is not null);
        }

        // 5. XAML sandbox security tests: every exploit/gadget vector MUST be rejected.
        var emptyAssets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attacks = new (string Name, string Xaml)[]
        {
            ("ObjectDataProvider", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><ObjectDataProvider x:Key="p"/></ResourceDictionary>"""),
            ("arbitrary clr-namespace", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:d="clr-namespace:System.Diagnostics;assembly=System"><Style TargetType="Button"/></ResourceDictionary>"""),
            ("x:Code", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><x:Code>void f(){}</x:Code></ResourceDictionary>"""),
            ("x:Class", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Class="Evil.Type"/>"""),
            ("x:Static", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Style x:Key="S" TargetType="Button"><Setter Property="Content" Value="{x:Static SystemParameters.PrimaryScreenWidth}"/></Style></ResourceDictionary>"""),
            ("MergedDictionaries", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"><ResourceDictionary.MergedDictionaries/></ResourceDictionary>"""),
            ("external http image", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Style x:Key="S" TargetType="Button"><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Image Source="https://evil.example/x.png"/></ControlTemplate></Setter.Value></Setter></Style></ResourceDictionary>"""),
            ("missing asset ref", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Style x:Key="S" TargetType="Button"><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Image Source="asset://missing.png"/></ControlTemplate></Setter.Value></Setter></Style></ResourceDictionary>"""),
            ("event handler attr", """<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Style x:Key="S" TargetType="Button"><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><ToggleButton Click="Pwn"/></ControlTemplate></Setter.Value></Setter></Style></ResourceDictionary>"""),
            ("DTD entity", """<!DOCTYPE foo [<!ENTITY xxe "bar">]><ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"/>"""),
        };
        foreach (var (name, xaml) in attacks)
            Check($"sandbox blocks {name}", !ThemeXamlSandbox.TrySanitize(xaml, emptyAssets, out _, out _));

        // 6. Manifest & ZIP path validation guards.
        Check("reserved id 'macos' rejected", !Theme.TryParse(zipManifest.Replace("pixel-art-pack", "macos"), allowBuiltInId: false, out _, out _));
        Check("bad schema rejected", !Theme.TryParse(zipManifest.Replace("\"schemaVersion\": 2", "\"schemaVersion\": 99"), allowBuiltInId: false, out _, out _));
        Check("bad id chars rejected", !Theme.TryParse(zipManifest.Replace("pixel-art-pack", "../evil"), allowBuiltInId: false, out _, out _));
        var evilZip = BuildZip(new Dictionary<string, byte[]>
        {
            ["theme.json"] = Encoding.UTF8.GetBytes(zipManifest),
            ["../escape.txt"] = Encoding.UTF8.GetBytes("nope"),
        });
        Check("ZIP path traversal rejected", !Theme.TryParseZipPack(evilZip, allowBuiltInId: false, out _, out _));
        Check("IsThemeFile matches extensions", Theme.IsThemeFile("foo.nekotheme") && Theme.IsThemeFile("bar.NEKOTHEME.JSON") && !Theme.IsThemeFile("photo.png"));

        // 7. Install -> Reload -> Find -> Uninstall round-trip for a ZIP pack.
        var tempDir = Path.Combine(Path.GetTempPath(), "nekodrop-theme-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var srcZip = Path.Combine(tempDir, "incoming-pack.nekotheme");
            var storeDir = Path.Combine(tempDir, "store");
            File.WriteAllBytes(srcZip, zipBytes);
            Check("TryInstallFile (ZIP) succeeds", Theme.TryInstallFile(srcZip, out var installed, out _, storeDir) && installed?.Id == "pixel-art-pack" && installed.IsPack);
            Check("installed ZIP theme in CustomThemes", Theme.CustomThemes.Any(t => t.Id == "pixel-art-pack"));
            Check("UninstallCustom removes ZIP theme", Theme.UninstallCustom("pixel-art-pack", storeDir));
            Check("uninstalled ZIP theme gone", Theme.CustomThemes.All(t => t.Id != "pixel-art-pack"));
            Check("UninstallCustom refuses built-in macos", !Theme.UninstallCustom("macos", storeDir));
        }
        finally
        {
            Theme.ReloadCustomThemes();
            try { Directory.Delete(tempDir, recursive: true); } catch (Exception) { }
        }

        // #298: the accent colour on title bars tints Mica; such windows get the solid backdrop.
        Check("mica with transparency on", Native.MicaAllowed(22631, true, false));
        Check("no mica with the accent on title bars", !Native.MicaAllowed(22631, true, true));
        Check("no mica with transparency off", !Native.MicaAllowed(22631, false, false));
        Check("no mica before 22H2", !Native.MicaAllowed(22000, true, false));
        Console.WriteLine(failed == 0 ? "theme-selftest: OK" : $"theme-selftest: {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    static byte[] MakeSamplePng(int w, int h, Color c)
    {
        var pixels = new byte[w * h * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = c.B;
            pixels[i + 1] = c.G;
            pixels[i + 2] = c.R;
            pixels[i + 3] = c.A;
        }
        var wb = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static byte[] BuildZip(Dictionary<string, byte[]> entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                var e = zip.CreateEntry(name, CompressionLevel.Fastest);
                using var s = e.Open();
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    /// <summary>Validates a single .nekotheme (JSON or ZIP pack) on disk and builds light/dark dictionaries.</summary>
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
        Console.WriteLine($"OK: {def.Id} ({def.DisplayName("en")}, v{def.SchemaVersion}, base={def.BaseSkin}, mode={def.Mode}, assets={def.Assets.Count}, xaml={(!string.IsNullOrWhiteSpace(def.StylesXaml))})");
        return 0;
    }
}
