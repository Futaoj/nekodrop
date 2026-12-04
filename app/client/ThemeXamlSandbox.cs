// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Xml;

namespace NekoDrop;

/// <summary>
/// Strict XML AST whitelist validator and loader for theme-provided <c>styles.xaml</c>.
/// Allows theme creators to completely redefine control templates, menus, cards,
/// animations and vector artwork while blocking WPF XAML gadget/RCE vectors
/// (ObjectDataProvider, x:Code, x:Static, arbitrary clr-namespace, external URIs, DTDs).
/// </summary>
public static class ThemeXamlSandbox
{
    public const int MaxXamlBytes = 512 * 1024;
    const int MaxNodes = 4500;
    const int MaxDepth = 36;

    const string WpfNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
    const string ShellNs = "clr-namespace:System.Windows.Shell;assembly=PresentationFramework";

    static readonly HashSet<string> AllowedElements = new(StringComparer.Ordinal)
    {
        // Root & styling
        "ResourceDictionary", "Style", "Setter", "ControlTemplate", "DataTemplate",
        "Trigger", "MultiTrigger", "DataTrigger", "MultiDataTrigger", "Condition",
        // Storyboards & animations
        "BeginStoryboard", "StopStoryboard", "Storyboard",
        "DoubleAnimation", "ColorAnimation", "ThicknessAnimation", "PointAnimation",
        "CubicEase", "QuadraticEase", "SineEase", "ExponentialEase", "CircleEase", "BackEase", "PowerEase",
        // Layout & chrome panels
        "Grid", "Border", "StackPanel", "DockPanel", "WrapPanel", "Canvas", "UniformGrid",
        "Viewbox", "ScrollViewer", "Popup", "Decorator", "ContentPresenter", "ItemsPresenter",
        "Track", "Thumb", "RepeatButton", "ToggleButton", "Separator",
        // Visuals & typography
        "TextBlock", "Run", "Image", "Rectangle", "Ellipse", "Line", "Path", "Polygon", "Polyline",
        // Brushes & drawing
        "SolidColorBrush", "LinearGradientBrush", "RadialGradientBrush", "DrawingBrush", "ImageBrush",
        "GradientStop", "GeometryDrawing", "DrawingGroup", "ImageDrawing",
        "EllipseGeometry", "RectangleGeometry", "LineGeometry", "PathGeometry", "CombinedGeometry", "GeometryGroup",
        "PathFigure", "LineSegment", "BezierSegment", "QuadraticBezierSegment", "ArcSegment", "PolyLineSegment",
        // Effects & transforms
        "DropShadowEffect", "BlurEffect",
        "TranslateTransform", "ScaleTransform", "RotateTransform", "SkewTransform", "TransformGroup",
        // Grid & primitive resources
        "RowDefinition", "ColumnDefinition", "CornerRadius", "Thickness", "GridLength", "FontFamily", "Color", "Point", "Rect",
    };

    static readonly HashSet<string> ForbiddenPropertyElements = new(StringComparer.Ordinal)
    {
        "MergedDictionaries", "Source", "InputBindings", "CommandBindings", "Resources",
    };

    static readonly HashSet<string> AllowedXamlAttributes = new(StringComparer.Ordinal)
    {
        "Key", "Name",
    };

