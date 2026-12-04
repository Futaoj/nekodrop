// SPDX-License-Identifier: GPL-2.0-only
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace NekoDrop;

/// <summary>
/// Runtime visual properties of the active theme, consumed by windows instead of
/// checking specific built-in theme names.
/// </summary>
public sealed record ThemeState(
    string Id,
    string BaseSkin,
    bool Dark,
    bool UseMica,
    bool UseFramedSkin,
    bool UseCatMark,
    bool ShowDialogAccentBar,
    bool ShowSkinStep,
    bool FramedCards,
    double ShadowScale,
    double ListRowCornerRadius,
    string WindowBackgroundKey,
    Color WindowBackdropColor,
    bool IsBuiltIn);

/// <summary>Optional accent definition for dual-mode (light/dark) themes.</summary>
public sealed record ThemeAccentSpec(
    bool UseSystem,
    Color? Light,
    Color? Dark,
    Color? LightOn,
    Color? DarkOn);

/// <summary>Optional chrome thickness and typography overrides.</summary>
public sealed record ThemeMetricsSpec(
    Thickness? SkinLine,
    Thickness? SkinCardBorder,
    double? SkinStroke,
    Thickness? SkinOutline,
    double? SkinOutlineStroke,
    string? UiFont);

/// <summary>
/// Unified definition for every nekodrop theme — both built-in embedded
/// <c>.nekotheme</c> manifests and user-installed custom <c>.nekotheme</c> files.
/// </summary>
public sealed class ThemeDefinition
{
    public required int SchemaVersion { get; init; }
    public required string Id { get; init; }
    public int Order { get; init; } = 1000;
    public string Kind { get; init; } = "theme";
    public required string DefaultName { get; init; }
    public required IReadOnlyDictionary<string, string> LocalizedNames { get; init; }
    public string DefaultDescription { get; init; } = "";
    public required IReadOnlyDictionary<string, string> LocalizedDescriptions { get; init; }
    public string Author { get; init; } = "";
    public string Version { get; init; } = "";
    public required string BaseSkin { get; init; } // "fluent" or "framed"
    public required string Mode { get; init; }     // "auto", "light", or "dark"
    public bool Colourful { get; init; }
    public bool? UseMica { get; init; }
    public string? BrandMark { get; init; }        // "airdrop" or "cat"
    public double? ShadowScale { get; init; }
    public bool? DialogAccentBar { get; init; }
    public bool? SkinStep { get; init; }
    public bool? FramedCards { get; init; }
    public double? ListRowCornerRadius { get; init; }
    public ThemeAccentSpec? Accent { get; init; }
    public JsonNode? Swatch { get; init; }
    public required ThemeMetricsSpec Metrics { get; init; }
    public required IReadOnlyDictionary<string, JsonNode> Colors { get; init; }
    public required IReadOnlyDictionary<string, JsonNode> LightColors { get; init; }
    public required IReadOnlyDictionary<string, JsonNode> DarkColors { get; init; }
    public IReadOnlyList<string>? RelayPalette { get; init; }
    public bool IsBuiltIn { get; init; }
    public string? SourcePath { get; init; }

    public string DisplayName(string? langCode = null) =>
        PickLocalized(LocalizedNames, DefaultName, langCode ?? L.Code);

    public string DisplayDescription(string? langCode = null) =>
        PickLocalized(LocalizedDescriptions, DefaultDescription, langCode ?? L.Code);

    static string PickLocalized(IReadOnlyDictionary<string, string> map, string fallback, string code)
    {
        if (map.TryGetValue(code, out var exact) && !string.IsNullOrWhiteSpace(exact)) return exact;
        if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && map.TryGetValue("zh", out var zh) && !string.IsNullOrWhiteSpace(zh)) return zh;
        if (map.TryGetValue("en", out var en) && !string.IsNullOrWhiteSpace(en)) return en;
        return fallback;
    }
}

