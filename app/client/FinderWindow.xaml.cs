// SPDX-License-Identifier: GPL-2.0-only
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace NekoDrop;

/// <summary>
/// The "completely like Finder" window (Settings.FinderLook): a single AirDrop
/// window laid out like macOS, with no history, file list or status bar. It is
/// the panel's replacement, not a mode inside it, so the small panel keeps its
/// own look for everyone who leaves the setting off.
/// </summary>
public partial class FinderWindow : Window
{
    public FinderWindow(bool chrome = true)
    {
        InitializeComponent();
        if (chrome)
        {
            Native.Chrome(this, caption: 36);
            SquareBottomCorners();
        }
        DataContext = App.Instance.Model;
        Radar.FinderMode = true;
    }

    void CloseLight_Click(object sender, RoutedEventArgs e) => Close();

    void MinLight_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void ZoomLight_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Settings_Click(object sender, RoutedEventArgs e) => App.Instance.ShowSettings("general");

    // Windows 11 rounds every window; the Finder window looks like a sheet, so the
    // bottom corners stay square while DWM still rounds the top ones.
    const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    const int DWMWCP_DONOTROUND = 1;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    void SquareBottomCorners()
    {
        SourceInitialized += (_, _) =>
        {
            var value = DWMWCP_DONOTROUND;
            try { DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref value, sizeof(int)); }
            catch (DllNotFoundException) { }
        };
    }

    // The tiles accept a drop through RadarView, but WPF only offers the drop to the
    // element under the pointer: the icon and the labels are their own visuals, so a
    // file held over a device showed the "no" cursor. The window decides instead, for
    // whatever lies under the pointer.
    void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        var target = DeviceAt(e.GetPosition(this));
        e.Effects = target is { Busy: false } && DropData.CanDrop(e.Data)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DeviceAt(e.GetPosition(this)) is not { Busy: false } target) return;
        if (DropData.ExtractDropped(e.Data) is { Length: > 0 } files) Radar.DropFiles(target, files);
    }

    Device? DeviceAt(Point point)
    {
        DependencyObject? hit = InputHitTest(point) as DependencyObject;
        while (hit is not null)
        {
            if (hit is FrameworkElement { Tag: Device device }) return device;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return null;
    }
}
