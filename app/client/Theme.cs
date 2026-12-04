// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Media;

namespace NekoDrop;

/// <summary>
/// The colours of the design (docs: the nekodrop UI prototype): a light and a
/// dark set after Windows 11 Mica, and one accent at a time, either Windows'
/// own or one of four the user can switch to in the settings.
/// </summary>
public static class Theme
{
    /// <summary>An accent: its colour on light and on dark, and the text drawn on it in dark mode.</summary>
    public sealed record AccentSet(string Key, Color Light, Color Dark, Color DarkOn);

    static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    /// <summary>The accents offered besides Windows' own ("").</summary>
    public static readonly AccentSet[] Accents =
    [
        new("blue", C(0xFF0067C0), C(0xFF4CC2FF), C(0xFF001B2E)),
        new("indigo", C(0xFF4F46E5), C(0xFF818CF8), C(0xFF0B0A2E)),
        new("teal", C(0xFF0F766E), C(0xFF2DD4BF), C(0xFF042422)),
        new("rose", C(0xFFBE123C), C(0xFFFB7185), C(0xFF2E050E)),
    ];

    public static bool Dark { get; private set; }

    /// <summary>
    /// The manga themes. Unlike an accent they are a whole look: their own paper
    /// and ink colours (always light) and, through SkinManga.xaml, their own
    /// control shapes. "ink" is black and white, "comic" has several colours.
    /// </summary>
    public const string Ink = "ink";
    public const string Comic = "comic";
    public static readonly (string Key, string Name)[] Mangas = [(Ink, "墨色漫画 · Ink manga"), (Comic, "美漫 · Comic")];
    public static bool IsManga(string key) => key is Ink or Comic;
    /// <summary>Whether the colours built last are a manga theme's (App loads SkinManga.xaml then).</summary>
    public static bool Manga { get; private set; }

    /// <summary>Whether the manga look built last is the comic one (not the ink one).</summary>
    public static bool ComicInUse { get; private set; }

    /// <summary>The accent setting for colourful: Windows' accent, each state in its own colour.</summary>
    public const string Colourful = "colourful";