    static readonly HashSet<string> ForbiddenAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Source", "UriSource", "Command", "CommandTarget", "CommandParameter",
        "Click", "Loaded", "Unloaded", "Initialized", "PreviewMouseDown", "PreviewMouseUp",
        "MouseDown", "MouseUp", "MouseLeftButtonDown", "MouseLeftButtonUp", "MouseRightButtonDown",
        "MouseRightButtonUp", "MouseEnter", "MouseLeave", "MouseMove", "KeyDown", "KeyUp",
        "PreviewKeyDown", "PreviewKeyUp", "Checked", "Unchecked", "TextChanged", "SelectionChanged",
        "Drop", "DragOver", "DragEnter", "DragLeave", "GotFocus", "LostFocus", "SizeChanged",
    };

    static readonly Regex AssetUriPattern = new(@"^asset://([A-Za-z0-9_./-]+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex ForbiddenUriScheme = new(@"\b(?:https?|ftp|file|pack|mailto|ms-appx|javascript):", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex SafeTemplatedBinding = new(
        @"^\{Binding\s+(?:Path=)?[A-Za-z_][A-Za-z0-9_.]*(?:\s*,\s*(?:Mode=(?:OneWay|TwoWay|OneTime)|RelativeSource=\{RelativeSource\s+TemplatedParent\}))*\s*\}$",
        RegexOptions.Compiled);
    static readonly Regex SafeMarkupExtension = new(
        @"^\{(?:DynamicResource|StaticResource|TemplateBinding)\s+[A-Za-z0-9_.:-]+\}$|^\{x:Null\}$|^\{x:Type\s+[A-Za-z][A-Za-z0-9_]*\}$",
        RegexOptions.Compiled);

    /// <summary>
    /// Validates <paramref name="xaml"/> against the strict visual whitelist and rewrites
    /// any <c>asset://...</c> references into safe in-memory <c>{DynamicResource ThemeAsset:...}</c> lookups.
    /// </summary>
    public static bool TrySanitize(
        string xaml,
        IReadOnlySet<string>? availableAssets,
        out string sanitizedXaml,
        out string error)
    {
        sanitizedXaml = "";
        error = "";
        if (string.IsNullOrWhiteSpace(xaml))
        {
            error = "styles.xaml is empty.";
            return false;
        }
        if (Encoding.UTF8.GetByteCount(xaml) > MaxXamlBytes)
        {
            error = $"styles.xaml exceeds maximum size ({MaxXamlBytes / 1024} KB).";
            return false;
        }

        XmlDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxXamlBytes,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var sr = new StringReader(xaml);
            using var reader = XmlReader.Create(sr, settings);
            doc = new XmlDocument { XmlResolver = null };
            doc.Load(reader);
        }
        catch (Exception ex)
        {
            error = $"Invalid styles.xaml XML: {ex.Message}";
            return false;
        }

        if (doc.DocumentElement is not { } root)
        {
            error = "styles.xaml has no root element.";
            return false;
        }
        if (root.NamespaceURI != WpfNs || root.LocalName != "ResourceDictionary")
        {
            error = "styles.xaml root must be <ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">.";
            return false;
        }

        var nodeCount = 0;
        if (!ValidateElement(root, 0, ref nodeCount, availableAssets, out error))
            return false;

        var sb = new StringBuilder();
        using (var xw = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false }))
            doc.Save(xw);
        sanitizedXaml = sb.ToString();
        return true;
    }

    /// <summary>Validates, sanitizes, and parses <paramref name="xaml"/> into a WPF ResourceDictionary.</summary>
    public static bool TryLoad(
        string xaml,
        IReadOnlySet<string>? availableAssets,
        out ResourceDictionary? dictionary,
        out string error)
    {
        dictionary = null;
        if (!TrySanitize(xaml, availableAssets, out var safeXaml, out error))
            return false;
        try
        {
            var parsed = XamlReader.Parse(safeXaml);
            if (parsed is not ResourceDictionary rd)
            {
                error = "styles.xaml did not evaluate to a ResourceDictionary.";
                return false;
            }
            if (rd.MergedDictionaries.Count > 0 || rd.Source is not null)
            {
                error = "styles.xaml may not merge external dictionaries or set Source.";
                return false;
            }
            dictionary = rd;
            return true;
        }
        catch (Exception ex)
        {
            error = $"styles.xaml parse failed: {ex.Message}";
            return false;
        }
    }

    static bool ValidateElement(
        XmlElement el,
        int depth,
        ref int nodeCount,
        IReadOnlySet<string>? availableAssets,
        out string error)
    {
        error = "";
        if (++nodeCount > MaxNodes) { error = $"styles.xaml exceeds node limit ({MaxNodes})."; return false; }
        if (depth > MaxDepth) { error = $"styles.xaml exceeds nesting depth limit ({MaxDepth})."; return false; }

        if (el.NamespaceURI != WpfNs)
        {
            error = $"Forbidden XML namespace '{el.NamespaceURI}' on <{el.Name}>.";
            return false;
        }

        var local = el.LocalName;
        var dot = local.IndexOf('.');
        if (dot > 0)
        {
            var owner = local[..dot];
            var prop = local[(dot + 1)..];
            if (!AllowedElements.Contains(owner))
            {
                error = $"Element '{owner}' is not allowed in styles.xaml.";
                return false;
            }
            if (ForbiddenPropertyElements.Contains(prop))
            {
                error = $"Property element '<{local}>' is not allowed in styles.xaml.";
                return false;
            }
        }
        else if (!AllowedElements.Contains(local))
        {
            error = $"Element '<{local}>' is not allowed in styles.xaml.";
            return false;
        }

        var attrs = el.Attributes.Cast<XmlAttribute>().ToList();
        foreach (var attr in attrs)
        {
            // Namespace declarations
            if (attr.Prefix == "xmlns" || attr.Name == "xmlns")
            {
                if (attr.Value != WpfNs && attr.Value != XamlNs && attr.Value != ShellNs)
                {
                    error = $"Forbidden xmlns declaration '{attr.Value}' in styles.xaml.";
                    return false;
                }
                continue;
            }

            if (attr.NamespaceURI == XamlNs)
            {
                if (!AllowedXamlAttributes.Contains(attr.LocalName))
                {
                    error = $"Forbidden x:{attr.LocalName} attribute in styles.xaml.";
                    return false;
                }
            }
            else if (attr.NamespaceURI == ShellNs)
            {
                if (attr.LocalName != "WindowChrome.IsHitTestVisibleInChrome")
                {
                    error = $"Only WindowChrome.IsHitTestVisibleInChrome is allowed from System.Windows.Shell (found '{attr.LocalName}').";
                    return false;
                }
            }
            else if (!string.IsNullOrEmpty(attr.NamespaceURI) && attr.NamespaceURI != WpfNs)
            {
                error = $"Forbidden attribute namespace '{attr.NamespaceURI}' on '{attr.Name}'.";
                return false;
            }
            else
            {
                var isImageSourceAttr = (local == "Image" && attr.LocalName == "Source") ||
                                        (local == "ImageBrush" && attr.LocalName == "ImageSource") ||
                                        (local == "ImageDrawing" && attr.LocalName == "ImageSource") ||
                                        (local == "Setter" && attr.LocalName == "Value");

                if (!isImageSourceAttr && ForbiddenAttributes.Contains(attr.LocalName))
                {
                    error = $"Attribute '{attr.LocalName}' is not allowed in styles.xaml.";
                    return false;
                }

                // Rewrite asset:// references cleanly to safe DynamicResource keys
                var val = attr.Value.Trim();
                if (AssetUriPattern.Match(val) is { Success: true } am)
                {
                    var rel = NormalizeAssetPath(am.Groups[1].Value);
                    if (rel is null)
                    {
                        error = $"Invalid asset path '{val}' in styles.xaml.";
                        return false;
                    }
                    if (availableAssets is not null && !availableAssets.Contains(rel))
                    {
                        error = $"styles.xaml references missing asset '{val}'.";
                        return false;
                    }
                    attr.Value = $"{{DynamicResource ThemeAsset:{rel}}}";
                    continue;
                }

                if (local == "Image" && attr.LocalName == "Source")
                {
                    if (!val.StartsWith("{DynamicResource ThemeAsset:", StringComparison.Ordinal))
                    {
                        error = $"Image.Source in styles.xaml must use an asset:// reference (found '{val}').";
                        return false;
                    }
                }
                if ((local is "ImageBrush" or "ImageDrawing") && attr.LocalName == "ImageSource")
                {
                    if (!val.StartsWith("{DynamicResource ThemeAsset:", StringComparison.Ordinal))
                    {
                        error = $"{local}.ImageSource in styles.xaml must use an asset:// reference (found '{val}').";
                        return false;
                    }
                }
            }

            if (!ValidateAttributeValue(attr.Name, attr.Value, out error))
                return false;
        }

        foreach (XmlNode child in el.ChildNodes)
        {
            if (child is XmlElement childEl)
            {
                if (!ValidateElement(childEl, depth + 1, ref nodeCount, availableAssets, out error))
                    return false;
            }
            else if (child is XmlText or XmlWhitespace or XmlSignificantWhitespace)
            {
                if (!ValidateTextContent(child.Value ?? "", out error))
                    return false;
            }
            else if (child is XmlCDataSection)
            {
                error = "CDATA sections are not allowed in styles.xaml.";
                return false;
            }
        }
        return true;
    }

    static bool ValidateAttributeValue(string attrName, string raw, out string error)
    {
        error = "";
        var val = raw.Trim();
        if (val.Length == 0) return true;
        if (ForbiddenUriScheme.IsMatch(val) || val.Contains("\\\\", StringComparison.Ordinal))
        {
            error = $"External or local file URI not allowed in attribute '{attrName}'.";
            return false;
        }
        if (val.StartsWith('{') && !val.StartsWith("{}", StringComparison.Ordinal))
        {
            if (val.Contains("x:Static", StringComparison.OrdinalIgnoreCase) ||
                val.Contains("ObjectDataProvider", StringComparison.OrdinalIgnoreCase) ||
                val.Contains("MethodName", StringComparison.OrdinalIgnoreCase))
            {
                error = $"Forbidden markup extension in attribute '{attrName}'.";
                return false;
            }
            if (SafeMarkupExtension.IsMatch(val)) return true;
            if (val.Contains("RelativeSource TemplatedParent", StringComparison.Ordinal) && SafeTemplatedBinding.IsMatch(val))
                return true;
            // Allow simple {Binding PropName} inside DataTemplate/ControlTemplate (no Method/Source/ElementName)
            if (Regex.IsMatch(val, @"^\{Binding\s+(?:Path=)?[A-Za-z_][A-Za-z0-9_.]*\}$"))
                return true;
            error = $"Unsupported markup extension '{val}' in attribute '{attrName}'.";
            return false;
        }
        return true;
    }

    static bool ValidateTextContent(string text, out string error)
    {
        error = "";
        if (ForbiddenUriScheme.IsMatch(text))
        {
            error = "External URI not allowed in styles.xaml text content.";
            return false;
        }
        return true;
    }

    internal static string? NormalizeAssetPath(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var norm = raw.Trim().Replace('\\', '/').TrimStart('/');
        if (norm.Length == 0 || norm.Length > 128) return null;
        if (norm.Contains("..", StringComparison.Ordinal) || norm.Contains(':')) return null;
        foreach (var ch in norm)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '/' or '.' or '-' or '_'))
                return null;
        }
        return norm.ToLowerInvariant();
    }
}
