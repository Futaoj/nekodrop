// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace NekoDrop;

/// <summary>One-time Xiaomi account login for the native Lyra transport.</summary>
public partial class XiaomiLyraLoginWindow : Window
{
    CancellationTokenSource? _loginCts;
    XiaomiLyraAccount? _account;

    public XiaomiLyraLoginWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartLoginAsync();
        Closed += (_, _) => _loginCts?.Cancel();
    }

    internal XiaomiLyraAccount? Account => _account;

    async Task StartLoginAsync()
    {
        _loginCts?.Cancel();
        _loginCts?.Dispose();
        _loginCts = new CancellationTokenSource();
        RetryButton.IsEnabled = false;
        QrImage.Source = null;
        QrPlaceholder.Visibility = Visibility.Visible;
        StatusText.Text = L.T("mx.account.requesting");
        try
        {
            using var login = await XiaomiLyraAccountManager.BeginQrLoginAsync(_loginCts.Token);
            QrImage.Source = LoadImage(login.ImagePath);
            QrPlaceholder.Visibility = Visibility.Collapsed;
            StatusText.Text = L.T("mx.account.waiting");
            _account = await login.WaitAsync(_loginCts.Token);
            if (Application.Current is App app)
                app.EnableXiaomiShareAfterAccountLogin();
            StatusText.Text = L.T("mx.account.done");
            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            QrPlaceholder.Visibility = Visibility.Visible;
            QrPlaceholder.Text = L.T("mx.account.failed");
            StatusText.Text = e.Message;
            RetryButton.IsEnabled = true;
            App.EngineLog("xiaomi account login: " + e.GetType().Name + ": " + e.Message);
        }
    }

    static BitmapImage LoadImage(string path)
    {
        var image = new BitmapImage();
        using (var stream = File.OpenRead(path))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
        }
        image.Freeze();
        return image;
    }

    async void Retry_Click(object sender, RoutedEventArgs e) => await StartLoginAsync();

    void HeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }
}
