// SPDX-License-Identifier: GPL-2.0-only
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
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
        App.Instance.Model.Files.CollectionChanged += OnFilesChanged;
        Closed += (_, _) =>
        {
            App.Instance.Model.Files.CollectionChanged -= OnFilesChanged;
            // A closed window consumes its staged batch. Keep the files while
            // it stays open so the same batch can still be sent to many devices.
            App.Instance.Model.Files.Clear();
        };
        UpdateSendCount();
        Loaded += (_, _) => RestorePlace();
        Closing += (_, _) => SavePlace();
    }

    void OnFilesChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateSendCount();

    void UpdateSendCount()
    {
        var count = App.Instance.Model.Files.Count;
        SendCountBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearStagedButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SendCount.Text = count.ToString();
    }

    /// <summary>The window comes back where it was left, as Finder windows do.</summary>
    void RestorePlace()
    {
        var s = App.Instance.Settings;
        if (!double.IsFinite(s.FinderWidth) || !double.IsFinite(s.FinderHeight) ||
            s.FinderWidth < MinWidth || s.FinderHeight < MinHeight) return;
        Width = s.FinderWidth;
        Height = s.FinderHeight;
        // Older settings already saved negative monitor coordinates. A saved
        // size distinguishes them from the default placement.
        if (double.IsFinite(s.FinderLeft) && double.IsFinite(s.FinderTop))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.FinderLeft;
            Top = s.FinderTop;
            // A monitor may be gone: keep at least a corner on the screen it would land in.
            var screen = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth;
            var bottom = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight;
            if (Left > screen - 80) Left = screen - 80;
            if (Top > bottom - 40) Top = bottom - 40;
            if (Left < SystemParameters.VirtualScreenLeft - Width + 80) Left = SystemParameters.VirtualScreenLeft;
            if (Top < SystemParameters.VirtualScreenTop) Top = SystemParameters.VirtualScreenTop;
        }
    }

    void SavePlace()
    {
        var s = App.Instance.Settings;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (b.Width < MinWidth || b.Height < MinHeight) return;
        s.FinderLeft = b.Left;
        s.FinderTop = b.Top;
        s.FinderWidth = b.Width;
        s.FinderHeight = b.Height;
        s.Save();
    }
    void CloseLight_Click(object sender, RoutedEventArgs e) => Close();

    void MinLight_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void ZoomLight_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    void ClearStaged_Click(object sender, RoutedEventArgs e) => App.Instance.Model.Files.Clear();

    void Settings_Click(object sender, RoutedEventArgs e) => App.Instance.ShowSettings("general");

    /// <summary>The triangle next to the title: stage files, then click a device.</summary>
    void SendMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (Application.Current.TryFindResource("WinContextMenu") is Style menuStyle) menu.Style = menuStyle;

        var files = App.Instance.Model.Files;
        var add = new MenuItem { Header = L.T("airdrop.addFiles") };
        if (Application.Current.TryFindResource("WinMenuItem") is Style itemStyle) add.Style = itemStyle;
        add.Click += (_, _) => PickFiles();
        menu.Items.Add(add);

        if (files.Count > 0)
        {
            var clear = new MenuItem { Header = L.F("airdrop.clearFiles", files.Count) };
            if (Application.Current.TryFindResource("WinMenuItem") is Style clearStyle) clear.Style = clearStyle;
            clear.Click += (_, _) => files.Clear();
            menu.Items.Add(clear);
        }

        menu.PlacementTarget = SendMenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    void PickFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = L.T("pick.files") };
        if (Native.ShowDialog(this, dlg, dlg.Title) != true) return;
        foreach (var f in dlg.FileNames)
            if (!App.Instance.Model.Files.Contains(f)) App.Instance.Model.Files.Add(f);
    }

    // A file dropped on a tile: WPF offers the drop to the element under the pointer,
    // and the icon and labels are their own visuals, so the window decides instead.
    Device? _dragOver;
    DateTime _dragLogAt;

    void Window_PreviewDragEnter(object sender, DragEventArgs e) => Window_PreviewDragOver(sender, e);

    void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        var target = DeviceAt(e.GetPosition(this));
        var themeDrop = target is null && HasSingleThemeFile(e.Data);
        var canDrop = (target is { Busy: false } && DropData.CanDrop(e.Data)) || themeDrop;
        e.Effects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (target != _dragOver || DateTime.UtcNow - _dragLogAt > TimeSpan.FromSeconds(2))
        {
            _dragOver = target;
            _dragLogAt = DateTime.UtcNow;
            App.EngineLog($"finder drag: over {(target is null ? "nothing" : "a device")}, drop allowed {canDrop}");
        }
    }

    void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var target = DeviceAt(e.GetPosition(this));
        var files = DropData.ExtractForSend(e.Data);
        App.EngineLog($"finder drop: on {(target is null ? "nothing" : "a device")}, {files.Length} file(s)");
        if (target is null && files.Length == 1 && Theme.IsThemeFile(files[0]))
        {
            App.Instance.TryInstallThemeFile(this, files[0], confirm: true);
            return;
        }
        if (target is not { Busy: false } device || files.Length == 0) return;
        Radar.DropFiles(device, files);
    }

    static bool HasSingleThemeFile(IDataObject data) =>
        data.GetDataPresent(DataFormats.FileDrop) &&
        data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths &&
        Theme.IsThemeFile(paths[0]);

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
