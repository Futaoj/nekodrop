// SPDX-License-Identifier: GPL-2.0-only
using System.Windows;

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
}
