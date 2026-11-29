// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;

namespace NekoDrop;

internal sealed class ProtocolRouter(App app, TransferCoordinator transfers)
{
    DateTime _lastSend = DateTime.MinValue;

    /// <summary>--send FILE…, --background, or a nekodrop: URI from a notification.</summary>
    internal void HandleArgs(string[] args, bool fromStart)
    {
        if (args.Length > 0 && args[0].StartsWith("nekodrop:", StringComparison.OrdinalIgnoreCase))
        {
            if (Uri.TryCreate(args[0], UriKind.Absolute, out var uri)) HandleUri(uri);
            return;
        }
        if (args.Length == 2 && args[0] == "--send-list") args = ["--send", .. SingleInstanceIpc.ReadSelection(args[1])];
        var files = args.SkipWhile(a => a != "--send").Skip(1).Where(a => File.Exists(a) || Directory.Exists(a)).ToList();
        if (files.Count > 0)
        {
            // A new right-click send replaces what was queued, except that Explorer
            // starts one process per selected item for classic verbs: those arrive
            // within moments of each other and add up.
            if (DateTime.UtcNow - _lastSend > TimeSpan.FromSeconds(2)) app.Model.Files.Clear();
            _lastSend = DateTime.UtcNow;
            foreach (var f in files) if (!app.Model.Files.Contains(f)) app.Model.Files.Add(f);
            app.ShowSendWindow();
        }
        else if (args.Contains("--send")) app.ShowSendWindow();
        else if (!(fromStart && args.Contains("--background"))) app.ShowWindow();
    }

    void HandleUri(Uri uri)
    {
        var q = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (!Shell.ValidActivation(q["tok"])) return;
        switch (uri.AbsolutePath.ToLowerInvariant())
        {
            case "answer":
                var id = q["id"] ?? "";
                var accept = q["accept"] == "1";
                transfers.Answer(id, accept, q["always"] == "1");
                break;
            case "update":
                _ = app.InstallUpdate();
                break;
            case "folder":
                var path = q["path"];
                if (path is not null && MediaHelper.IsInsideFolder(path, app.Settings.SaveFolder, includeRoot: true) &&
                    Directory.Exists(path))
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        "explorer.exe")) { ArgumentList = { Path.GetFullPath(path) } })?.Dispose();
                break;
            case "copy":
            {
                var recId = q["id"];
                var batchId = q["batch"];
                var filePath = q["path"];
                bool ok;
                string label, error;
                if (!string.IsNullOrEmpty(batchId) && transfers.FindBatch(batchId) is { } batchPaths)
                {
                    ok = MediaHelper.CopyToClipboard(batchPaths, null, out label, out error);
                }
                else if (!string.IsNullOrEmpty(recId) && app.Model.History.FirstOrDefault(r => r.Id == recId) is { } rec)
                {
                    ok = MediaHelper.CopyToClipboard(rec.Paths, rec.Url, out label, out error);
                }
                else if (!string.IsNullOrEmpty(filePath) && MediaHelper.IsInsideFolder(filePath, app.Settings.SaveFolder))
                {
                    ok = MediaHelper.CopyToClipboard([filePath], null, out label, out error);
                }
                else
                {
                    App.EngineLog("ui: refused copy activation outside history/save folder");
                    break;
                }
                if (ok) Shell.CopiedToast(L.T("clip.copiedTitle"), L.F("clip.copied", label));
                else Shell.CopiedToast(L.T("clip.failedTitle"), error);
                break;
            }
            case "openurl":
            {
                var recId = q["id"];
                if (!string.IsNullOrEmpty(recId) && app.Model.History.FirstOrDefault(r => r.Id == recId) is { IsLink: true } rec)
                    MediaHelper.OpenUrl(rec.Url);
                break;
            }
            case "history":
                app.ShowHistory();
                break;
            default:
                app.ShowWindow();
                break;
        }
    }
}
