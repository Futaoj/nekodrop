// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace NekoDrop;

/// <summary>
/// A question with two answers, in the app's card style instead of a Win32
/// message box. Used for clearing the transfer history; the action button is
/// named after what it does and Cancel stays the default, so Enter never
/// destroys anything.
/// </summary>
public partial class ConfirmWindow : Window
{
    /// <summary>The question, cut at its first question mark so it reads as the
    /// heading and the rest as the note; a language without one keeps it whole.</summary>
    public ConfirmWindow(string title, string ask, string action)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        PillText.Text = L.T("dialog.ask");
        CancelButton.Content = L.T("set.cancel");
        ConfirmButton.Content = action;
        var mark = ask.IndexOfAny(['?', '？']);
        if (mark >= 0 && mark < ask.Length - 1)
        {
            LeadText.Text = ask[..(mark + 1)].Trim();
            BodyText.Text = ask[(mark + 1)..].Trim();
        }
        else
        {
            LeadText.Text = ask.Trim();
            BodyText.Visibility = Visibility.Collapsed;
        }
        RefreshThemeVisuals();
        Loaded += (_, _) =>
        {
            ClampToOwnerScreen();
            CancelButton.Focus();
        };
    }

    static readonly Brush AmberFill = Frozen(0xF5, 0xC2, 0x42);
    static readonly Brush AmberInk = Frozen(0xA5, 0x6A, 0x00);
    static readonly Brush GlyphInk = Frozen(0x1A, 0x1A, 0x1A);

    static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public void RefreshThemeVisuals()
    {
        var manga = Theme.Manga;
        CardShadow.Opacity = manga ? 0 : 0.22;
        TopAccentRow.Height = manga ? new GridLength(0) : new GridLength(4);
        TopAccentBar.Visibility = manga ? Visibility.Collapsed : Visibility.Visible;
        if (manga)
        {
            // Comic: the yellow warning triangle in the ink line; ink: white with
            // the ink line, so the shape alone carries the warning.
            PillBadge.SetResourceReference(Border.BackgroundProperty, "AskingBg");
            PillText.SetResourceReference(TextBlock.ForegroundProperty, Theme.ComicInUse ? "Asking" : "Text");
            WarnTriangle.SetResourceReference(Shape.FillProperty, Theme.ComicInUse ? "AskDisc" : "DialogSurface");
            WarnTriangle.SetResourceReference(Shape.StrokeProperty, "Frame");
            BangStem.SetResourceReference(Shape.FillProperty, "Frame");
            BangDot.SetResourceReference(Shape.FillProperty, "Frame");
        }
        else
        {
            PillBadge.SetResourceReference(Border.BackgroundProperty, "AccentSubtle");
            PillText.SetResourceReference(TextBlock.ForegroundProperty, "AccentText");
            WarnTriangle.Fill = AmberFill;
            WarnTriangle.Stroke = AmberInk;
            BangStem.Fill = GlyphInk;
            BangDot.Fill = GlyphInk;
        }
    }

    internal static bool Show(Window? owner, string title, string ask, string action)
    {
        var window = new ConfirmWindow(title, ask, action);
        if (owner is { IsVisible: true }) window.Owner = owner;
        return window.ShowDialog() == true;
    }

    /// <summary>
    /// CenterOwner centers on the panel, not on the monitor: a panel glued to
    /// the right edge would otherwise push the card partly off-screen. Clamp it
    /// inside the owner monitor's work area after the first layout.
    /// </summary>
    void ClampToOwnerScreen()
    {
        if (Owner is not { IsVisible: true } owner) return;
        var area = Native.WorkAreaOf(owner);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        var maxLeft = Math.Max(area.Left, area.Right - width);
        var maxTop = Math.Max(area.Top, area.Bottom - height);
        Left = Math.Min(Math.Max(Left, area.Left), maxLeft);
        Top = Math.Min(Math.Max(Top, area.Top), maxTop);
    }

    void HeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