    /// <summary>
    /// The colours. In the default one-colour look, only the accent (and green
    /// for success, red for real errors) is used; colourful shows a declined
    /// send in amber and a failed one in red, as the design drew them.
    /// </summary>
    public static ResourceDictionary Build(string chosen = "", bool? forceDark = null, bool colourful = false)
    {
        Manga = IsManga(chosen);
        ComicInUse = chosen == Comic;
        if (Manga)
        {
            Dark = false;
            return BuildManga(chosen == Comic);
        }
        var dark = Dark = forceDark ?? Native.AppsUseDarkTheme();
        colourful |= chosen == Colourful;
        Color accent, onAccent;
        if (Accents.FirstOrDefault(a => a.Key == chosen) is { } set)
        {
            accent = dark ? set.Dark : set.Light;
            onAccent = dark ? set.DarkOn : Colors.White;
        }
        else
        {
            var system = Native.Accent();
            accent = dark ? Lighten(system, 0.45) : system;
            onAccent = dark ? Darken(system, 0.75) : Colors.White;
        }

        var text = dark ? C(0xFFFFFFFF) : C(0xFF1A1A1A);
        var text2 = dark ? C(0xFFC8C8C8) : C(0xFF595959);
        var text3 = dark ? C(0xFF9E9E9E) : C(0xFF6E6E6E);
        var border = dark ? A(Colors.White, 0.09) : A(Colors.Black, 0.08);
        var borderStrong = dark ? A(Colors.White, 0.18) : A(Colors.Black, 0.16);
        var card = dark ? A(Colors.White, 0.065) : A(Colors.White, 0.80);
        var cardHover = dark ? A(Colors.White, 0.11) : A(Colors.White, 0.96);
        var success = dark ? C(0xFF6CCB5F) : C(0xFF0F7B0F);
        var amber = dark ? C(0xFFFCE100) : C(0xFF9D5D00);
        var error = dark ? C(0xFFFF99A4) : C(0xFFC42B1C);

        return new ResourceDictionary
        {
            // The design's names
            ["Accent"] = B(accent),
            ["AccentSubtle"] = B(A(accent, dark ? 0.16 : 0.11)),
            ["OnAccent"] = B(onAccent),
            ["Mica"] = B(dark ? C(0xF0202226) : C(0xF0F3F5F9)),
            ["MicaSolid"] = B(dark ? C(0xFF202226) : C(0xFFF3F5F9)),
            ["MicaAlt"] = B(dark ? C(0xF7282A30) : C(0xF7F8F9FC)),
            ["Card"] = B(card),
            ["CardHover"] = B(cardHover),
            // A modal warning is opaque: the app's cards are 80% white over Mica, but
            // text behind a dialog would read through them.
            ["DialogSurface"] = B(dark ? C(0xFF2B2D31) : C(0xFFFFFFFF)),
            ["RadarBg"] = B(dark ? A(Colors.White, 0.032) : A(Colors.White, 0.50)),
            ["Border"] = B(border),
            ["BorderStrong"] = B(borderStrong),
            ["Text"] = B(text),
            ["Text2"] = B(text2),
            ["Text3"] = B(text3),
            // One colour, the accent; success stays green, the design's amber is a
            // neutral grey, and only real errors are red.
            ["Success"] = B(success),
            ["SuccessBg"] = B(dark ? A(success, 0.15) : C(0xFFDFF6DD)),
            ["Warn"] = B(colourful ? amber : text2),
            ["WarnBg"] = B(colourful ? (dark ? A(amber, 0.14) : C(0xFFFFF4CE)) : card),
            // A device's send that was declined or failed (the radar and the list).
            ["Declined"] = B(colourful ? amber : text3),
            ["Failed"] = B(colourful ? error : text3),
            ["FailedText"] = B(colourful ? error : text2),
            ["Error"] = B(error),
            ["ErrorBg"] = B(dark ? A(error, 0.16) : C(0xFFFDE7E9)),
            // Older names still used by some windows
            ["AccentText"] = B(accent),
            ["TextSecondary"] = B(text2),
            ["Window"] = B(dark ? C(0xFF202226) : C(0xFFF3F5F9)),
            ["CardStroke"] = B(border),
            ["Divider"] = B(border),
            ["DropWell"] = B(card),
            ["Caution"] = B(colourful ? amber : text2),
            ["Critical"] = B(error),
            // The names the manga themes give their own values; here they repeat the accent's
            ["Sending"] = B(accent),
            ["Asking"] = B(accent),
            ["AskingBg"] = B(A(accent, dark ? 0.16 : 0.11)),
            ["AskDisc"] = B(cardHover),
            ["SendDisc"] = B(cardHover),
            ["Frame"] = B(border),
            ["BubbleFrame"] = B(accent),
            ["Halftone"] = Brushes.Transparent,
            ["Stripe"] = Brushes.Transparent,
            ["SkinOnly"] = Visibility.Collapsed,
            ["SkinLine"] = new Thickness(1),
            ["SkinCardBorder"] = new Thickness(1),
            ["SkinStroke"] = 1.0,
            ["SkinOutline"] = new Thickness(0),
            ["SkinOutlineStroke"] = 0.0,
            ["UiFont"] = UiFont(),
            ["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        };
    }

    static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Color A(Color c, double alpha) => Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B);

    static FontFamily UiFont() => new("Segoe UI Variable Text, Segoe UI, " + (L.Code switch
    {
        "zh-Hant" => "Microsoft JhengHei UI",
        "ja" => "Yu Gothic UI, Meiryo UI",
        "ko" => "Malgun Gothic",
        _ => "Microsoft YaHei UI",
    }));

    /// <summary>
    /// The manga themes' colours, under the same names as the design's, so every
    /// window follows. Ink: black lines on white, states told apart by shape and
    /// weight. Comic: thin ink lines on cream paper, one colour per meaning
    /// (red for the main action, amber for a request, blue while sending, teal
    /// when done).
    /// </summary>
    static ResourceDictionary BuildManga(bool comic)
    {
        var ink = comic ? C(0xFF1B1F3B) : C(0xFF111111);
        var text2 = comic ? C(0xFF515675) : C(0xFF4A4A4A);
        var text3 = comic ? C(0xFF8A8DA3) : C(0xFF8A8A8A);
        var window = comic ? C(0xFFFBF7EE) : C(0xFFFAFAFA);
        var paper = comic ? C(0xFFFFFDF8) : C(0xFFFFFFFF);
        var hover = comic ? C(0xFFFFF6E3) : C(0xFFF1F1F1);
        var white = C(0xFFFFFFFF);
        var primary = comic ? C(0xFFE5383B) : ink;
        var blue = comic ? C(0xFF2F6FED) : ink;
        var yellow = comic ? C(0xFFF4B740) : C(0xFFE4E4E4);
        var amber = comic ? C(0xFFB87A00) : ink;      // the yellow, dark enough for text
        var teal = comic ? C(0xFF19A7A0) : ink;
        var purple = comic ? C(0xFF7B5CD6) : ink;
        var error = C(0xFFC42B1C);
        var line = A(ink, comic ? 0.16 : 0.18);

        Brush radar = B(paper);
        Brush stripe = B(ink);
        if (comic)
        {
            var wash = new LinearGradientBrush(C(0xFFFFF4D6), C(0xFFDCE8FF), new Point(0, 0), new Point(1, 1));
            wash.Freeze();
            radar = wash;
            stripe = Bands((primary, 0.28), (yellow, 0.50), (blue, 0.72), (teal, 0.88), (purple, 1.0));
        }

        return new ResourceDictionary
        {
            ["Accent"] = B(primary),
            ["AccentSubtle"] = B(comic ? C(0xFFFDE9E6) : C(0xFFEDEDED)),
            ["OnAccent"] = B(white),
            ["Mica"] = B(window),
            ["MicaSolid"] = B(paper),
            ["MicaAlt"] = B(paper),
            ["Card"] = B(paper),
            ["CardHover"] = B(hover),
            ["DialogSurface"] = B(white),
            ["RadarBg"] = radar,
            ["Border"] = B(line),
            ["BorderStrong"] = B(ink),
            ["Text"] = B(ink),
            ["Text2"] = B(text2),
            ["Text3"] = B(text3),
            ["Success"] = B(teal),
            ["SuccessBg"] = B(comic ? C(0xFFDDF3F1) : C(0xFFEDEDED)),
            ["Warn"] = B(comic ? amber : text2),
            ["WarnBg"] = B(comic ? C(0xFFFFF1CC) : hover),
            ["Declined"] = B(text3),
            ["Failed"] = B(comic ? error : text3),
            ["FailedText"] = B(comic ? error : text2),
            ["Error"] = B(error),
            ["ErrorBg"] = B(C(0xFFFDE7E9)),
            ["AccentText"] = B(primary),
            ["TextSecondary"] = B(text2),
            ["Window"] = B(window),
            ["CardStroke"] = B(line),
            ["Divider"] = B(line),
            ["DropWell"] = B(paper),
            ["Caution"] = B(comic ? amber : text2),
            ["Critical"] = B(error),
            // One colour per meaning (ink: all of them the ink)
            ["Sending"] = B(blue),
            ["Asking"] = B(amber),
            ["AskingBg"] = B(comic ? C(0xFFFFF1CC) : C(0xFFEDEDED)),
            ["AskDisc"] = B(yellow),
            ["SendDisc"] = B(comic ? C(0xFFDCE8FF) : C(0xFFF1F1F1)),
            // The ink line around cards, buttons, the radar and the request bubble
            ["Frame"] = B(ink),
            ["BubbleFrame"] = B(ink),
            ["Halftone"] = Dots(comic ? A(blue, 0.38) : A(ink, 0.30)),
            ["Stripe"] = stripe,
            ["SkinOnly"] = Visibility.Visible,
            ["SkinLine"] = new Thickness(comic ? 1.25 : 1.5),
            ["SkinCardBorder"] = comic ? new Thickness(1.25, 1.25, 1.25, 3.25) : new Thickness(1.5, 1.5, 1.5, 3.5),
            ["SkinStroke"] = comic ? 1.25 : 1.5,
            ["SkinOutline"] = new Thickness(1),
            ["SkinOutlineStroke"] = 1.2,
            ["UiFont"] = UiFont(),
            ["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        };
    }

    /// <summary>Halftone: a 1 px dot every 6 px.</summary>
    static Brush Dots(Color c)
    {
        var dot = new GeometryDrawing(B(c), null, new EllipseGeometry(new Point(3, 3), 1, 1));
        var b = new DrawingBrush(dot)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 6, 6),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, 6, 6),
            ViewboxUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.None,
        };
        b.Freeze();
        return b;
    }

    /// <summary>Flat bands side by side: each colour up to its end, 0 to 1.</summary>
    static Brush Bands(params (Color Colour, double End)[] bands)
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        var from = 0.0;
        foreach (var (colour, end) in bands)
        {
            b.GradientStops.Add(new GradientStop(colour, from));
            b.GradientStops.Add(new GradientStop(colour, end));
            from = end;
        }
        b.Freeze();
        return b;
    }

    /// <summary>The dot that stands for a manga theme in the settings.</summary>
    public static Brush Swatch(string key) => key == Comic
        ? Bands((C(0xFFE5383B), 0.25), (C(0xFFF4B740), 0.50), (C(0xFF2F6FED), 0.75), (C(0xFF19A7A0), 1.0))
        : B(C(0xFF111111));

    static Color Lighten(Color c, double t) =>
        Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
    static Color Darken(Color c, double t) =>
        Color.FromRgb((byte)(c.R * (1 - t)), (byte)(c.G * (1 - t)), (byte)(c.B * (1 - t)));
}
