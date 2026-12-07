// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NekoDrop;

/// <summary>
/// Settings → Plugins: the modules on this PC. nekodrop's own modules are turned
/// on and off here (a new install has only AirDrop; one UAC prompt per change
/// set, then nekodrop restarts; nothing is downloaded), and installed third-party
/// modules are switched, updated or removed. Settings → Store: modules online
/// (the reviewed official store and sources the user added), installing from a
/// file and submitting a module. A third-party protocol module's own settings
/// show in Settings → Sharing & relay beside Quick Share and LocalSend; other modules'
/// settings show under their entry here. docs/MODULE-GUIDE.md.
/// </summary>
public partial class SettingsWindow
{
    /// <summary>A card for a built-in part: a module's manifest, or the AirDrop core's Apple ID / Xiaomi account entries.</summary>
    sealed record StoreItem(string Key, string Category, string? Module, PluginManifest? Manifest);

    static IEnumerable<StoreItem> Catalog() =>
        Modules.Manifests.Select(m => new StoreItem(m.Module, m.Category, m.Module, m))
            .Concat([new("appleid", "account", null, null), new("xiaomiaccount", "account", Modules.Xiaomi, null)])
            .OrderBy(i => Array.IndexOf(PluginManifest.Categories, i.Category));

    static readonly string[] StoreCategoryOrder = ["all", .. PluginManifest.Categories];
    /// <summary>The online store also offers themes (index.json "themes").</summary>
    static readonly string[] OnlineCategoryOrder = [.. StoreCategoryOrder, "theme"];
    string _storeCategory = "all", _onlineCategory = "all";
    HashSet<string>? _storeWant;
    bool _storeBusy;
    List<StoreEntry>? _online;
    List<ThemeEntry> _onlineThemes = [];
    readonly Dictionary<string, ImageSource?> _themePreviews = new(StringComparer.Ordinal);
    List<string> _onlineProblems = [];
    bool _onlineLoading;
    bool _onlineReloadPending;

    static HashSet<string> InstalledModules() => Modules.All.Where(Modules.Has).ToHashSet();

    void FillCategories(WrapPanel panel, string group, Func<string> current, Action<string> pick, string[]? order = null)
    {
        if (panel.Children.Count > 0) return;
        foreach (var cat in order ?? StoreCategoryOrder)
        {
            // The Segment style draws Tag as an icon glyph: keep the category elsewhere.
            var b = new RadioButton { Content = L.T("store.cat." + cat), GroupName = group, DataContext = cat, IsChecked = cat == current() };
            b.SetResourceReference(StyleProperty, "Segment");
            b.Checked += (_, _) => pick((string)b.DataContext);
            panel.Children.Add(b);
        }
    }

    // ---------------------------------------------------------------- Plugins page

