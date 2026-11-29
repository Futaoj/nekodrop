// SPDX-License-Identifier: GPL-2.0-only
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NekoDrop;

/// <summary>
/// The window "用 nekodrop 发送" opens, like the Windows share sheet: the
/// files on top, nearby AirDrop receivers below; a click sends, and each
/// receiver shows its own progress.
/// </summary>
public partial class SendWindow : Window
{
    static App A => App.Instance;
    CancellationTokenSource? _counting;

    public SendWindow()
    {
        InitializeComponent();
        DataContext = A.Model;
        Native.Chrome(this);
        Radar.Compact = true;
        A.Model.Files.CollectionChanged += OnChanged;
        Closed += (_, _) =>
        {
            A.Model.Files.CollectionChanged -= OnChanged;
            _counting?.Cancel();
        };
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                foreach (var p in paths) if (!A.Model.Files.Contains(p)) A.Model.Files.Add(p);
        };
        RefreshLanguage();
    }

    internal void RefreshLanguage()
    {
        HintText.Text = L.T("send.hint") + (A.Settings.Hotkey ? " · " + Hotkey.Show(A.Settings.HotkeyKeys).Replace(" ", "") : "");
        Refresh();
    }

    void OnChanged(object? s, NotifyCollectionChangedEventArgs e) => Refresh();

    public async void Refresh()
    {
        _counting?.Cancel();
        var files = A.Model.Files.ToList();
        SummaryText.ToolTip = null;
        CountText.Text = files.Count.ToString();
        if (files.Count == 0) { SummaryText.Text = L.T("pick.files"); return; }
        var first = Path.GetFileName(files[0].TrimEnd('\\'));
        SummaryText.Text = files.Count == 1 ? first : L.F("send.summary", first, files.Count, files.Count - 1);
        using var stop = new CancellationTokenSource();
        _counting = stop;
        try
        {
            var bytes = await Task.Run(() => CountBytes(files, stop.Token), stop.Token);
            if (!stop.IsCancellationRequested) SummaryText.ToolTip = $"{L.F("done.items", files.Count)} · {Size(bytes)}";
        }
        catch (OperationCanceledException) { }
        finally { if (_counting == stop) _counting = null; }
    }

    static long CountBytes(List<string> files, CancellationToken ct)
    {
        long bytes = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(f)) bytes += new FileInfo(f).Length;
                else if (Directory.Exists(f))
                    foreach (var file in new DirectoryInfo(f).EnumerateFiles("*", options))
                    {
                        ct.ThrowIfCancellationRequested();
                        bytes += file.Length;
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return bytes;
    }

    static string Size(long b) =>
        b >= 1L << 30 ? $"{b / (double)(1L << 30):0.0} GB" :
        b >= 1L << 20 ? $"{b / (double)(1L << 20):0.0} MB" :
        b >= 1L << 10 ? $"{b / 1024.0:0} KB" : $"{b} B";

    void More_Click(object sender, RoutedEventArgs e) => A.ShowWindow();
    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
