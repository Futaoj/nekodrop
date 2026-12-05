// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NekoDrop;

/// <summary>
/// The plugin store (Settings → Plugins): first-party modules, chosen in Setup and
/// changed here (one UAC prompt per change set, then nekodrop restarts), and
/// third-party plugins installed from .nekoplugin files. Grouped like Setup's
/// component page: Interface, Protocols, Accounts, Integrations, Tools.
/// </summary>
public partial class SettingsWindow
{
    /// <summary>A store entry for a built-in part. Module is null for the AirDrop core (always there).</summary>
    sealed record StoreItem(string Key, string Category, string? Module);

    static readonly StoreItem[] Catalog =
    [
        new("view.radar", "ui", Modules.ViewRadar),
        new("view.list", "ui", Modules.ViewList),
        new("view.grid", "ui", Modules.ViewGrid),
        new("themes", "ui", Modules.Themes),
        new("dragfloat", "ui", Modules.DragFloat),
        new("finder", "ui", Modules.Finder),
        new("quickshare", "protocol", Modules.QuickShare),
        new("huaweishare", "protocol", Modules.Huawei),
        new("xiaomi", "protocol", Modules.Xiaomi),
        new("localsend", "protocol", Modules.LocalSend),
        new("mta", "protocol", Modules.Mta),
        new("appleid", "account", null),
        new("xiaomiaccount", "account", Modules.Xiaomi),
        new("relay", "integration", Modules.Relay),
        new("clash", "integration", Modules.Clash),
    ];

    static readonly string[] StoreCategoryOrder = ["all", .. PluginManifest.Categories];
    string _storeCategory = "all";
    HashSet<string>? _storeWant;
    bool _storeBusy;

    static HashSet<string> InstalledModules() => Modules.All.Where(Modules.Has).ToHashSet();

    void BuildStore()
    {
        _storeWant ??= InstalledModules();
        if (StoreCategories.Children.Count == 0)
            foreach (var cat in StoreCategoryOrder)
            {
                // The Segment style draws Tag as an icon glyph: keep the category elsewhere.
                var b = new RadioButton { Content = L.T("store.cat." + cat), GroupName = "storecat", DataContext = cat, IsChecked = cat == _storeCategory };
                b.SetResourceReference(StyleProperty, "Segment");
                b.Checked += (_, _) => { _storeCategory = (string)b.DataContext; BuildStore(); };
                StoreCategories.Children.Add(b);
            }

        StoreList.Children.Clear();
        bool Shown(string category) => _storeCategory == "all" || _storeCategory == category;
        var packages = PluginInstaller.Packages();

        foreach (var item in Catalog.Where(i => Shown(i.Category)))
            StoreList.Children.Add(BuiltInCard(item, packages));

        foreach (var plugin in A.Plugins.Engines.Where(e => Shown(e.Manifest.Category)))
            StoreList.Children.Add(PluginCard(plugin.Manifest));
        foreach (var (folder, error) in A.Plugins.Broken.Where(_ => _storeCategory is "all" or "protocol"))
            StoreList.Children.Add(BrokenCard(folder, error));

        if (StoreList.Children.Count == 0)
            StoreList.Children.Add(new TextBlock { Text = L.T("store.empty"), Style = (Style)FindResource("Sub12"), Margin = new Thickness(4, 6, 0, 0) });
        RefreshPending();
    }

