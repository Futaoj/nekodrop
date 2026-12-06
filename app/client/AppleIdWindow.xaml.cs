// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;

namespace NekoDrop;

/// <summary>
/// Signing in to an Apple ID for Contacts Only: e-mail and password, then the
/// verification code if the account asks for one. appleid.exe does the work
/// (AppleIdSession.SignIn); the password goes to it once and is never stored.
/// </summary>
public partial class AppleIdWindow : Window
{
    TaskCompletionSource<string?>? _code;
    CancellationTokenSource? _signIn;
    internal bool Pending { get; private set; }

    public AppleIdWindow()
    {
        InitializeComponent();
        Native.Chrome(this);
        ExportLogButton.Visibility = AppleIdSession.HasLog ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => EmailBox.Focus();
    }

    // Only translate known progress messages. The helper keeps its original diagnostics in the log.
    internal static string ProgressText(string message)
    {
        var retry = Regex.Match(message, @"^Apple isn't giving the AirDrop token yet \((.+)\); asking again in (\d+) s$");
        if (retry.Success) return L.F("aid.tokenWait", retry.Groups[1].Value, retry.Groups[2].Value);
        var cert = Regex.Match(message, @"^waiting (\d+) s for Apple to sign the certificate \(attempt (\d+)\)$");
        if (cert.Success) return L.F("aid.certWait", cert.Groups[1].Value, cert.Groups[2].Value);
        return message;
    }

    /// <summary>Apple's and Windows' terse answers, said so that the reader knows what to do (#42, #45).</summary>
    static string Explain(string failure)
    {
        // Apple refuses the iCloud for Windows 7.21 component for this account.
        if (failure.Contains("-27952")) return L.F("aid.tooOld", failure);
        // ERROR_BAD_EXE_FORMAT: AOSKit.dll was replaced by a 64-bit one (a newer iCloud's).
        if (failure.Contains("AOSKit") && failure.Contains("193")) return L.F("aid.wrongAoskit", failure);
        return failure;
    }

    void Say(string text, bool error = false)
    {
        StatusText.Text = text;
        StatusText.SetResourceReference(ForegroundProperty, error ? "Error" : "Text2");
    }

    async void Go_Click(object sender, RoutedEventArgs e)
    {
        if (_code is not null)
        {
            var typed = CodeBox.Text.Trim();
            if (typed.Length < 6) { Say(L.T("aid.codeShort"), true); return; }
            GoButton.IsEnabled = false;
            _code.TrySetResult(typed);
            _code = null;
            return;
        }
        if (_signIn is not null) return;
        var email = EmailBox.Text.Trim();
        var password = PasswordBox.Password;
        if (email.Length == 0 || password.Length == 0) { Say(L.T("aid.fill"), true); return; }
        using var request = new CancellationTokenSource();
        _signIn = request;
        PasswordBox.Clear();
        GoButton.IsEnabled = false;
        Credentials.IsEnabled = false;
        Say(L.T("aid.working"));
        string? failure = null;
        try
        {
            var result = await AppleIdSession.SignIn(email, password,
                ev => Dispatcher.Invoke(() =>
                {
                    if ((string?)ev["ev"] == "status" && (string?)ev["msg"] is { } msg)
                    {
                        DownloadBar.Visibility = Visibility.Collapsed;
                        Say(ProgressText(msg));
                    }
                    // The first sign-in downloads iCloud's component (about 160 MB): show how far (#42).
                    if ((string?)ev["ev"] == "progress")
                    {
                        var got = (double?)ev["done"] ?? 0;
                        var total = (double?)ev["total"] ?? 0;
                        DownloadBar.Visibility = Visibility.Visible;
                        DownloadBar.IsIndeterminate = total <= 0;
                        if (total > 0) DownloadBar.Value = got * 100 / total;
                        Say(total > 0
                            ? L.F("aid.downloading", (int)(got * 100 / total), (int)(got / 1048576), (int)(total / 1048576))
                            : L.F("aid.downloadingMb", (int)(got / 1048576)));
                    }
                }),
                sent => Dispatcher.Invoke(() =>
                {
                    request.Token.ThrowIfCancellationRequested();
                    _code = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    CodeBox.Clear();
                    Credentials.Visibility = Visibility.Collapsed;
                    CodePanel.Visibility = Visibility.Visible;
                    CodeHint.Text = L.T(sent ? "aid.codeSent" : "aid.codeSms");
                    GoButton.Content = L.T("aid.verify");
                    GoButton.IsEnabled = true;
                    CodeBox.Focus();
                    Say("");
                    return _code.Task;
                }), request.Token);
            failure = result.Failure;
            Pending = result.Pending;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception x) when (x is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            failure = x.Message;
        }
        finally
        {
            _signIn = null;
            _code = null;
            CodeBox.Clear();
            DownloadBar.Visibility = Visibility.Collapsed;
        }
        if (request.IsCancellationRequested && failure is null)
        {
            Close();
            return;
        }
        if (failure is null)
        {
            DialogResult = true;
            return;
        }
        Say(Explain(failure), true);
        ExportLogButton.Visibility = AppleIdSession.HasLog ? Visibility.Visible : Visibility.Collapsed;
        Credentials.IsEnabled = true;
        Credentials.Visibility = Visibility.Visible;
        CodePanel.Visibility = Visibility.Collapsed;
        GoButton.Content = L.T("aid.signIn");
        GoButton.IsEnabled = true;
    }

    void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        if (!AppleIdSession.HasLog) { Say(L.T("aid.noLog"), true); return; }
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = L.T("aid.exportLog"),
            Filter = "Log (*.txt)|*.txt",
            FileName = $"nekodrop-appleid-log-{stamp}.txt",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (Native.ShowDialog(this, dlg, dlg.Title) != true) return;
        try
        {
            AppleIdSession.ExportLog(dlg.FileName);
            if (_signIn is null) Say(L.F("aid.logExported", System.IO.Path.GetFileName(dlg.FileName)));
            try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{dlg.FileName}\""); } catch (Exception) { }
        }
        catch (Exception x) { Say(x.Message, true); }
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_signIn is not { } request) return;
        e.Cancel = true;
        GoButton.IsEnabled = false;
        request.Cancel();
    }
}