    void BuildStore()
    {
        _storeWant ??= InstalledModules();
        FillCategories(StoreCategories, "storecat", () => _storeCategory, c => { _storeCategory = c; BuildStore(); });

        StoreList.Children.Clear();
        bool Shown(string category) => _storeCategory == "all" || _storeCategory == category;

        foreach (var item in Catalog().Where(i => Shown(i.Category)))
            StoreList.Children.Add(BuiltInCard(item));

        foreach (var plugin in A.Plugins.Engines.Where(e => Shown(e.Manifest.Category)))
        {
            StoreList.Children.Add(PluginCard(plugin.Manifest, plugin.Directory));
            if (plugin.Manifest.Api >= 2 && plugin.Manifest.Permissions.Any(PluginPermissions.Optional.Contains))
                StoreList.Children.Add(PluginPermissionsCard(plugin.Manifest));
            // Protocol modules keep their settings with the other protocols (Share page).
            if (plugin.Manifest.Category != "protocol" && plugin.Manifest.Settings.Count > 0)
                StoreList.Children.Add(PluginSettingsCard(plugin.Manifest, withSwitch: false));
        }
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
        var head = new WrapPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("T13S"), VerticalAlignment = VerticalAlignment.Center });
        foreach (var badge in badges)
        {
            var tag = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            tag.SetResourceReference(Border.BackgroundProperty, "WarnBg");
            tag.Child = new TextBlock { Text = badge, FontSize = 11 };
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

    FrameworkElement BuiltInCard(StoreItem item)
    {
        var title = item.Manifest?.DisplayName ?? L.T("store.item." + item.Key);
        var desc = item.Manifest?.DisplayDescription ?? L.T("store.item." + item.Key + ".hint");
        var badges = new List<string> { L.T("store.firstParty") };
        if (item.Module is null)
            return Card(title, desc, [.. badges, L.T("store.core")], "", new TextBlock { Text = L.T("store.builtIn"), Style = (Style)FindResource("Sub12"), VerticalAlignment = VerticalAlignment.Center });

        var module = item.Module;
        var meta = item.Key == "xiaomiaccount" ? L.T("store.withXiaomi") : "";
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
        return Card(title, desc, badges, meta, stateText, toggle);
    }

    /// <summary>Where an installed module came from (written by the store at install): reviewed, and the source.</summary>
    static (bool Reviewed, string Source) InstalledSource(string directory)
    {
        try
        {
            var path = Path.Combine(directory, PluginInstaller.SourceFile);
            if (File.Exists(path) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path)) is System.Text.Json.Nodes.JsonObject o)
                return ((bool?)o["reviewed"] ?? false, (string?)o["source"] ?? "");
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException) { }
        return (false, "");
    }

    List<string> SourceBadges(bool reviewed, string source) =>
        reviewed ? [L.T("store.thirdParty"), L.T("store.reviewed")]
                 : [L.T("store.thirdParty"), source.Length > 0 && source != StoreCatalog.Official ? L.F("store.fromSource", source) : L.T("store.notReviewed")];

    FrameworkElement PluginCard(PluginManifest m, string directory)
    {
        var on = !A.Settings.PluginsOff.Contains(m.Id);
        var (reviewed, source) = InstalledSource(directory);
        var meta = string.Join(" · ", new[] { "v" + m.Version, m.Publisher, m.Homepage }.Where(s => s.Length > 0));
        if (m.Api >= 2 && m.Permissions.Count > 0) meta += "\n" + L.F("store.detail.permissions", PermissionText(m));
        var enable = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, IsEnabled = !_storeBusy, ToolTip = L.T("store.enable") };
        enable.SetResourceReference(StyleProperty, "WinToggle");
        enable.Click += (_, _) => SetPluginOn(m, enable.IsChecked == true);
        var actions = new List<FrameworkElement> { enable };
        if (_online?.FirstOrDefault(e => e.Manifest.Id == m.Id) is { } newer && IsNewer(newer.Manifest.Version, m.Version))
            actions.Add(StoreButton(L.F("store.update", newer.Manifest.Version), async (_, _) => await InstallOnline(newer), primary: true));
        actions.Add(StoreButton(L.T("store.uninstall"), async (_, _) =>
        {
            if (new ConfirmWindow(L.T("store.title"), L.F("store.uninstallAsk", m.DisplayName), L.T("store.uninstall")) { Owner = this }.ShowDialog() != true) return;
            if (await Elevated(["remove", m.Id]) is { } error) { ShowStoreMessage(error); return; }
            RestartNekodrop();
        }));
        return Card(m.DisplayName, m.DisplayDescription, SourceBadges(reviewed, source), meta, [.. actions]);
    }

    void SetPluginOn(PluginManifest m, bool on)
    {
        A.Settings.PluginsOff.Remove(m.Id);
        if (!on) A.Settings.PluginsOff.Add(m.Id);
        A.Settings.Save();
        A.Protocols.Apply(A.Settings);
    }

    static bool IsNewer(string candidate, string installed) =>
        Version.TryParse(candidate, out var a) && Version.TryParse(installed, out var b) && a > b;

    static string PermissionText(PluginManifest m) =>
        string.Join(L.T("store.listSep"), m.Permissions.Select(p => L.T("perm." + p)));

    FrameworkElement BrokenCard(string folder, string error)
    {
        var remove = StoreButton(L.T("store.uninstall"), async (_, _) =>
        {
            if (await Elevated(["remove", folder]) is { } e) { ShowStoreMessage(e); return; }
            RestartNekodrop();
        });
        return Card(folder, L.F("store.broken", error), [L.T("store.thirdParty")], "", remove);
    }

    /// <summary>A switch for each permission the module can do without. A change restarts the module.</summary>
    Border PluginPermissionsCard(PluginManifest m)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = L.F("store.permissionsOf", m.DisplayName), Style = (Style)FindResource("T13S") });
        stack.Children.Add(new TextBlock { Text = L.T("store.permissionsHint"), Style = (Style)FindResource("Sub12"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var denied = PluginPermissions.Denied(m.Id);
        foreach (var permission in m.Permissions.Where(PluginPermissions.Optional.Contains))
        {
            var name = L.T("perm." + permission);
            var toggle = new CheckBox { IsChecked = !denied.Contains(permission), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            toggle.SetResourceReference(StyleProperty, "WinToggle");
            System.Windows.Automation.AutomationProperties.SetName(toggle, name);
            toggle.Click += (_, _) =>
            {
                try { PluginPermissions.SetAllowed(m.Id, permission, toggle.IsChecked == true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    App.EngineLog($"plugin {m.Id}: could not save its permissions: {e.Message}");
                    toggle.IsChecked = toggle.IsChecked != true;
                    return;
                }
                A.Protocols.Apply(A.Settings);
            };
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(toggle, Dock.Right);
            row.Children.Add(toggle);
            row.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            stack.Children.Add(row);
        }
        return new Border { Style = (Style)FindResource("CardPad"), Child = stack };
    }

    // ---------------------------------------------------------------- a module's own settings

    /// <summary>
    /// The settings a module declares (plugin.json "settings"), drawn like nekodrop's
    /// own cards. A change is saved at once and restarts the module.
    /// </summary>
    Border PluginSettingsCard(PluginManifest m, bool withSwitch)
    {
        var card = new Border { Style = (Style)FindResource("CardPad") };
        var stack = new StackPanel();
        var head = new DockPanel();
        if (withSwitch)
        {
            var enable = new CheckBox { IsChecked = !A.Settings.PluginsOff.Contains(m.Id), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            enable.SetResourceReference(StyleProperty, "WinToggle");
            enable.Click += (_, _) => SetPluginOn(m, enable.IsChecked == true);
            DockPanel.SetDock(enable, Dock.Right);
            head.Children.Add(enable);
        }
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = withSwitch ? m.DisplayName : L.F("store.settingsOf", m.DisplayName), Style = (Style)FindResource("T13S") });
        if (withSwitch && m.DisplayDescription.Length > 0)
            titles.Children.Add(new TextBlock { Text = m.DisplayDescription, Style = (Style)FindResource("Sub12"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        head.Children.Add(titles);
        stack.Children.Add(head);

        // One file per module (ModuleSettings.cs); secrets are encrypted for this Windows user.
        var stored = ModuleSettings.Load(m.Id);
        void Save(PluginSetting setting, string value)
        {
            try { ModuleSettings.Save(m.Id, setting.Key, value, secret: setting.Type == "secret"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.EngineLog($"plugin {m.Id}: could not save {setting.Key}: {e.Message}"); return; }
            A.Protocols.Apply(A.Settings); // a change restarts the module with the new values
        }

        foreach (var s in m.Settings)
        {
            var current = s.Value(stored.TryGetValue(s.Key, out var v) ? v : null);
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            FrameworkElement control;
            switch (s.Type)
            {
                case "switch":
                {
                    var box = new CheckBox { IsChecked = current?.GetValue<bool>() == true, VerticalAlignment = VerticalAlignment.Center };
                    box.SetResourceReference(StyleProperty, "WinToggle");
                    box.Click += (_, _) => Save(s, box.IsChecked == true ? "true" : "false");
                    control = box;
                    break;
                }
                case "choice":
                {
                    var combo = new ComboBox { MinWidth = 140, VerticalAlignment = VerticalAlignment.Center };
                    combo.SetResourceReference(StyleProperty, "WinCombo");
                    foreach (var (value, optionLabel) in s.Options)
                    {
                        var option = new ComboBoxItem { Content = PluginManifest.PickText(optionLabel) ?? value, Tag = value };
                        option.SetResourceReference(StyleProperty, "WinComboItem");
                        combo.Items.Add(option);
                        if (value == current?.GetValue<string>()) combo.SelectedItem = option;
                    }
                    combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is ComboBoxItem { Tag: string value }) Save(s, value); };
                    control = combo;
                    break;
                }
                case "folder":
                {
                    var panel = new StackPanel { Orientation = Orientation.Horizontal };
                    var path = new TextBox { Text = current?.GetValue<string>() ?? "", IsReadOnly = true, MinWidth = 180, MaxWidth = 260, VerticalAlignment = VerticalAlignment.Center };
                    path.SetResourceReference(StyleProperty, "WinTextBox");
                    var pick = new Button { Content = L.T("store.pickFolder"), Margin = new Thickness(8, 0, 0, 0) };
                    pick.SetResourceReference(StyleProperty, "WinButton");
                    pick.Click += (_, _) =>
                    {
                        var dialog = new Microsoft.Win32.OpenFolderDialog();
                        if (dialog.ShowDialog(this) == true && dialog.FolderName.Length <= s.MaxLength)
                        { path.Text = dialog.FolderName; Save(s, dialog.FolderName); }
                    };
                    panel.Children.Add(path);
                    panel.Children.Add(pick);
                    control = panel;
                    break;
                }
                case "secret":
                {
                    var box = new PasswordBox { Password = current?.GetValue<string>() ?? "", MinWidth = 180, MaxWidth = 260, MaxLength = s.MaxLength, VerticalAlignment = VerticalAlignment.Center };
                    box.SetResourceReference(StyleProperty, "WinPasswordBox");
                    box.LostFocus += (_, _) => Save(s, box.Password);
                    control = box;
                    break;
                }
                default: // text, number
                {
                    var box = new TextBox
                    {
                        Text = s.Type == "number" ? PluginSetting.Store(current) : current?.GetValue<string>() ?? "",
                        MinWidth = s.Type == "number" ? 90 : 180, MaxWidth = 260, MaxLength = s.MaxLength, VerticalAlignment = VerticalAlignment.Center,
                    };
                    box.SetResourceReference(StyleProperty, "WinTextBox");
                    box.LostFocus += (_, _) =>
                    {
                        var text = box.Text.Trim();
                        if (s.Type != "number") { Save(s, text); return; }
                        if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) &&
                            (s.Min is null || d >= s.Min) && (s.Max is null || d <= s.Max))
                            Save(s, PluginSetting.Store(System.Text.Json.Nodes.JsonValue.Create(d)));
                        else
                        {
                            // Not a number in range: show the value in force again.
                            var now = ModuleSettings.Load(m.Id);
                            box.Text = PluginSetting.Store(s.Value(now.TryGetValue(s.Key, out var old) ? old : null));
                        }
                    };
                    control = box;
                    break;
                }
            }
            DockPanel.SetDock(control, Dock.Right);
            if (control is FrameworkElement fe) fe.Margin = new Thickness(12, 0, 0, 0);
            row.Children.Add(control);
            var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            label.Children.Add(new TextBlock { Text = s.DisplayLabel, TextWrapping = TextWrapping.Wrap });
            if (s.DisplayHint.Length > 0)
                label.Children.Add(new TextBlock { Text = s.DisplayHint, Style = (Style)FindResource("Sub12"), TextWrapping = TextWrapping.Wrap });
            row.Children.Add(label);
            stack.Children.Add(row);
        }
        card.Child = stack;
        return card;
    }

    /// <summary>Third-party protocol modules on the Share page, beside the built-in protocols.</summary>
    void BuildPluginProtocolCards()
    {
        PluginProtocolCards.Children.Clear();
        foreach (var plugin in A.Plugins.Engines.Where(e => e.Manifest.Category == "protocol"))
            PluginProtocolCards.Children.Add(PluginSettingsCard(plugin.Manifest, withSwitch: true));
    }

    // ---------------------------------------------------------------- applying module changes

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
        _storeBusy = true;
        BuildStore();
        try
        {
            // Clash TUN switching runs as the user: turn it off before the module goes off.
            if (installed.Contains(Modules.Clash) && !_storeWant.Contains(Modules.Clash)) RunClashLink("--disable");
            var list = string.Join(",", Modules.All.Where(_storeWant.Contains));
            StorePendingText.Text = L.T("store.applying");
            if (await Elevated(["modules", list]) is { } error) { ShowStoreMessage(error); return; }
            if (!installed.Contains(Modules.Clash) && _storeWant.Contains(Modules.Clash)) RunClashLink("--enable");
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

    // ---------------------------------------------------------------- Store page (online)

    async void BuildOnline(bool reload = false)
    {
        FillCategories(OnlineCategories, "onlinecat", () => _onlineCategory, c => { _onlineCategory = c; BuildOnline(); }, OnlineCategoryOrder);
        BuildSources();
        if (_onlineLoading)
        {
            _onlineReloadPending |= reload;
            return;
        }
        if (_online is null || reload)
        {
            _onlineLoading = true;
            OnlineStatus.Text = L.T("store.online.loading");
            OnlineList.Children.Clear();
            try
            {
                do
                {
                    _onlineReloadPending = false;
                    var themes = new List<ThemeEntry>();
                    var (entries, problems) = await StoreCatalog.Load(A.Settings.StoreSources, themes);
                    if (_onlineReloadPending) continue;
                    (_online, _onlineProblems, _onlineThemes) = (entries, problems, themes);
                }
                while (_onlineReloadPending);
            }
            finally { _onlineLoading = false; }
        }
        if (_online is null) return;

        OnlineList.Children.Clear();
        var installed = A.Plugins.Engines.ToDictionary(e => e.Manifest.Id, e => e.Manifest.Version);
        foreach (var entry in _online.Where(e => _onlineCategory == "all" || e.Manifest.Category == _onlineCategory)
                                     .OrderByDescending(e => e.Reviewed).ThenBy(e => e.Manifest.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            OnlineList.Children.Add(OnlineCard(entry, installed.GetValueOrDefault(entry.Manifest.Id)));
        if (_onlineCategory is "all" or "theme")
            foreach (var theme in _onlineThemes.OrderByDescending(t => t.Reviewed).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
                OnlineList.Children.Add(OnlineThemeCard(theme));
        if (OnlineList.Children.Count == 0)
            OnlineList.Children.Add(new TextBlock { Text = L.T("store.online.empty"), Style = (Style)FindResource("Sub12"), Margin = new Thickness(4, 6, 0, 0) });
        OnlineStatus.Text = _onlineProblems.Count > 0 ? string.Join("\n", _onlineProblems.Take(4))
            : _onlineThemes.Count > 0 ? L.F("store.online.countThemes", _online.Count, _onlineThemes.Count)
            : L.F("store.online.count", _online.Count);
    }

    FrameworkElement OnlineCard(StoreEntry entry, string? installedVersion)
    {
        var m = entry.Manifest;
        var meta = string.Join(" · ", new[] { "v" + m.Version, m.Publisher, entry.Size > 0 ? SizeText(entry.Size) : "", entry.Repo }.Where(s => s.Length > 0));
        if (m.Permissions.Count > 0) meta += "\n" + L.F("store.detail.permissions", PermissionText(m));
        var running = typeof(SettingsWindow).Assembly.GetName().Version ?? new Version(0, 0);
        FrameworkElement action;
        if (!m.FitsVersion(running))
            action = new TextBlock { Text = L.F("store.needsVersion", m.MinNekodrop), Style = (Style)FindResource("Sub12"), VerticalAlignment = VerticalAlignment.Center };
        else if (installedVersion is null)
            action = StoreButton(L.T("store.install"), async (_, _) => await InstallOnline(entry), primary: true);
        else if (IsNewer(m.Version, installedVersion))
            action = StoreButton(L.F("store.update", m.Version), async (_, _) => await InstallOnline(entry), primary: true);
        else
            action = new TextBlock { Text = L.T("store.installed"), Style = (Style)FindResource("Sub12"), VerticalAlignment = VerticalAlignment.Center };
        return Card(m.DisplayName, m.DisplayDescription, SourceBadges(entry.Reviewed, entry.Source), meta, action);
    }

    /// <summary>A theme in the online store: its preview, and Install, Use or In use.</summary>
    FrameworkElement OnlineThemeCard(ThemeEntry entry)
    {
        var meta = string.Join(" · ", new[] { entry.Version.Length > 0 ? "v" + entry.Version : "", entry.Author, entry.Size > 0 ? SizeText(entry.Size) : "" }
            .Where(s => s.Length > 0));
        var mine = Theme.Find(entry.Id) is { IsBuiltIn: false };
        FrameworkElement action;
        if (!mine)
            action = StoreButton(L.T("store.install"), async (_, _) => await InstallOnlineTheme(entry), primary: true);
        else if (string.Equals(A.Settings.Accent, entry.Id, StringComparison.OrdinalIgnoreCase))
            action = new TextBlock { Text = L.T("store.theme.inUse"), Style = (Style)FindResource("Sub12"), VerticalAlignment = VerticalAlignment.Center };
        else
            action = StoreButton(L.T("store.theme.use"), (_, _) => UseTheme(entry.Id));
        var badges = SourceBadges(entry.Reviewed, entry.Source).ToList();
        if (mine) badges.Insert(0, L.T("store.installed"));
        var card = Card(entry.Name, "", badges, meta, action);
        var image = new Image { Width = 128, Height = 80, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var frame = new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Child = image, Margin = new Thickness(0, 0, 12, 0) };
        frame.SetResourceReference(Border.BackgroundProperty, "CardHover");
        image.Margin = new Thickness(0);
        DockPanel.SetDock(frame, Dock.Left);
        if (card.Child is DockPanel dock) dock.Children.Insert(1, frame);
        _ = ShowThemePreview(entry, image);
        return card;
    }

    async Task ShowThemePreview(ThemeEntry entry, Image image)
    {
        if (!_themePreviews.TryGetValue(entry.Preview, out var source))
        {
            source = null;
            try
            {
                if (await StoreCatalog.Preview(entry) is { } bytes)
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 256;
                    bitmap.StreamSource = new MemoryStream(bytes);
                    bitmap.EndInit();
                    bitmap.Freeze();
                    source = bitmap;
                }
            }
            catch (Exception e) when (e is NotSupportedException or IOException or InvalidOperationException or ArgumentException) { }
            _themePreviews[entry.Preview] = source;
        }
        image.Source = source;
    }

    async Task InstallOnlineTheme(ThemeEntry entry)
    {
        if (_storeBusy) return;
        _storeBusy = true;
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "nekodrop-theme-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            ShowOnlineMessage(L.F("store.downloading", entry.Name));
            var progress = new Progress<int>(p => ShowOnlineMessage(L.F("store.downloadingPct", entry.Name, p)));
            var file = await StoreCatalog.Download(entry, folder, progress);
            if (file is null) { ShowOnlineMessage(L.T("store.downloadFailed")); return; }
            // The package must be the theme the store listed.
            if (!Theme.TryPreviewFile(file, out var inside, out var error) || inside is null)
            {
                ShowOnlineMessage(L.F("set.themeInstallFailed", error));
                return;
            }
            if (!string.Equals(inside.Id, entry.Id, StringComparison.OrdinalIgnoreCase)) { ShowOnlineMessage(L.T("store.theme.mismatch")); return; }
            var (_, message) = A.TryInstallThemeFile(this, file, confirm: false);
            ShowOnlineMessage(message);
            BuildAccents(A.Settings.Accent);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { ShowOnlineMessage(L.F("store.badFile", ex.Message)); }
        finally
        {
            _storeBusy = false;
            try { Directory.Delete(folder, true); } catch (Exception) { }
            BuildOnline();
        }
    }

    void UseTheme(string id)
    {
        A.Settings.Accent = id;
        A.Settings.Save();
        A.ApplyTheme();
        BuildAccents(id);
        BuildOnline();
    }

    static string SizeText(long bytes) => bytes >= 1 << 20 ? $"{bytes / (1024.0 * 1024):0.#} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    void BuildSources()
    {
        SourceList.Children.Clear();
        foreach (var repo in A.Settings.StoreSources.ToList())
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var remove = new Button { Content = L.T("store.source.remove") };
            remove.SetResourceReference(StyleProperty, "WinButton");
            remove.Click += (_, _) => { A.Settings.StoreSources.Remove(repo); A.Settings.Save(); BuildOnline(reload: true); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = repo, VerticalAlignment = VerticalAlignment.Center });
            SourceList.Children.Add(row);
        }
    }

    void SourceAdd_Click(object sender, RoutedEventArgs e)
    {
        if (StoreCatalog.NormalizeRepo(SourceBox.Text) is not { } repo) { OnlineStatus.Text = L.T("store.source.bad"); return; }
        if (string.Equals(repo, StoreCatalog.OfficialRepo, StringComparison.OrdinalIgnoreCase)) { SourceBox.Text = ""; return; }
        if (!A.Settings.StoreSources.Contains(repo, StringComparer.OrdinalIgnoreCase))
        {
            if (new ConfirmWindow(L.T("store.title"), L.F("store.source.ask", repo), L.T("store.source.add")) { Owner = this }.ShowDialog() != true) return;
            A.Settings.StoreSources.Add(repo);
            A.Settings.Save();
        }
        SourceBox.Text = "";
        BuildOnline(reload: true);
    }

    void OnlineRefresh_Click(object sender, RoutedEventArgs e) => BuildOnline(reload: true);

    async Task InstallOnline(StoreEntry entry)
    {
        if (_storeBusy) return;
        _storeBusy = true;
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "nekodrop-store-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            ShowOnlineMessage(L.F("store.downloading", entry.Manifest.DisplayName));
            var progress = new Progress<int>(p => ShowOnlineMessage(L.F("store.downloadingPct", entry.Manifest.DisplayName, p)));
            var file = await StoreCatalog.Download(entry, folder, progress);
            if (file is null) { ShowOnlineMessage(L.T("store.downloadFailed")); return; }
            // The package must be what the store listed.
            var inside = PluginInstaller.ReadManifest(file);
            if (inside.Id != entry.Manifest.Id || inside.Version != entry.Manifest.Version) { ShowOnlineMessage(L.T("store.online.mismatch")); return; }
            _storeBusy = false;
            await InstallPluginFile(file, entry.Source, entry.Reviewed);
        }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException) { ShowOnlineMessage(L.F("store.badFile", ex.Message)); }
        finally
        {
            _storeBusy = false;
            try { Directory.Delete(folder, true); } catch (Exception) { }
        }
    }

    async void StoreFromFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = L.T("store.fileFilter") + " (*.nekoplugin)|*.nekoplugin", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true) await InstallPluginFile(dialog.FileName);
    }

    /// <summary>
    /// Submitting a module from the app: picks a module folder (packed here) or a
    /// .nekoplugin, checks it, opens the store repository's submission page with
    /// its id, version and SHA-256 filled in, and shows the file to drop there.
    /// Nothing is uploaded by nekodrop itself; the maintainer reviews every submission.
    /// </summary>
    void StoreSubmit_Click(object sender, RoutedEventArgs e)
    {
        string? package = null;
        var pick = new Microsoft.Win32.OpenFileDialog { Filter = L.T("store.submitFilter") + "|plugin.json;*.nekoplugin", CheckFileExists = true };
        if (pick.ShowDialog(this) != true) return;
        try
        {
            var outFolder = Path.Combine(Path.GetTempPath(), "nekodrop-submit");
            package = pick.FileName.EndsWith(".nekoplugin", StringComparison.OrdinalIgnoreCase)
                ? pick.FileName
                : StoreCatalog.Pack(Path.GetDirectoryName(pick.FileName)!, outFolder);
            var m = PluginInstaller.ReadManifest(package);
            if (m.Api < PluginManifest.CurrentApi) { ShowOnlineMessage(L.F("store.submit.needApi", PluginManifest.CurrentApi)); return; }
            var sha = PluginInstaller.Sha256(package);
            // GitHub takes .zip attachments, not .nekoplugin.
            Directory.CreateDirectory(outFolder);
            var upload = Path.Combine(outFolder, Path.GetFileName(package) + ".zip");
            File.Copy(package, upload, overwrite: true);
            if (new ConfirmWindow(L.T("store.submit.title"), L.F("store.submit.ask", m.DisplayName, m.Version), L.T("store.submit.go")) { Owner = this }.ShowDialog() != true) return;
            Process.Start(new ProcessStartInfo(StoreCatalog.SubmitUrl(m, sha)) { UseShellExecute = true });
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{upload}\"") { UseShellExecute = false });
            ShowOnlineMessage(L.F("store.submit.next", Path.GetFileName(upload)));
        }
        catch (Exception ex) when (ex is FormatException or IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { ShowOnlineMessage(L.F("store.badFile", ex.Message)); }
    }

    /// <summary>
    /// Shows what a package is and asks before installing it (also used for a
    /// double-clicked .nekoplugin). Local files are not reviewed and install anyway
    /// once the user agrees; permissions apply to every module.
    /// </summary>
    public async Task InstallPluginFile(string file, string? source = null, bool reviewed = false)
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
        if (m.Api >= 2) details.Add(L.F("store.detail.permissions", m.Permissions.Count > 0 ? PermissionText(m) : L.T("perm.none")));
        else details.Add(L.T("store.detail.api1"));
        details.Add("SHA-256 " + sha[..16] + "…");
        var trust = reviewed ? L.T("store.reviewedNote") : L.T("store.unverified");
        var ask = L.F("store.installAsk", m.DisplayName) + " " + trust + "\n\n" + string.Join("\n", details);
        if (new ConfirmWindow(L.T("store.title"), ask, L.T("store.install")) { Owner = this }.ShowDialog() != true) return;
        var op = new List<string> { "install", file, sha };
        if (source is { Length: > 0 }) { op.Add(source); op.Add(reviewed ? "reviewed" : "unreviewed"); }
        if (await Elevated([.. op]) is { } error) { ShowStoreMessage(error); return; }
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
        if (PageStore.Visibility == Visibility.Visible) { ShowOnlineMessage(text); return; }
        StorePendingBar.Visibility = Visibility.Visible;
        StorePendingText.Text = text;
    }

    void ShowOnlineMessage(string text) => OnlineStatus.Text = text;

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