/// <summary>
/// Unified theme engine: loads built-in embedded <c>.nekotheme</c> manifests and
/// user-installed custom <c>.nekotheme</c> files through the exact same parser,
/// validator, and ResourceDictionary builder.
/// </summary>
public static class Theme
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxThemeFileBytes = 256 * 1024;
    public const string FileExtension = ".nekotheme";
    public const string AltFileExtension = ".nekotheme.json";
    public const string Colourful = "colourful";
    public const string Ink = "ink";
    public const string Comic = "comic";

    static readonly Regex CustomIdPattern = new(@"^[a-z0-9][a-z0-9_-]{0,47}$", RegexOptions.Compiled);
    static readonly Regex TokenRefPattern = new(@"^@([A-Za-z][A-Za-z0-9_]*)(?::([0-9]*\.?[0-9]+))?$", RegexOptions.Compiled);
    static readonly HashSet<string> ReservedIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "system", "auto", "default", Colourful, "blue", "indigo", "teal", "rose", Ink, Comic,
    };

    static readonly object CatalogLock = new();
    static List<ThemeDefinition>? _builtIn;
    static List<ThemeDefinition>? _custom;

    public static string CustomThemesDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "nekodrop", "themes");

    public static ThemeState Current { get; private set; } = new(
        Id: "",
        BaseSkin: "fluent",
        Dark: false,
        UseMica: true,
        UseFramedSkin: false,
        UseCatMark: false,
        ShowDialogAccentBar: true,
        ShowSkinStep: false,
        FramedCards: false,
        ShadowScale: 1.0,
        ListRowCornerRadius: 7.0,
        WindowBackgroundKey: "MicaSolid",
        WindowBackdropColor: C(0xFFF3F5F9),
        IsBuiltIn: true);

    public static bool Dark => Current.Dark;

    public static IReadOnlyList<ThemeDefinition> BuiltInThemes
    {
        get
        {
            lock (CatalogLock) return _builtIn ??= LoadBuiltInThemes();
        }
    }

    public static IReadOnlyList<ThemeDefinition> CustomThemes
    {
        get
        {
            lock (CatalogLock) return _custom ??= LoadCustomThemes(CustomThemesDirectory);
        }
    }

    public static IReadOnlyList<ThemeDefinition> AllThemes
    {
        get
        {
            lock (CatalogLock)
            {
                _builtIn ??= LoadBuiltInThemes();
                _custom ??= LoadCustomThemes(CustomThemesDirectory);
                return [.. _builtIn, .. _custom];
            }
        }
    }

    public static void ReloadCustomThemes(string? customDir = null)
    {
        var dir = customDir ?? CustomThemesDirectory;
        lock (CatalogLock) _custom = LoadCustomThemes(dir);
    }

    public static ThemeDefinition? Find(string? id)
    {
        var key = id ?? "";
        return AllThemes.FirstOrDefault(t => string.Equals(t.Id, key, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsThemeFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return path.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(AltFileExtension, StringComparison.OrdinalIgnoreCase);
    }

    static List<ThemeDefinition> LoadBuiltInThemes()
    {
        var asm = typeof(Theme).Assembly;
        var list = new List<ThemeDefinition>();
        foreach (var name in asm.GetManifestResourceNames()
                     .Where(n => n.StartsWith("NekoDrop.Themes.", StringComparison.Ordinal)
                              && n.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = asm.GetManifestResourceStream(name);
            if (stream is null) continue;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var json = reader.ReadToEnd();
            if (TryParse(json, allowBuiltInId: true, out var def, out var err) && def is not null)
                list.Add(def);
            else
                throw new InvalidOperationException($"Built-in theme resource {name} failed to parse: {err}");
        }
        list.Sort((a, b) =>
        {
            var c = a.Order.CompareTo(b.Order);
            return c != 0 ? c : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });
        return list;
    }

    static List<ThemeDefinition> LoadCustomThemes(string dir)
    {
        var list = new List<ThemeDefinition>();
        if (!Directory.Exists(dir)) return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(dir, "*.nekotheme*"); }
        catch (Exception) { return list; }

        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!IsThemeFile(file)) continue;
            if (!TryPreviewFile(file, out var def, out _) || def is null) continue;
            if (!seen.Add(def.Id)) continue;
            list.Add(def);
        }
        list.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayName(), b.DisplayName()));
        return list;
    }

    /// <summary>Reads and validates a <c>.nekotheme</c> file on disk without installing it.</summary>
    public static bool TryPreviewFile(string path, out ThemeDefinition? def, out string error)
    {
        def = null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = "Theme file not found.";
            return false;
        }
        if (!IsThemeFile(path))
        {
            error = "Unsupported file extension (expected .nekotheme or .nekotheme.json).";
            return false;
        }
        try
        {
            var info = new FileInfo(path);
            if (info.Length <= 0 || info.Length > MaxThemeFileBytes)
            {
                error = $"Theme file size must be between 1 byte and {MaxThemeFileBytes / 1024} KB.";
                return false;
            }
            var json = File.ReadAllText(path, Encoding.UTF8);
            if (!TryParse(json, allowBuiltInId: false, out var parsed, out error, sourcePath: path) || parsed is null)
                return false;
            def = parsed;
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not read theme file: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Validates and installs a user <c>.nekotheme</c> file into the per-user themes
    /// directory (replacing an earlier custom theme with the same id).
    /// </summary>
    public static bool TryInstallFile(string sourcePath, out ThemeDefinition? installed, out string error, string? customDir = null)
    {
        installed = null;
        if (!TryPreviewFile(sourcePath, out var parsed, out error) || parsed is null) return false;
        var dir = customDir ?? CustomThemesDirectory;
        try
        {
            Directory.CreateDirectory(dir);
            var fullDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var dest = Path.GetFullPath(Path.Combine(dir, parsed.Id + FileExtension));
            if (!dest.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase))
            {
                error = "Invalid theme destination path.";
                return false;
            }
            var json = File.ReadAllText(sourcePath, Encoding.UTF8);
            var tmp = dest + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, dest, overwrite: true);
            ReloadCustomThemes(dir);
            installed = CustomThemes.FirstOrDefault(t => string.Equals(t.Id, parsed.Id, StringComparison.OrdinalIgnoreCase)) ?? parsed;
            error = "";
            return true;
        }
        catch (Exception ex)
        {
            error = $"Could not install theme: {ex.Message}";
            return false;
        }
    }

    /// <summary>Removes an installed custom theme by id; built-in themes cannot be removed.</summary>
    public static bool UninstallCustom(string id, string? customDir = null)
    {
        if (string.IsNullOrWhiteSpace(id) || ReservedIds.Contains(id)) return false;
        if (!CustomIdPattern.IsMatch(id)) return false;
        var dir = customDir ?? CustomThemesDirectory;
        var removed = false;
        try
        {
            var fullDir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var ext in new[] { FileExtension, AltFileExtension })
            {
                var path = Path.GetFullPath(Path.Combine(dir, id + ext));
                if (!path.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(path)) { File.Delete(path); removed = true; }
            }
        }
        catch (Exception) { return false; }
        ReloadCustomThemes(dir);
        return removed;
    }

    /// <summary>Parses and strictly validates a <c>.nekotheme</c> JSON document.</summary>
    public static bool TryParse(string json, bool allowBuiltInId, out ThemeDefinition? def, out string error, string? sourcePath = null)
    {
        def = null;
        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
        }
        catch (Exception ex)
        {
            error = $"Invalid JSON: {ex.Message}";
            return false;
        }
        if (rootNode is not JsonObject root)
        {
            error = "Theme root must be a JSON object.";
            return false;
        }

        var schema = root["schemaVersion"]?.GetValue<int?>() ?? 0;
        if (schema != CurrentSchemaVersion)
        {
            error = $"Unsupported schemaVersion '{schema}' (expected {CurrentSchemaVersion}).";
            return false;
        }

        var rawId = root["id"]?.GetValue<string?>();
        if (rawId is null)
        {
            error = "Missing required 'id' field.";
            return false;
        }
        var id = rawId.Trim();
        if (allowBuiltInId)
        {
            if (id != "" && !CustomIdPattern.IsMatch(id))
            {
                error = $"Invalid built-in theme id '{id}'.";
                return false;
            }
        }
        else
        {
            if (!CustomIdPattern.IsMatch(id))
            {
                error = "Theme 'id' must be 1-48 lowercase ASCII letters, digits, '-' or '_' (starting with a letter or digit).";
                return false;
            }
            if (ReservedIds.Contains(id))
            {
                error = $"Theme id '{id}' is reserved by a built-in theme; choose a unique id.";
                return false;
            }
        }

        if (!TryReadLocalized(root["name"], out var defaultName, out var names) || string.IsNullOrWhiteSpace(defaultName))
        {
            error = "Missing required 'name' field.";
            return false;
        }
        TryReadLocalized(root["description"], out var defaultDesc, out var descs);

        var rawBase = (root["base"]?.GetValue<string?>() ?? "fluent").Trim().ToLowerInvariant();
        var baseSkin = rawBase switch
        {
            "fluent" => "fluent",
            "framed" or "manga" => "framed",
            _ => "",
        };
        if (baseSkin == "")
        {
            error = $"Unknown base '{rawBase}' (expected 'fluent' or 'framed').";
            return false;
        }

        var mode = (root["mode"]?.GetValue<string?>() ?? "auto").Trim().ToLowerInvariant();
        if (mode is not ("auto" or "light" or "dark"))
        {
            error = $"Unknown mode '{mode}' (expected 'auto', 'light', or 'dark').";
            return false;
        }

        bool? useMica = null;
        if (root["backdrop"] is JsonValue bv && bv.TryGetValue<string>(out var backdropStr))
        {
            var b = backdropStr.Trim().ToLowerInvariant();
            if (b == "mica") useMica = true;
            else if (b == "solid") useMica = false;
            else { error = $"Unknown backdrop '{backdropStr}' (expected 'mica' or 'solid')."; return false; }
        }

        string? brandMark = null;
        if (root["brandMark"] is JsonValue bmv && bmv.TryGetValue<string>(out var bmStr))
        {
            var bm = bmStr.Trim().ToLowerInvariant();
            if (bm is "airdrop" or "cat") brandMark = bm;
            else { error = $"Unknown brandMark '{bmStr}' (expected 'airdrop' or 'cat')."; return false; }
        }

        double? shadowScale = null;
        if (root["shadowScale"] is not null)
        {
            if (!TryGetDouble(root["shadowScale"], out var ss) || ss < 0 || ss > 2)
            {
                error = "shadowScale must be a number between 0 and 2.";
                return false;
            }
            shadowScale = ss;
        }

        double? listRowRadius = null;
        if (root["listRowRadius"] is not null)
        {
            if (!TryGetDouble(root["listRowRadius"], out var lr) || lr < 0 || lr > 24)
            {
                error = "listRowRadius must be a number between 0 and 24.";
                return false;
            }
            listRowRadius = lr;
        }

        if (!TryParseAccent(root["accent"], out var accentSpec, out error)) return false;
        if (!TryParseMetrics(root["metrics"], out var metricsSpec, out error)) return false;
        if (!TryParseTokenMap(root["colors"], "colors", out var colors, out error)) return false;
        if (!TryParseTokenMap(root["light"], "light", out var lightColors, out error)) return false;
        if (!TryParseTokenMap(root["dark"], "dark", out var darkColors, out error)) return false;

        if (root["swatch"] is { } swatchNode && !ValidateSwatchSpec(swatchNode, out error)) return false;

        List<string>? relayPalette = null;
        if (root["relayPalette"] is JsonArray rp)
        {
            if (rp.Count != 4)
            {
                error = "relayPalette must contain exactly 4 colour or @Token entries.";
                return false;
            }
            relayPalette = [];
            foreach (var item in rp)
            {
                if (item is not JsonValue v || !v.TryGetValue<string>(out var s) || !IsValidColorOrRef(s))
                {
                    error = "Every relayPalette entry must be a valid #hex colour or @Token reference.";
                    return false;
                }
                relayPalette.Add(s.Trim());
            }
        }
        else if (root["relayPalette"] is not null)
        {
            error = "relayPalette must be an array of 4 strings.";
            return false;
        }

        def = new ThemeDefinition
        {
            SchemaVersion = schema,
            Id = id,
            Order = root["order"]?.GetValue<int?>() ?? 1000,
            Kind = (root["kind"]?.GetValue<string?>() ?? "theme").Trim().ToLowerInvariant(),
            DefaultName = defaultName,
            LocalizedNames = names,
            DefaultDescription = defaultDesc,
            LocalizedDescriptions = descs,
            Author = (root["author"]?.GetValue<string?>() ?? "").Trim(),
            Version = (root["version"]?.GetValue<string?>() ?? "").Trim(),
            BaseSkin = baseSkin,
            Mode = mode,
            Colourful = root["colourful"]?.GetValue<bool?>() ?? false,
            UseMica = useMica,
            BrandMark = brandMark,
            ShadowScale = shadowScale,
            DialogAccentBar = root["dialogAccentBar"]?.GetValue<bool?>(),
            SkinStep = root["skinStep"]?.GetValue<bool?>(),
            FramedCards = root["framedCards"]?.GetValue<bool?>(),
            ListRowCornerRadius = listRowRadius,
            Accent = accentSpec,
            Swatch = root["swatch"]?.DeepClone(),
            Metrics = metricsSpec,
            Colors = colors,
            LightColors = lightColors,
            DarkColors = darkColors,
            RelayPalette = relayPalette,
            IsBuiltIn = allowBuiltInId,
            SourcePath = sourcePath,
        };
        error = "";
        return true;
    }

    /// <summary>
    /// Builds the WPF ResourceDictionary for <paramref name="chosen"/> and updates
    /// <see cref="Current"/> so every window follows uniformly.
    /// </summary>
    public static ResourceDictionary Build(string chosen = "", bool? forceDark = null, bool colourful = false)
    {
        var def = Find(chosen) ?? Find("") ?? throw new InvalidOperationException("Built-in system theme missing.");
        return Build(def, forceDark, colourful);
    }

    public static ResourceDictionary Build(ThemeDefinition def, bool? forceDark = null, bool colourful = false)
    {
        var framed = def.BaseSkin == "framed";
        var dark = def.Mode switch
        {
            "light" => false,
            "dark" => true,
            _ => forceDark ?? Native.AppsUseDarkTheme(),
        };
        var useMica = def.UseMica ?? !framed;
        var useCatMark = (def.BrandMark ?? (framed ? "cat" : "airdrop")) == "cat";
        var shadowScale = def.ShadowScale ?? (framed ? 0.0 : 1.0);
        var dialogAccentBar = def.DialogAccentBar ?? !framed;
        var skinStep = def.SkinStep ?? framed;
        var framedCards = def.FramedCards ?? framed;
        var listRowRadius = def.ListRowCornerRadius ?? (framed ? 8.5 : 7.0);
        var isColourful = colourful || def.Colourful;

        // 1. Seed solid colour table from Fluent baseline (respecting light/dark and accent spec).
        var (accent, onAccent) = ResolveAccent(def.Accent, dark);
        var text = dark ? C(0xFFFFFFFF) : C(0xFF1A1A1A);
        var text2 = dark ? C(0xFFC8C8C8) : C(0xFF595959);
        var text3 = dark ? C(0xFF9E9E9E) : C(0xFF6E6E6E);
        var border = dark ? A(Colors.White, 0.09) : A(Colors.Black, 0.08);
        var borderStrong = dark ? A(Colors.White, 0.18) : A(Colors.Black, 0.16);
        var card = dark ? A(Colors.White, 0.065) : A(Colors.White, 0.80);
        var cardHover = dark ? A(Colors.White, 0.11) : A(Colors.White, 0.96);
        var dialogSurface = dark ? C(0xFF2B2D31) : C(0xFFFFFFFF);
        var windowBg = dark ? C(0xFF202226) : C(0xFFF3F5F9);
        var success = dark ? C(0xFF6CCB5F) : C(0xFF0F7B0F);
        var amber = dark ? C(0xFFFCE100) : C(0xFF9D5D00);
        var error = dark ? C(0xFFFF99A4) : C(0xFFC42B1C);

        var baseColors = new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            ["Accent"] = accent,
            ["AccentSubtle"] = A(accent, dark ? 0.16 : 0.11),
            ["OnAccent"] = onAccent,
            ["Mica"] = dark ? C(0xF0202226) : C(0xF0F3F5F9),
            ["MicaSolid"] = windowBg,
            ["MicaAlt"] = dark ? C(0xF7282A30) : C(0xF7F8F9FC),
            ["Card"] = card,
            ["CardHover"] = cardHover,
            ["DialogSurface"] = dialogSurface,
            ["RadarBg"] = dark ? A(Colors.White, 0.032) : A(Colors.White, 0.50),
            ["Border"] = border,
            ["BorderStrong"] = borderStrong,
            ["Text"] = text,
            ["Text2"] = text2,
            ["Text3"] = text3,
            ["Success"] = success,
            ["SuccessBg"] = dark ? A(success, 0.15) : C(0xFFDFF6DD),
            ["Warn"] = isColourful ? amber : text2,
            ["WarnBg"] = isColourful ? (dark ? A(amber, 0.14) : C(0xFFFFF4CE)) : card,
            ["Declined"] = isColourful ? amber : text3,
            ["Failed"] = isColourful ? error : text3,
            ["FailedText"] = isColourful ? error : text2,
            ["Error"] = error,
            ["ErrorBg"] = dark ? A(error, 0.16) : C(0xFFFDE7E9),
            ["AccentText"] = accent,
            ["TextSecondary"] = text2,
            ["Window"] = windowBg,
            ["CardStroke"] = border,
            ["Divider"] = border,
            ["DropWell"] = card,
            ["Caution"] = isColourful ? amber : text2,
            ["Critical"] = error,
            ["Sending"] = accent,
            ["Asking"] = accent,
            ["AskingBg"] = A(accent, dark ? 0.16 : 0.11),
            ["AskDisc"] = cardHover,
            ["SendDisc"] = cardHover,
            ["Frame"] = framed ? borderStrong : border,
            ["BubbleFrame"] = framed ? borderStrong : accent,
            ["Halftone"] = Colors.Transparent,
            ["Stripe"] = framed ? accent : Colors.Transparent,
            // Dialog semantic tokens (Fluent defaults)
            ["WarnPillBg"] = C(0xFFFFF4CE),
            ["WarnPillFg"] = C(0xFF8A5200),
            ["WarnIconBg"] = C(0xFFFFF4CE),
            ["WarnGlyphFill"] = C(0xFFFBE7A8),
            ["WarnGlyphStroke"] = C(0xFF9D5D00),
            ["WarnBadgeFill"] = C(0xFF9D5D00),
            ["WarnBadgeGlyph"] = C(0xFFFFF4CE),
            ["ConfirmPillBg"] = A(accent, dark ? 0.16 : 0.11),
            ["ConfirmPillFg"] = accent,
            ["ConfirmTriangleFill"] = C(0xFFF5C242),
            ["ConfirmTriangleStroke"] = C(0xFFA56A00),
            ["ConfirmTriangleGlyph"] = C(0xFF1A1A1A),
            // Window surface semantic tokens
            ["TrayOpenItemBg"] = framed ? A(accent, dark ? 0.16 : 0.11) : card,
            ["FloatPillBg"] = framed ? windowBg : dialogSurface,
            ["FloatCardBg"] = windowBg,
            // Relay flow palette defaults
            ["RelayColor1"] = accent,
            ["RelayColor2"] = C(0xFF2E9E5B),
            ["RelayColor3"] = C(0xFFD08010),
            ["RelayColor4"] = C(0xFF8E5BD6),
        };

        // 2. Collect overrides: base colors + mode-specific (light or dark) colors.
        var overrides = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var (k, v) in def.Colors) overrides[k] = v;
        var modeMap = dark ? def.DarkColors : def.LightColors;
        foreach (var (k, v) in modeMap) overrides[k] = v;

        // Pass 2a: apply direct literal hex colors first so @Token refs see overridden values.
        var resolvedColors = new Dictionary<string, Color>(baseColors, StringComparer.Ordinal);
        foreach (var (k, node) in overrides)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var s) && TryParseColorLiteral(s, out var col))
                resolvedColors[k] = col;
        }

        // Auto-propagate derived keys when a minimal custom theme overrides primary tokens
        // without explicitly overriding every alias/dependent token.
        void PropagateIfOmitted(string key, Func<Color> compute)
        {
            if (!overrides.ContainsKey(key)) resolvedColors[key] = compute();
        }
        if (overrides.ContainsKey("Accent"))
        {
            var a = resolvedColors["Accent"];
            PropagateIfOmitted("AccentText", () => a);
            PropagateIfOmitted("AccentSubtle", () => A(a, dark ? 0.18 : 0.12));
            PropagateIfOmitted("Sending", () => a);
            PropagateIfOmitted("Asking", () => a);
            PropagateIfOmitted("AskingBg", () => A(a, dark ? 0.18 : 0.12));
            PropagateIfOmitted("BubbleFrame", () => framed ? resolvedColors["Frame"] : a);
            PropagateIfOmitted("ConfirmPillBg", () => resolvedColors["AccentSubtle"]);
            PropagateIfOmitted("ConfirmPillFg", () => a);
            PropagateIfOmitted("RelayColor1", () => a);
        }
        if (overrides.ContainsKey("Text2")) PropagateIfOmitted("TextSecondary", () => resolvedColors["Text2"]);
        if (overrides.ContainsKey("Border"))
        {
            PropagateIfOmitted("CardStroke", () => resolvedColors["Border"]);
            PropagateIfOmitted("Divider", () => resolvedColors["Border"]);
            if (!framed) PropagateIfOmitted("Frame", () => resolvedColors["Border"]);
        }
        if (overrides.ContainsKey("BorderStrong") && framed)
        {
            PropagateIfOmitted("Frame", () => resolvedColors["BorderStrong"]);
            PropagateIfOmitted("BubbleFrame", () => resolvedColors["BorderStrong"]);
        }
        if (overrides.ContainsKey("Window"))
        {
            PropagateIfOmitted("MicaSolid", () => resolvedColors["Window"]);
            if (!useMica) PropagateIfOmitted("Mica", () => resolvedColors["Window"]);
            PropagateIfOmitted("FloatCardBg", () => resolvedColors["Window"]);
        }
        if (overrides.ContainsKey("Card"))
        {
            PropagateIfOmitted("DropWell", () => resolvedColors["Card"]);
            if (!framed) PropagateIfOmitted("TrayOpenItemBg", () => resolvedColors["Card"]);
        }
        if (overrides.ContainsKey("DialogSurface"))
        {
            if (!framed) PropagateIfOmitted("FloatPillBg", () => resolvedColors["DialogSurface"]);
        }
        if (overrides.ContainsKey("MicaSolid") && framed)
        {
            PropagateIfOmitted("FloatPillBg", () => resolvedColors["MicaSolid"]);
        }
        if (overrides.ContainsKey("Error")) PropagateIfOmitted("Critical", () => resolvedColors["Error"]);
        if (overrides.ContainsKey("Warn")) PropagateIfOmitted("Caution", () => resolvedColors["Warn"]);
        if (overrides.ContainsKey("Success")) PropagateIfOmitted("SuccessBg", () => A(resolvedColors["Success"], dark ? 0.18 : 0.14));
        if (framed)
        {
            PropagateIfOmitted("TrayOpenItemBg", () => resolvedColors["AccentSubtle"]);
            PropagateIfOmitted("WarnPillBg", () => resolvedColors["WarnBg"]);
            PropagateIfOmitted("WarnPillFg", () => resolvedColors["Warn"]);
            PropagateIfOmitted("WarnIconBg", () => resolvedColors["WarnBg"]);
            PropagateIfOmitted("WarnGlyphFill", () => resolvedColors["AskDisc"]);
            PropagateIfOmitted("WarnGlyphStroke", () => resolvedColors["Frame"]);
            PropagateIfOmitted("WarnBadgeFill", () => resolvedColors["Frame"]);
            PropagateIfOmitted("WarnBadgeGlyph", () => resolvedColors["DialogSurface"]);
            PropagateIfOmitted("ConfirmPillBg", () => resolvedColors["AskingBg"]);
            PropagateIfOmitted("ConfirmPillFg", () => resolvedColors["Asking"]);
            PropagateIfOmitted("ConfirmTriangleFill", () => resolvedColors["AskDisc"]);
            PropagateIfOmitted("ConfirmTriangleStroke", () => resolvedColors["Frame"]);
            PropagateIfOmitted("ConfirmTriangleGlyph", () => resolvedColors["Frame"]);
        }

        // Pass 2b: resolve @Token references for solid color tokens (handles chains safely).
        Color ResolveColorExpr(string expr, int depth = 0)
        {
            if (TryParseColorLiteral(expr, out var lit)) return lit;
            if (depth >= 6) return Colors.Transparent;
            var m = TokenRefPattern.Match(expr.Trim());
            if (!m.Success) return Colors.Transparent;
            var target = m.Groups[1].Value;
            Color c;
            if (overrides.TryGetValue(target, out var ov) && ov is JsonValue jv && jv.TryGetValue<string>(out var refStr) && refStr.TrimStart().StartsWith('@'))
                c = ResolveColorExpr(refStr, depth + 1);
            else if (resolvedColors.TryGetValue(target, out var existing))
                c = existing;
            else
                c = Colors.Transparent;
            if (m.Groups[2].Success && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var alpha))
                c = A(c, Math.Clamp(alpha, 0.0, 1.0));
            return c;
        }

        foreach (var (k, node) in overrides)
        {
            if (node is JsonValue v && v.TryGetValue<string>(out var s) && s.TrimStart().StartsWith('@'))
                resolvedColors[k] = ResolveColorExpr(s);
        }

        if (def.RelayPalette is { Count: 4 } rp)
        {
            for (var i = 0; i < 4; i++)
                resolvedColors[$"RelayColor{i + 1}"] = ResolveColorExpr(rp[i]);
        }

        // 3. Build ResourceDictionary with frozen solid + complex brushes.
        var rd = new ResourceDictionary();
        foreach (var (k, c) in resolvedColors)
            rd[k] = c.A == 0 ? Brushes.Transparent : B(c);

        foreach (var (k, node) in overrides)
        {
            if (node is JsonObject obj && TryBuildComplexBrush(obj, s => ResolveColorExpr(s), out var brush) && brush is not null)
                rd[k] = brush;
        }

        // 4. Metrics & typography.
        var skinLine = def.Metrics.SkinLine ?? (framed ? new Thickness(1.5) : new Thickness(1));
        var skinCardBorder = def.Metrics.SkinCardBorder ?? (framed ? new Thickness(1.5, 1.5, 1.5, 3.5) : new Thickness(1));
        var skinStroke = def.Metrics.SkinStroke ?? (framed ? 1.5 : 1.0);
        var skinOutline = def.Metrics.SkinOutline ?? (framed ? new Thickness(1) : new Thickness(0));
        var skinOutlineStroke = def.Metrics.SkinOutlineStroke ?? (framed ? 1.2 : 0.0);

        rd["SkinOnly"] = skinStep ? Visibility.Visible : Visibility.Collapsed;
        rd["SkinLine"] = skinLine;
        rd["SkinCardBorder"] = skinCardBorder;
        rd["SkinStroke"] = skinStroke;
        rd["SkinOutline"] = skinOutline;
        rd["SkinOutlineStroke"] = skinOutlineStroke;
        rd["UiFont"] = UiFont(def.Metrics.UiFont);
        rd["IconFont"] = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        var bgKey = useMica ? "MicaSolid" : "Window";
        var backdropColor = resolvedColors.TryGetValue(bgKey, out var bc)
            ? Color.FromRgb(bc.R, bc.G, bc.B)
            : (dark ? C(0xFF202226) : C(0xFFF3F5F9));

        Current = new ThemeState(
            Id: def.Id,
            BaseSkin: def.BaseSkin,
            Dark: dark,
            UseMica: useMica,
            UseFramedSkin: framed,
            UseCatMark: useCatMark,
            ShowDialogAccentBar: dialogAccentBar,
            ShowSkinStep: skinStep,
            FramedCards: framedCards,
            ShadowScale: shadowScale,
            ListRowCornerRadius: listRowRadius,
            WindowBackgroundKey: bgKey,
            WindowBackdropColor: backdropColor,
            IsBuiltIn: def.IsBuiltIn);

        return rd;
    }

    /// <summary>Builds the preview swatch brush shown for a theme in Settings.</summary>
    public static Brush Swatch(ThemeDefinition def, bool? dark = null)
    {
        var isDark = dark ?? Dark;
        if (def.Swatch is JsonValue sv && sv.TryGetValue<string>(out var hex) && TryParseColorLiteral(hex, out var col))
            return B(col);
        if (def.Swatch is JsonArray arr && arr.Count > 0)
        {
            var list = new List<(Color, double)>();
            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is JsonValue av && av.TryGetValue<string>(out var s) && TryParseColorLiteral(s, out var c))
                    list.Add((c, (i + 1.0) / arr.Count));
            }
            if (list.Count == 1) return B(list[0].Item1);
            if (list.Count > 1) return Bands([.. list]);
        }
        if (def.Swatch is JsonObject obj)
        {
            if (obj["light"] is JsonValue lv && obj["dark"] is JsonValue dv &&
                lv.TryGetValue<string>(out var ls) && dv.TryGetValue<string>(out var ds))
            {
                var chosen = isDark ? ds : ls;
                if (TryParseColorLiteral(chosen, out var c)) return B(c);
            }
            if (TryBuildComplexBrush(obj, s => TryParseColorLiteral(s, out var c) ? c : Colors.Gray, out var complex) && complex is not null)
                return complex;
        }
        if (def.Accent is { UseSystem: false } acc)
        {
            var c = isDark ? (acc.Dark ?? acc.Light ?? C(0xFF0067C0)) : (acc.Light ?? acc.Dark ?? C(0xFF0067C0));
            return B(c);
        }
        var modeColors = isDark ? def.DarkColors : def.LightColors;
        if (modeColors.TryGetValue("Accent", out var ma) && ma is JsonValue mav && mav.TryGetValue<string>(out var mas) && TryParseColorLiteral(mas, out var mac))
            return B(mac);
        if (def.Colors.TryGetValue("Accent", out var ba) && ba is JsonValue bav && bav.TryGetValue<string>(out var bas) && TryParseColorLiteral(bas, out var bac))
            return B(bac);
        return B(Native.Accent());
    }

    static (Color Accent, Color OnAccent) ResolveAccent(ThemeAccentSpec? spec, bool dark)
    {
        if (spec is { UseSystem: false } && (spec.Light is not null || spec.Dark is not null))
        {
            var a = dark ? (spec.Dark ?? Lighten(spec.Light!.Value, 0.45)) : (spec.Light ?? spec.Dark!.Value);
            var on = dark ? (spec.DarkOn ?? Darken(a, 0.75)) : (spec.LightOn ?? Colors.White);
            return (a, on);
        }
        var system = Native.Accent();
        return dark
            ? (Lighten(system, 0.45), Darken(system, 0.75))
            : (system, Colors.White);
    }

    // --------------------------------------------------------- parsing helpers

    static bool TryReadLocalized(JsonNode? node, out string fallback, out Dictionary<string, string> map)
    {
        fallback = "";
        map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (node is null) return false;
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
        {
            fallback = s.Trim();
            return fallback.Length > 0;
        }
        if (node is JsonObject obj)
        {
            foreach (var (k, val) in obj)
            {
                if (val is JsonValue sv && sv.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
                    map[k.Trim()] = text.Trim();
            }
            if (map.TryGetValue("en", out var en)) fallback = en;
            else if (map.TryGetValue("zh", out var zh)) fallback = zh;
            else if (map.Count > 0) fallback = map.Values.First();
            return fallback.Length > 0;
        }
        return false;
    }

    static bool TryParseAccent(JsonNode? node, out ThemeAccentSpec? spec, out string error)
    {
        spec = null;
        error = "";
        if (node is null) return true;
        if (node is not JsonObject obj)
        {
            error = "'accent' must be a JSON object.";
            return false;
        }
        var useSystem = obj["system"]?.GetValue<bool?>() ?? false;
        if (!TryOptionalColor(obj["light"], "accent.light", out var light, out error)) return false;
        if (!TryOptionalColor(obj["dark"], "accent.dark", out var dark, out error)) return false;
        if (!TryOptionalColor(obj["lightOn"], "accent.lightOn", out var lightOn, out error)) return false;
        if (!TryOptionalColor(obj["darkOn"], "accent.darkOn", out var darkOn, out error)) return false;
        spec = new ThemeAccentSpec(useSystem, light, dark, lightOn, darkOn);
        return true;
    }

    static bool TryParseMetrics(JsonNode? node, out ThemeMetricsSpec spec, out string error)
    {
        spec = new ThemeMetricsSpec(null, null, null, null, null, null);
        error = "";
        if (node is null) return true;
        if (node is not JsonObject obj)
        {
            error = "'metrics' must be a JSON object.";
            return false;
        }
        if (!TryOptionalThickness(obj["skinLine"], "metrics.skinLine", out var skinLine, out error)) return false;
        if (!TryOptionalThickness(obj["skinCardBorder"], "metrics.skinCardBorder", out var skinCardBorder, out error)) return false;
        if (!TryOptionalDouble(obj["skinStroke"], "metrics.skinStroke", 0, 8, out var skinStroke, out error)) return false;
        if (!TryOptionalThickness(obj["skinOutline"], "metrics.skinOutline", out var skinOutline, out error)) return false;
        if (!TryOptionalDouble(obj["skinOutlineStroke"], "metrics.skinOutlineStroke", 0, 8, out var skinOutlineStroke, out error)) return false;
        var uiFont = obj["uiFont"]?.GetValue<string?>()?.Trim();
        if (uiFont is { Length: > 160 }) { error = "metrics.uiFont is too long."; return false; }
        spec = new ThemeMetricsSpec(skinLine, skinCardBorder, skinStroke, skinOutline, skinOutlineStroke, string.IsNullOrEmpty(uiFont) ? null : uiFont);
        return true;
    }

    static bool TryParseTokenMap(JsonNode? node, string section, out Dictionary<string, JsonNode> map, out string error)
    {
        map = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        error = "";
        if (node is null) return true;
        if (node is not JsonObject obj)
        {
            error = $"'{section}' must be a JSON object.";
            return false;
        }
        foreach (var (k, v) in obj)
        {
            if (v is null) continue;
            if (v is JsonValue jv && jv.TryGetValue<string>(out var s))
            {
                if (!IsValidColorOrRef(s))
                {
                    error = $"Invalid colour or reference '{s}' at {section}.{k}.";
                    return false;
                }
                map[k] = v.DeepClone();
            }
            else if (v is JsonObject bo)
            {
                if (!ValidateComplexBrushSpec(bo, $"{section}.{k}", out error)) return false;
                map[k] = v.DeepClone();
            }
            else
            {
                error = $"Unsupported value type at {section}.{k}.";
                return false;
            }
        }
        return true;
    }

    static bool ValidateSwatchSpec(JsonNode node, out string error)
    {
        error = "";
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
        {
            if (TryParseColorLiteral(s, out _)) return true;
            error = $"Invalid swatch colour '{s}'.";
            return false;
        }
        if (node is JsonArray arr)
        {
            if (arr.Count is < 1 or > 8) { error = "swatch array must contain 1 to 8 colours."; return false; }
            foreach (var item in arr)
            {
                if (item is not JsonValue iv || !iv.TryGetValue<string>(out var hs) || !TryParseColorLiteral(hs, out _))
                {
                    error = "Every swatch array entry must be a valid hex colour.";
                    return false;
                }
            }
            return true;
        }
        if (node is JsonObject obj)
        {
            if (obj["light"] is not null || obj["dark"] is not null)
            {
                if (!TryOptionalColor(obj["light"], "swatch.light", out var l, out error)) return false;
                if (!TryOptionalColor(obj["dark"], "swatch.dark", out var d, out error)) return false;
                if (l is null && d is null) { error = "swatch must specify light/dark colours."; return false; }
                return true;
            }
            return ValidateComplexBrushSpec(obj, "swatch", out error);
        }
        error = "Invalid swatch specification.";
        return false;
    }

    static bool ValidateComplexBrushSpec(JsonObject obj, string path, out string error)
    {
        error = "";
        var type = (obj["type"]?.GetValue<string?>() ?? "").Trim().ToLowerInvariant();
        if (type == "linear")
        {
            if (obj["stops"] is JsonArray stops)
            {
                if (stops.Count < 2) { error = $"{path}: linear gradient needs at least 2 stops."; return false; }
                foreach (var st in stops)
                {
                    if (st is not JsonObject so || so["color"]?.GetValue<string?>() is not { } cs || !IsValidColorOrRef(cs))
                    { error = $"{path}: invalid linear gradient stop colour."; return false; }
                    if (!TryGetDouble(so["offset"], out var off) || off < 0 || off > 1)
                    { error = $"{path}: linear gradient stop offset must be 0..1."; return false; }
                }
                return true;
            }
            var from = obj["from"]?.GetValue<string?>();
            var to = obj["to"]?.GetValue<string?>();
            if (from is null || to is null || !IsValidColorOrRef(from) || !IsValidColorOrRef(to))
            { error = $"{path}: linear gradient needs 'from' and 'to' or 'stops'."; return false; }
            return true;
        }
        if (type == "bands")
        {
            if (obj["stops"] is not JsonArray stops || stops.Count < 1)
            { error = $"{path}: bands brush needs at least 1 stop."; return false; }
            foreach (var st in stops)
            {
                if (st is not JsonObject so || so["color"]?.GetValue<string?>() is not { } cs || !IsValidColorOrRef(cs))
                { error = $"{path}: invalid bands stop colour."; return false; }
                if (!TryGetDouble(so["end"], out var end) || end < 0 || end > 1)
                { error = $"{path}: bands stop 'end' must be 0..1."; return false; }
            }
            return true;
        }
        if (type == "dots")
        {
            var c = obj["color"]?.GetValue<string?>();
            if (c is null || !IsValidColorOrRef(c)) { error = $"{path}: dots brush needs a valid 'color'."; return false; }
            if (obj["spacing"] is not null && (!TryGetDouble(obj["spacing"], out var sp) || sp < 2 || sp > 64))
            { error = $"{path}: dots spacing must be 2..64."; return false; }
            if (obj["radius"] is not null && (!TryGetDouble(obj["radius"], out var rd) || rd <= 0 || rd > 16))
            { error = $"{path}: dots radius must be > 0 and <= 16."; return false; }
            return true;
        }
        error = $"{path}: unknown brush type '{type}' (expected 'linear', 'bands', or 'dots').";
        return false;
    }

    static bool TryBuildComplexBrush(JsonObject obj, Func<string, Color> resolve, out Brush? brush)
    {
        brush = null;
        var type = (obj["type"]?.GetValue<string?>() ?? "").Trim().ToLowerInvariant();
        if (type == "linear")
        {
            var start = ReadPoint(obj["start"], new Point(0, 0));
            var end = ReadPoint(obj["end"], new Point(1, 1));
            var lg = new LinearGradientBrush { StartPoint = start, EndPoint = end };
            if (obj["stops"] is JsonArray stops)
            {
                foreach (var st in stops.OfType<JsonObject>())
                {
                    var col = resolve(st["color"]!.GetValue<string>());
                    TryGetDouble(st["offset"], out var off);
                    lg.GradientStops.Add(new GradientStop(col, Math.Clamp(off, 0, 1)));
                }
            }
            else
            {
                lg.GradientStops.Add(new GradientStop(resolve(obj["from"]!.GetValue<string>()), 0));
                lg.GradientStops.Add(new GradientStop(resolve(obj["to"]!.GetValue<string>()), 1));
            }
            lg.Freeze();
            brush = lg;
            return true;
        }
        if (type == "bands" && obj["stops"] is JsonArray bstops)
        {
            var list = new List<(Color, double)>();
            foreach (var st in bstops.OfType<JsonObject>())
            {
                var col = resolve(st["color"]!.GetValue<string>());
                TryGetDouble(st["end"], out var end);
                list.Add((col, Math.Clamp(end, 0, 1)));
            }
            brush = Bands([.. list]);
            return true;
        }
        if (type == "dots")
        {
            var col = resolve(obj["color"]!.GetValue<string>());
            var spacing = obj["spacing"] is not null && TryGetDouble(obj["spacing"], out var sp) ? Math.Clamp(sp, 2, 64) : 6.0;
            var radius = obj["radius"] is not null && TryGetDouble(obj["radius"], out var r) ? Math.Clamp(r, 0.25, 16) : 1.0;
            brush = Dots(col, spacing, radius);
            return true;
        }
        return false;
    }

    static Point ReadPoint(JsonNode? node, Point fallback)
    {
        if (node is JsonArray a && a.Count == 2 && TryGetDouble(a[0], out var x) && TryGetDouble(a[1], out var y))
            return new Point(x, y);
        return fallback;
    }

    static bool TryOptionalColor(JsonNode? node, string path, out Color? color, out string error)
    {
        color = null;
        error = "";
        if (node is null) return true;
        if (node is JsonValue v && v.TryGetValue<string>(out var s) && TryParseColorLiteral(s, out var c))
        {
            color = c;
            return true;
        }
        error = $"Invalid colour at {path}.";
        return false;
    }

    static bool TryOptionalDouble(JsonNode? node, string path, double min, double max, out double? val, out string error)
    {
        val = null;
        error = "";
        if (node is null) return true;
        if (TryGetDouble(node, out var d) && d >= min && d <= max)
        {
            val = d;
            return true;
        }
        error = $"{path} must be a number between {min} and {max}.";
        return false;
    }

    static bool TryOptionalThickness(JsonNode? node, string path, out Thickness? t, out string error)
    {
        t = null;
        error = "";
        if (node is null) return true;
        if (TryGetDouble(node, out var uniform))
        {
            if (uniform < 0 || uniform > 12) { error = $"{path} must be 0..12."; return false; }
            t = new Thickness(uniform);
            return true;
        }
        if (node is JsonValue v && v.TryGetValue<string>(out var s))
        {
            var parts = s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var nums = new double[parts.Length];
            for (var i = 0; i < parts.Length; i++)
            {
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out nums[i]) || nums[i] < 0 || nums[i] > 12)
                { error = $"Invalid thickness '{s}' at {path}."; return false; }
            }
            if (nums.Length == 1) { t = new Thickness(nums[0]); return true; }
            if (nums.Length == 2) { t = new Thickness(nums[0], nums[1], nums[0], nums[1]); return true; }
            if (nums.Length == 4) { t = new Thickness(nums[0], nums[1], nums[2], nums[3]); return true; }
        }
        error = $"Invalid thickness at {path} (expected number or 'L,T,R,B').";
        return false;
    }

    static bool TryGetDouble(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue v) return false;
        if (v.TryGetValue<double>(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)) { value = d; return true; }
        if (v.TryGetValue<int>(out var i)) { value = i; return true; }
        return false;
    }

    static bool IsValidColorOrRef(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var trimmed = s.Trim();
        if (TryParseColorLiteral(trimmed, out _)) return true;
        var m = TokenRefPattern.Match(trimmed);
        if (!m.Success) return false;
        if (m.Groups[2].Success && (!double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) || a < 0 || a > 1))
            return false;
        return true;
    }

    internal static bool TryParseColorLiteral(string? raw, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        if (s.Equals("transparent", StringComparison.OrdinalIgnoreCase)) { color = Colors.Transparent; return true; }
        if (!s.StartsWith('#')) return false;
        var hex = s[1..];
        if (hex.Length == 3)
        {
            if (!byte.TryParse($"{hex[0]}{hex[0]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
                !byte.TryParse($"{hex[1]}{hex[1]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
                !byte.TryParse($"{hex[2]}{hex[2]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                return false;
            color = Color.FromRgb(r, g, b);
            return true;
        }
        if (hex.Length == 4)
        {
            if (!byte.TryParse($"{hex[0]}{hex[0]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a) ||
                !byte.TryParse($"{hex[1]}{hex[1]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
                !byte.TryParse($"{hex[2]}{hex[2]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
                !byte.TryParse($"{hex[3]}{hex[3]}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                return false;
            color = Color.FromArgb(a, r, g, b);
            return true;
        }
        if (hex.Length == 6)
        {
            if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return false;
            color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
        if (hex.Length == 8)
        {
            if (!uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var argb)) return false;
            color = C(argb);
            return true;
        }
        return false;
    }

    // --------------------------------------------------------- brush helpers

    static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Color A(Color c, double alpha) => Color.FromArgb((byte)Math.Clamp(alpha * 255.0, 0, 255), c.R, c.G, c.B);

    static FontFamily UiFont(string? customPrimary = null)
    {
        var fallback = "Segoe UI Variable Text, Segoe UI, " + (L.Code switch
        {
            "zh-Hant" => "Microsoft JhengHei UI",
            "ja" => "Yu Gothic UI, Meiryo UI",
            "ko" => "Malgun Gothic",
            _ => "Microsoft YaHei UI",
        });
        return new FontFamily(string.IsNullOrWhiteSpace(customPrimary) ? fallback : $"{customPrimary}, {fallback}");
    }

    /// <summary>Halftone: a dot every <paramref name="spacing"/> px.</summary>
    static Brush Dots(Color c, double spacing = 6, double radius = 1)
    {
        var center = spacing / 2.0;
        var dot = new GeometryDrawing(B(c), null, new EllipseGeometry(new Point(center, center), radius, radius));
        var b = new DrawingBrush(dot)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, spacing, spacing),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, spacing, spacing),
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

    static Color Lighten(Color c, double t) =>
        Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
    static Color Darken(Color c, double t) =>
        Color.FromRgb((byte)(c.R * (1 - t)), (byte)(c.G * (1 - t)), (byte)(c.B * (1 - t)));
}
