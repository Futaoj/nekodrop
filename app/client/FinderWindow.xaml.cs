// SPDX-License-Identifier: GPL-2.0-only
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
        if (chrome) Native.Chrome(this, caption: 36);
        DataContext = App.Instance.Model;
        Radar.FinderMode = true;
    }

    void CloseLight_Click(object sender, RoutedEventArgs e) => Close();

    void MinLight_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void ZoomLight_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void Settings_Click(object sender, RoutedEventArgs e) => App.Instance.ShowSettings("general");

    // A file dropped on a tile: WPF offers the drop to the element under the pointer,
    // and the icon and labels are their own visuals, so the window decides instead.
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