    Border Card(string title, string description, IEnumerable<string> badges, string meta, params FrameworkElement[] actions)
    {
        var card = new Border { Style = (Style)FindResource("CardPad") };
        var dock = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        foreach (var a in actions) right.Children.Add(a);
        DockPanel.SetDock(right, Dock.Right);
        dock.Children.Add(right);
        var left = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("T13S"), VerticalAlignment = VerticalAlignment.Center });
        foreach (var badge in badges)
        {
            var tag = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            tag.SetResourceReference(Border.BackgroundProperty, "WarnBg");
            var text = new TextBlock { Text = badge, FontSize = 11 };
            tag.Child = text;
            head.Children.Add(tag);
        }
        left.Children.Add(head);
        if (description.Length > 0)
            left.Children.Add(new TextBlock { Text = description, Style = (Style)FindResource("Sub12"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        if (meta.Length > 0)
            left.Children.Add(new TextBlock { Text = meta, Style = (Style)FindResource("Dim11"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        dock.Children.Add(left);
        card.Child = dock;
        return card;
    }

    Button StoreButton(string text, RoutedEventHandler click, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), IsEnabled = !_storeBusy };
        b.SetResourceReference(StyleProperty, primary ? "WinPrimary" : "WinButton");
        b.Click += click;
        return b;
    }

    static string Size(long bytes) => bytes <= 0 ? "" : bytes >= 1 << 20 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    FrameworkElement BuiltInCard(StoreItem item, Dictionary<string, (string File, string Sha256, long Size)> packages)
    {
        var title = L.T("store.item." + item.Key);
        var desc = L.T("store.item." + item.Key + ".hint");
        var badges = new List<string> { L.T("store.firstParty") };
        if (item.Module is null)
            return Card(title, desc, [.. badges, L.T("store.core")], "", new TextBlock { Text = L.T("store.builtIn"), Style = (Style)FindResource("Sub12"), VerticalAlignment = VerticalAlignment.Center });

        var module = item.Module;
        var meta = "";
        if (PluginInstaller.HasFiles(module))
            meta = packages.TryGetValue(module, out var p) ? L.F("store.download", Size(p.Size)) : L.T("store.noPackage");
        if (item.Key == "xiaomiaccount") meta = L.T("store.withXiaomi");

        bool installed = Modules.Has(module), want = _storeWant!.Contains(module);
        string state = installed == want ? (installed ? L.T("store.installed") : "") : (want ? L.T("store.willAdd") : L.T("store.willRemove"));
        var stateText = new TextBlock { Text = state, Style = (Style)FindResource("Sub12"), VerticalAlignment = VerticalAlignment.Center };
        var toggle = StoreButton(want ? L.T("store.remove") : L.T("store.add"), (_, _) =>
        {
            if (want)
            {
                _storeWant.Remove(module);
                if (!_storeWant.Overlaps(Modules.Views)) { _storeWant.Add(module); ShowStoreMessage(L.T("store.needView")); }
            }
            else _storeWant.Add(module);
            BuildStore();
        }, primary: !want);
        if (!want && PluginInstaller.HasFiles(module) && !installed && !packages.ContainsKey(module)) toggle.IsEnabled = false;
        return Card(title, desc, badges, meta, stateText, toggle);
    }

    FrameworkElement PluginCard(PluginManifest m)
    {
        var on = !A.Settings.PluginsOff.Contains(m.Id);
        var meta = string.Join(" · ", new[] { "v" + m.Version, m.Publisher, m.Homepage }.Where(s => s.Length > 0));
        var enable = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, IsEnabled = !_storeBusy, ToolTip = L.T("store.enable") };
        enable.SetResourceReference(StyleProperty, "WinToggle");
        enable.Click += (_, _) =>
        {
            A.Settings.PluginsOff.Remove(m.Id);
            if (enable.IsChecked != true) A.Settings.PluginsOff.Add(m.Id);
            A.Settings.Save();
            A.Plugins.Apply(A.Settings);
        };
        var remove = StoreButton(L.T("store.uninstall"), async (_, _) =>
        {
            if (new ConfirmWindow(L.T("store.title"), L.F("store.uninstallAsk", m.DisplayName), L.T("store.uninstall")) { Owner = this }.ShowDialog() != true) return;
            if (await Elevated(["remove", m.Id]) is { } error) { ShowStoreMessage(error); return; }
            RestartNekodrop();
        });
        return Card(m.DisplayName, m.DisplayDescription, [L.T("store.thirdParty")], meta, enable, remove);
    }

    FrameworkElement BrokenCard(string folder, string error)
    {
        var remove = StoreButton(L.T("store.uninstall"), async (_, _) =>
        {
            if (await Elevated(["remove", folder]) is { } e) { ShowStoreMessage(e); return; }
            RestartNekodrop();
        });
        return Card(folder, L.F("store.broken", error), [L.T("store.thirdParty")], "", remove);
    }

    void RefreshPending()
    {
        var installed = InstalledModules();
        var add = _storeWant!.Except(installed).ToList();
        var remove = installed.Except(_storeWant!).ToList();
        StorePendingBar.Visibility = add.Count + remove.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        StorePendingText.Text = L.F("store.pending", add.Count, remove.Count);
        StoreApplyButton.IsEnabled = !_storeBusy;
    }

    void StoreDiscard_Click(object sender, RoutedEventArgs e) { _storeWant = InstalledModules(); BuildStore(); }

    async void StoreApply_Click(object sender, RoutedEventArgs e)
    {
        if (_storeBusy || _storeWant is null) return;
        var installed = InstalledModules();
        var add = _storeWant.Except(installed).ToList();
        _storeBusy = true;
        BuildStore();
        try
        {
            string? folder = null;
            var packages = PluginInstaller.Packages();
            foreach (var module in add.Where(PluginInstaller.HasFiles))
            {
                if (!packages.TryGetValue(module, out var pkg)) { ShowStoreMessage(L.T("store.noPackage")); return; }
                folder ??= Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "nekodrop-modules-" + Guid.NewGuid().ToString("N"))).FullName;
                var path = Path.Combine(folder, pkg.File);
                StorePendingText.Text = L.F("store.downloading", L.T("store.item." + module));
                var progress = new Progress<Updater.DownloadProgress>(p => StorePendingText.Text = L.F("store.downloadingPct", L.T("store.item." + module), p.Percent));
                if (!await Updater.DownloadReleaseFile(pkg.File, path, progress) ||
                    !string.Equals(await Task.Run(() => PluginInstaller.Sha256(path)), pkg.Sha256, StringComparison.OrdinalIgnoreCase))
                { ShowStoreMessage(L.T("store.downloadFailed")); return; }
            }
            // Clash TUN switching runs as the user: turn it off before its files go.
            if (installed.Contains(Modules.Clash) && !_storeWant.Contains(Modules.Clash)) RunClashLink("--disable");
            var list = string.Join(",", Modules.All.Where(_storeWant.Contains));
            StorePendingText.Text = L.T("store.applying");
            if (await Elevated(folder is null ? ["modules", list] : ["modules", list, folder]) is { } error) { ShowStoreMessage(error); return; }
            if (!installed.Contains(Modules.Clash) && _storeWant.Contains(Modules.Clash)) RunClashLink("--enable");
            if (folder is not null) try { Directory.Delete(folder, true); } catch (Exception) { }
            RestartNekodrop();
        }
        finally
        {
            _storeBusy = false;
            if (IsLoaded) BuildStore();
        }
    }

    static void RunClashLink(string arg)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "nekodrop-flclash-link.exe");
        if (!File.Exists(exe)) return;
        try { using var p = Process.Start(new ProcessStartInfo(exe, arg) { UseShellExecute = false, CreateNoWindow = true }); p?.WaitForExit(10000); }
        catch (Exception) { }
    }

    async void StoreFromFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = L.T("store.fileFilter") + " (*.nekoplugin)|*.nekoplugin", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) await InstallPluginFile(dialog.FileName);
    }

    /// <summary>Shows what a package is and asks before installing it (also used for a double-clicked .nekoplugin).</summary>
    public async Task InstallPluginFile(string file)
    {
        if (_storeBusy) return;
        PluginManifest m;
        string sha;
        try
        {
            if (new FileInfo(file).Length > PluginInstaller.MaxPackageBytes) throw new FormatException(L.T("store.tooLarge"));
            m = PluginInstaller.ReadManifest(file);
            sha = await Task.Run(() => PluginInstaller.Sha256(file));
        }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException or UnauthorizedAccessException)
        { ShowStoreMessage(L.F("store.badFile", ex.Message)); return; }

        var details = new List<string>
        {
            L.F("store.detail.version", m.Version),
            L.F("store.detail.publisher", m.Publisher.Length > 0 ? m.Publisher : L.T("store.unknown")),
            L.F("store.detail.program", m.Entry),
        };
        if (m.Firewall.Count > 0) details.Add(L.F("store.detail.firewall", string.Join(", ", m.Firewall.Select(f => $"{f.Protocol.ToUpperInvariant()} {f.Ports}"))));
        if (m.Permissions.Count > 0) details.Add(L.F("store.detail.permissions", string.Join(", ", m.Permissions)));
        details.Add("SHA-256 " + sha[..16] + "…");
        var ask = L.F("store.installAsk", m.DisplayName) + " " + L.T("store.unverified") + "\n\n" + string.Join("\n", details);
        if (new ConfirmWindow(L.T("store.title"), ask, L.T("store.install")) { Owner = this }.ShowDialog() != true) return;
        if (await Elevated(["install", file, sha]) is { } error) { ShowStoreMessage(error); return; }
        RestartNekodrop();
    }

    /// <summary>Runs nekodrop.exe --plugin-op elevated (UAC). Null when it worked, else what went wrong.</summary>
    async Task<string?> Elevated(string[] op)
    {
        var result = Path.Combine(Path.GetTempPath(), "nekodrop-plugin-" + Guid.NewGuid().ToString("N") + ".txt");
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "nekodrop.exe");
        var start = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
        start.ArgumentList.Add("--plugin-op");
        foreach (var a in op) start.ArgumentList.Add(a);
        start.ArgumentList.Add("--result");
        start.ArgumentList.Add(result);
        _storeBusy = true;
        try
        {
            using var p = Process.Start(start);
            if (p is null) return L.T("store.failed");
            await p.WaitForExitAsync();
            var text = File.Exists(result) ? File.ReadAllText(result) : "";
            return p.ExitCode == 0 ? null : L.F("store.failedWhy", text.Length > 0 ? text : $"exit {p.ExitCode}");
        }
        catch (System.ComponentModel.Win32Exception) { return L.T("store.cancelled"); } // UAC declined
        finally
        {
            _storeBusy = false;
            try { File.Delete(result); } catch (Exception) { }
        }
    }

    void ShowStoreMessage(string text)
    {
        StorePendingBar.Visibility = Visibility.Visible;
        StorePendingText.Text = text;
    }

    /// <summary>Plugins and modules are read at start: start a new nekodrop once this one has quit.</summary>
    static void RestartNekodrop()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "nekodrop.exe");
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            start.ArgumentList.Add("--after");
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            start.ArgumentList.Add("--settings");
            start.ArgumentList.Add("plugins");
            Process.Start(start);
        }
        catch (Exception) { return; }
        A.QuitForRestart();
    }
}
