// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace NekoDrop;

/// <summary>Where nekodrop meets Windows: notifications, Explorer, startup.</summary>
public static class Shell
{
    /// <summary>The app's identity for notifications; the Start menu shortcut carries the same one.</summary>
    public const string Aumid = "nekodrop.app";

    static string Exe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "nekodrop.exe");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    public static void SetIdentity() => SetCurrentProcessExplicitAppUserModelID(Aumid);

    /// <summary>
    /// Per-user registrations, safe to repeat at every start:
    /// the nekodrop: protocol that notification buttons use, the localized
    /// context-menu label, starting with Windows, Send To, and the Explorer
    /// "用 nekodrop 发送" entry (sparse package primary, classic registry keys
    /// only as fallback so classic menus never show duplicate entries).
    /// </summary>
    public static void Register(bool startWithWindows)
    {
        var exe = Exe;
        // Each step on its own: one refused write (security software guarding
        // the context menu) must not leave notifications without their
        // protocol (#17). The protocol goes first.
        Try(RegisterProtocol);
        Try(RegisterPluginFiles);
        Try(() =>
        {
            using var app = Registry.CurrentUser.CreateSubKey(@"Software\nekodrop");
            app.SetValue("Language", L.Code);
            app.SetValue("SendMenuTitle", L.T("verb"));
        });
        RegisterStartup(exe, startWithWindows);
        Try(() =>
        {
            var sendTo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "nekodrop.lnk");
            if (!File.Exists(sendTo)) CreateShortcut(sendTo, exe, "--send");
        });
        _ = RegisterContextMenuAsync(exe);
    }

    /// <summary>Where Register's failures go (the client sets it to engine.log).</summary>
    public static Action<string>? Log;

    /// <summary>
    /// Starting with Windows: the HKCU Run value, read back afterwards. Some
    /// security software drops that write without an error (#239), so when
    /// the value is not there a shortcut in the Startup folder does the job.
    /// Off removes both.
    /// </summary>
    static void RegisterStartup(string exe, bool on)
    {
        var command = $"\"{exe}\" --background";
        var link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "nekodrop.lnk");
        bool inRun = false;
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (on) run.SetValue("nekodrop", command);
            else run.DeleteValue("nekodrop", false);
        }
        catch (Exception e) { Log?.Invoke("startup: Run value not written: " + e.Message); }
        try
        {
            using var check = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            inRun = check?.GetValue("nekodrop") is string v && v == command;
        }
        catch (Exception) { }
        try
        {
            if (on && !inRun)
            {
                if (!File.Exists(link)) CreateShortcut(link, exe, "--background");
                Log?.Invoke(File.Exists(link) ? "startup: the Run value did not stick; using a Startup folder shortcut"
                                              : "startup: neither the Run value nor a Startup folder shortcut could be written");
            }
            else if (File.Exists(link)) File.Delete(link);
        }
        catch (Exception e) { Log?.Invoke("startup: Startup folder shortcut: " + e.Message); }
    }

    static void Try(Action step)
    {
        try { step(); } catch (Exception) { }
    }

    /// <summary>The nekodrop: protocol that notification clicks and buttons open; checked again before each notification.</summary>
    static void RegisterProtocol()
    {
        var command = $"\"{Exe}\" \"%1\"";
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Classes\nekodrop"))
        using (var existing = key?.OpenSubKey(@"shell\open\command"))
            if (key?.GetValue("URL Protocol") is not null && existing?.GetValue("") as string == command) return;
        using var proto = Registry.CurrentUser.CreateSubKey(@"Software\Classes\nekodrop");
        proto.SetValue("", "URL:nekodrop");
        proto.SetValue("URL Protocol", "");
        using var cmd = proto.CreateSubKey(@"shell\open\command");
        cmd.SetValue("", command);
    }

    /// <summary>.nekoplugin files open the plugin store's install prompt (per user).</summary>
    static void RegisterPluginFiles()
    {
        var command = $"\"{Exe}\" --install-plugin \"%1\"";
        using (var existing = Registry.CurrentUser.OpenSubKey(@"Software\Classes\nekodrop.plugin\shell\open\command"))
            if (existing?.GetValue("") as string == command) return;
        using (var ext = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.nekoplugin")) ext.SetValue("", "nekodrop.plugin");
        using var type = Registry.CurrentUser.CreateSubKey(@"Software\Classes\nekodrop.plugin");
        type.SetValue("", "nekodrop plugin");
        using (var icon = type.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{Exe}\",0");
        using var cmd = type.CreateSubKey(@"shell\open\command");
        cmd.SetValue("", command);
    }

    const string MenuPackage = "nekodrop.shell";
    // 0.1: Win11 context menu; 0.2: Share sheet; 0.3: links, text, pictures; 0.4: 0000-prefixed verb ID for classic menu parity.
    internal const int RequiredMenuPackageMinor = 4;
    static readonly string[] ClassicMenuTargets = [@"*\shell\nekodrop", @"Directory\shell\nekodrop"];
    static readonly SemaphoreSlim ContextMenuGate = new(1, 1);

    internal readonly record struct RegisteredMenuPackage(string FullName, ushort Major, ushort Minor, string ExternalPath);

    internal sealed record ContextMenuEnvironment(
        string ExePath,
        Func<string, bool> FileExists,
        Func<IReadOnlyList<RegisteredMenuPackage>> ListPackages,
        Func<string, string, Task> AddPackageAsync,
        Func<string, Task> RemovePackageAsync,
        Action WriteClassicMenu,
        Action RemoveClassicMenu,
        Action<string>? Log);

    static IEnumerable<Windows.ApplicationModel.Package> MenuPackages() =>
        new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty)
            .Where(p => p.Id.Name == MenuPackage);

    static string ReadExternalPath(Windows.ApplicationModel.Package package)
    {
        try { return package.EffectiveExternalPath ?? ""; }
        catch (Exception) { return ""; }
    }

    static IReadOnlyList<RegisteredMenuPackage> ListRegisteredMenuPackages() =>
        MenuPackages()
            .Select(p => new RegisteredMenuPackage(p.Id.FullName, p.Id.Version.Major, p.Id.Version.Minor, ReadExternalPath(p)))
            .ToList();

    static string NormalizeDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch (Exception) { return path.TrimEnd('\\', '/'); }
    }

    static bool PathsEqual(string? a, string? b)
    {
        var na = NormalizeDir(a);
        var nb = NormalizeDir(b);
        return na.Length > 0 && string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
    }

    static bool HasShellFiles(string? dir, Func<string, bool> fileExists) =>
        !string.IsNullOrWhiteSpace(dir)
        && fileExists(Path.Combine(dir, "nekodrop-shell.dll"))
        && fileExists(Path.Combine(dir, "nekodrop.exe"));

    static bool IsUpToDatePackage(RegisteredMenuPackage p) =>
        p.Major > 0 || p.Minor >= RequiredMenuPackageMinor;

    static bool IsWorkingPackage(RegisteredMenuPackage p, Func<string, bool> fileExists) =>
        HasShellFiles(p.ExternalPath, fileExists);

    static void WriteClassicContextMenu(string exe)
    {
        try
        {
            using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
            foreach (var target in ClassicMenuTargets)
            {
                using var key = classes.CreateSubKey(target);
                key.SetValue("", L.T("verb"));
                key.SetValue("Icon", $"\"{exe}\",0");
                key.SetValue("MultiSelectModel", "Player");
                using var cmd = key.CreateSubKey("command");
                cmd.SetValue("", $"\"{exe}\" --send \"%1\"");
            }
        }
        catch (Exception e) { Log?.Invoke("shell: classic context menu not written: " + e.Message); }
    }

    static void RemoveClassicContextMenu()
    {
        try
        {
            var anyExists = false;
            using (var ro = Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: false))
            {
                if (ro is null) return;
                foreach (var target in ClassicMenuTargets)
                {
                    using var existing = ro.OpenSubKey(target);
                    if (existing is not null) { anyExists = true; break; }
                }
            }
            if (!anyExists) return;
            using var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", writable: true);
            if (classes is null) return;
            foreach (var target in ClassicMenuTargets)
                classes.DeleteSubKeyTree(target, false);
        }
        catch (Exception e) { Log?.Invoke("shell: classic context menu not removed: " + e.Message); }
    }

    /// <summary>
    /// Windows 10 (19041+) and Windows 11 classic menus enumerate both packaged
    /// IExplorerCommand verbs and static HKCU\Software\Classes\*\shell verbs without
    /// deduplicating them. Keep the sparse package as the single owner whenever it
    /// is available, removing any stale classic registry verbs, and write the classic
    /// verbs only when sparse-package registration is unavailable or fails.
    /// </summary>
    static async Task RegisterContextMenuAsync(string exe)
    {
        await ContextMenuGate.WaitAsync();
        try
        {
            var env = new ContextMenuEnvironment(
                ExePath: exe,
                FileExists: File.Exists,
                ListPackages: ListRegisteredMenuPackages,
                AddPackageAsync: async (msix, dir) =>
                {
                    var options = new Windows.Management.Deployment.AddPackageOptions
                    {
                        ExternalLocationUri = new Uri(dir + Path.DirectorySeparatorChar),
                        ForceAppShutdown = false,
                        ForceUpdateFromAnyVersion = true,
                    };
                    await new Windows.Management.Deployment.PackageManager().AddPackageByUriAsync(new Uri(msix), options);
                },
                RemovePackageAsync: async fullName =>
                {
                    await new Windows.Management.Deployment.PackageManager().RemovePackageAsync(fullName);
                },
                WriteClassicMenu: () => WriteClassicContextMenu(exe),
                RemoveClassicMenu: RemoveClassicContextMenu,
                Log: Log);
            await ReconcileContextMenuAsync(env);
        }
        catch (Exception e)
        {
            Log?.Invoke("shell: context menu reconciliation failed: " + e.Message);
        }
        finally
        {
            ContextMenuGate.Release();
        }
    }

    /// <summary>
    /// Decides whether the sparse package or the classic registry fallback owns the
    /// Explorer context menu. Returns true when the sparse package owns the menu.
    /// </summary>
    internal static async Task<bool> ReconcileContextMenuAsync(ContextMenuEnvironment env)
    {
        var dir = Path.GetDirectoryName(env.ExePath) ?? "";
        var msix = Path.Combine(dir, "shell", "nekodrop-shell.msix");
        var hasLocalPackage = !string.IsNullOrEmpty(dir)
            && env.FileExists(msix)
            && HasShellFiles(dir, env.FileExists);

        IReadOnlyList<RegisteredMenuPackage> packages;
        try { packages = env.ListPackages(); }
        catch (Exception e)
        {
            env.Log?.Invoke("shell: could not query sparse menu packages: " + e.Message);
            packages = [];
        }

        if (hasLocalPackage)
        {
            if (packages.Any(p => IsUpToDatePackage(p) && PathsEqual(p.ExternalPath, dir)))
            {
                env.RemoveClassicMenu();
                return true;
            }

            Exception? addError = null;
            try
            {
                await env.AddPackageAsync(msix, dir);
            }
            catch (Exception firstError)
            {
                // A broken stale package (whose external folder no longer has nekodrop-shell.dll)
                // can block re-registration when the signing certificate changed: drop it and retry once.
                var brokenPackages = packages.Where(p => !IsWorkingPackage(p, env.FileExists)).ToList();
                if (brokenPackages.Count > 0)
                {
                    foreach (var broken in brokenPackages)
                    {
                        try { await env.RemovePackageAsync(broken.FullName); }
                        catch (Exception re)
                        {
                            env.Log?.Invoke($"shell: could not remove stale sparse menu package {broken.FullName}: {re.Message}");
                        }
                    }
                    try { await env.AddPackageAsync(msix, dir); }
                    catch (Exception retryError) { addError = retryError; }
                }
                else
                {
                    addError = firstError;
                }
            }

            if (addError is null)
            {
                env.RemoveClassicMenu();
                return true;
            }

            env.Log?.Invoke($"shell: sparse menu package registration failed ({addError.Message})");

            IReadOnlyList<RegisteredMenuPackage> after;
            try { after = env.ListPackages(); }
            catch (Exception) { after = packages; }

            if (after.Any(p => IsWorkingPackage(p, env.FileExists)))
            {
                env.Log?.Invoke("shell: keeping existing working sparse menu package; skipping classic registry fallback");
                env.RemoveClassicMenu();
                return true;
            }

            env.Log?.Invoke("shell: falling back to classic registry context menu");
            env.WriteClassicMenu();
            return false;
        }

        // Local directory has no sparse package (e.g. unpackaged development run):
        // reuse an already-installed working sparse package if present so we don't add a duplicate entry.
        if (packages.Any(p => IsWorkingPackage(p, env.FileExists)))
        {
            env.RemoveClassicMenu();
            return true;
        }

        env.WriteClassicMenu();
        return false;
    }

    public static void Unregister()
    {
        var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes", true);
        classes?.DeleteSubKeyTree(@"*\shell\nekodrop", false);
        classes?.DeleteSubKeyTree(@"Directory\shell\nekodrop", false);
        classes?.DeleteSubKeyTree("nekodrop", false);
        classes?.DeleteSubKeyTree("nekodrop.plugin", false);
        classes?.DeleteSubKeyTree(@"AppUserModelId\" + Aumid, false);
        string? owner;
        using (var ext = classes?.OpenSubKey(".nekoplugin")) owner = ext?.GetValue("") as string;
        if (owner == "nekodrop.plugin") classes?.DeleteSubKeyTree(".nekoplugin", false);
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\nekodrop", false);
        using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
        run?.DeleteValue("nekodrop", false);
        var sendTo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "nekodrop.lnk");
        if (File.Exists(sendTo)) File.Delete(sendTo);
        try
        {
            var pm = new Windows.Management.Deployment.PackageManager();
            foreach (var p in MenuPackages().ToList())
                pm.RemovePackageAsync(p.Id.FullName).AsTask().Wait(TimeSpan.FromSeconds(30));
        }
        catch (Exception) { }
    }

    static void CreateShortcut(string path, string target, string args)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type is null) return;
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = target;
        link.Arguments = args;
        link.IconLocation = target + ",0";
        link.Save();
    }

    static string X(string s) => SecurityElement.Escape(s) ?? "";

    const string IdentityKey = @"Software\Classes\AppUserModelId\" + Aumid;

    /// <summary>
    /// Windows shows notifications only for an identity it knows. The installer's
    /// Start menu shortcut carries it; without that shortcut (deleted, or a copy
    /// that was not installed) the identity is registered for this user.
    /// </summary>
    static void RegisterIdentity()
    {
        if (new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs }
            .Any(f => File.Exists(Path.Combine(Environment.GetFolderPath(f), "nekodrop", "nekodrop.lnk")))) return;
        using (var known = Registry.CurrentUser.OpenSubKey(IdentityKey))
            if (known?.GetValue("DisplayName") is not null) return;
        using var key = Registry.CurrentUser.CreateSubKey(IdentityKey);
        key.SetValue("DisplayName", "nekodrop");
        Log?.Invoke("notification: no Start menu shortcut; registered nekodrop's notifications for this user");
    }

    /// <summary>Why Windows will not show a notification; null when it will.</summary>
    internal static string? Blocked(NotificationSetting setting) => setting switch
    {
        NotificationSetting.Enabled => null,
        NotificationSetting.DisabledForApplication => "nekodrop's notifications are turned off in Windows Settings",
        NotificationSetting.DisabledForUser => "notifications are turned off in Windows Settings",
        NotificationSetting.DisabledByGroupPolicy => "notifications are turned off by group policy",
        _ => "notifications are not available: " + setting,
    };

    /// <summary>Shows a notification; returns why it could not be shown (also logged), or null.</summary>
    static string? Show(string xml, string? tag = null)
    {
        Try(RegisterProtocol);
        try { RegisterIdentity(); }
        catch (Exception e) { Log?.Invoke("notification: identity not registered: " + e.Message); }
        string? error;
        try
        {
            var doc = new XmlDocument();
            doc.LoadXml(xml);
            var toast = new ToastNotification(doc);
            if (tag is not null) { toast.Tag = tag; toast.Group = "nekodrop"; }
            toast.Failed += (_, e) => Log?.Invoke($"notification: Windows did not show it: 0x{e.ErrorCode.HResult:X8} {e.ErrorCode.Message}");
            var notifier = ToastNotificationManager.CreateToastNotifier(Aumid);
            notifier.Show(toast);
            // Turned off in Windows, Show drops the notification without an error.
            // The setting cannot be read (element not found) before Windows knows the identity.
            try { error = Blocked(notifier.Setting); }
            catch (Exception e) when (e.HResult == unchecked((int)0x80070490)) { error = null; }
        }
        catch (Exception e) { error = $"0x{e.HResult:X8} {e.Message}".Trim(); }
        if (error is not null) Log?.Invoke("notification: not shown: " + error);
        return error;
    }

    /// <summary>"iPhone 想发送 2 张照片" with optional FileIcon hero preview and 接受 / 总是接受 / 拒绝.</summary>
    public static void AskToast(string id, string sender, string what, string? heroImagePath = null, bool allowAlways = true,
                                string protocol = "AirDrop")
    {
        var accept = X($"nekodrop:answer?id={Uri.EscapeDataString(id)}&accept=1");
        var always = X($"nekodrop:answer?id={Uri.EscapeDataString(id)}&accept=1&always=1");
        var decline = X($"nekodrop:answer?id={Uri.EscapeDataString(id)}&accept=0");
        var alwaysAction = allowAlways ? $"<action content=\"{X(L.T("accept.always"))}\" arguments=\"{always}\" activationType=\"protocol\"/>" : "";
        var heroXml = "";
        if (!string.IsNullOrEmpty(heroImagePath) && File.Exists(heroImagePath) && MediaHelper.IsToastPreviewable(heroImagePath))
            heroXml = $"\n                <image placement=\"hero\" src=\"{X(new Uri(heroImagePath).AbsoluteUri)}\"/>";
        Show($"""
            <toast scenario="reminder" launch="{X("nekodrop:open")}" activationType="protocol">
              <visual><binding template="ToastGeneric">
                <text>{X(protocol == "AirDrop" ? L.F("ask.title", sender) : L.F("ask.via", sender, protocol))}</text>
                <text>{X(what)}</text>{heroXml}
              </binding></visual>
              <actions>
                <action content="{X(L.T("accept"))}" arguments="{accept}" activationType="protocol"/>
                {alwaysAction}
                <action content="{X(L.T("decline"))}" arguments="{decline}" activationType="protocol"/>
              </actions>
            </toast>
            """, "ask-" + id);
    }

    /// <summary>"nekodrop 0.1.17 is available" with Update / Later.</summary>
    public static void UpdateToast(string version, bool preview)
    {
        Show($"""
            <toast launch="{X("nekodrop:update")}" activationType="protocol">
              <visual><binding template="ToastGeneric">
                <text>{X(L.F("update.title", version))}</text>
                <text>{X(L.T(preview ? "update.bodyPreview" : "update.body"))}</text>
              </binding></visual>
              <actions>
                <action content="{X(L.T("update.now"))}" arguments="{X("nekodrop:update")}" activationType="protocol"/>
                <action content="{X(L.T("update.later"))}" arguments="dismiss" activationType="system"/>
              </actions>
            </toast>
            """, "update");
    }

    public static void DoneToast(string id, string title, string body, string? folder)
    {
        var launch = folder is null ? "nekodrop:open" : $"nekodrop:folder?path={Uri.EscapeDataString(folder)}";
        Show($"""
            <toast launch="{X(launch)}" activationType="protocol">
              <visual><binding template="ToastGeneric">
                <text>{X(title)}</text>
                <text>{X(body)}</text>
              </binding></visual>
            </toast>
            """);
        try { ToastNotificationManager.History.Remove("ask-" + id, "nekodrop", Aumid); }
        catch (Exception) { }
    }

    /// <summary>
    /// Rich notification after receiving files or links: optional hero image preview,
    /// one-click Copy to clipboard / Copy link, and Open link / Open folder.
    /// Hero preview + Copy to clipboard button UX inspired by DropBridge.
    /// </summary>
    public static void ReceivedToast(string id, string title, string body, string folder,
                                     string? recordId, string? heroImagePath = null, bool isLink = false,
                                     string? batchId = null, string? subtitle = null)
    {
        var launch = isLink && recordId is not null
            ? $"nekodrop:openurl?id={Uri.EscapeDataString(recordId)}"
            : $"nekodrop:folder?path={Uri.EscapeDataString(folder)}";
        var heroXml = "";
        if (!string.IsNullOrEmpty(heroImagePath) && File.Exists(heroImagePath) && MediaHelper.IsToastPreviewable(heroImagePath))
            heroXml = $"\n                <image placement=\"hero\" src=\"{X(new Uri(heroImagePath).AbsoluteUri)}\"/>";
        var subXml = string.IsNullOrEmpty(subtitle) ? "" : $"\n                <text>{X(subtitle)}</text>";

        var actionsXml = "";
        if (recordId is not null)
        {
            var copyArg = batchId is not null
                ? X($"nekodrop:copy?batch={Uri.EscapeDataString(batchId)}")
                : X($"nekodrop:copy?id={Uri.EscapeDataString(recordId)}");
            if (isLink)
            {
                var openUrlArg = X($"nekodrop:openurl?id={Uri.EscapeDataString(recordId)}");
                actionsXml = $"""
                  <actions>
                    <action content="{X(L.T("toast.openLink"))}" arguments="{openUrlArg}" activationType="protocol"/>
                    <action content="{X(L.T("toast.copyLink"))}" arguments="{copyArg}" activationType="protocol"/>
                  </actions>
                """;
            }
            else
            {
                var folderArg = X($"nekodrop:folder?path={Uri.EscapeDataString(folder)}");
                actionsXml = $"""
                  <actions>
                    <action content="{X(L.T("toast.copy"))}" arguments="{copyArg}" activationType="protocol"/>
                    <action content="{X(L.T("main.openFolder"))}" arguments="{folderArg}" activationType="protocol"/>
                  </actions>
                """;
            }
        }

        Show($"""
            <toast launch="{X(launch)}" activationType="protocol">
              <visual><binding template="ToastGeneric">
                <text>{X(title)}</text>
                <text>{X(body)}</text>{subXml}{heroXml}
              </binding></visual>
              {actionsXml}
            </toast>
            """);
        try { ToastNotificationManager.History.Remove("ask-" + id, "nekodrop", Aumid); }
        catch (Exception) { }
    }

    /// <summary>A module's notification (plugin call notify), attributed to it; returns why it was not shown, or null.</summary>
    public static string? PluginToast(string plugin, string title, string body)
    {
        return Show($"""
            <toast launch="{X("nekodrop:open")}" activationType="protocol">
              <visual><binding template="ToastGeneric">
                <text>{X(title)}</text>
                <text>{X(body)}</text>
                <text placement="attribution">{X(plugin)}</text>
              </binding></visual>
            </toast>
            """);
    }

    public static void CopiedToast(string title, string body)
    {
        Show($"""
            <toast launch="{X("nekodrop:open")}" activationType="protocol">
              <visual><binding template="ToastGeneric">
                <text>{X(title)}</text>
                <text>{X(body)}</text>
              </binding></visual>
            </toast>
            """, "copied");
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    /// <summary>
    /// The files selected in the Explorer window in front, for the hotkey;
    /// none when Explorer is not in front or nothing is selected.
    /// </summary>
    public static string[] ExplorerSelection()
    {
        try
        {
            var front = GetForegroundWindow();
            if (Type.GetTypeFromProgID("Shell.Application") is not { } type || Activator.CreateInstance(type) is not { } shellApp) return [];
            dynamic shell = shellApp;
            foreach (dynamic window in shell.Windows())
            {
                try
                {
                    if (new IntPtr(Convert.ToInt64(window.HWND)) != front) continue;
                    var picked = new List<string>();
                    foreach (dynamic item in window.Document.SelectedItems()) picked.Add((string)item.Path);
                    return [.. picked];
                }
                catch (Exception) { /* not a folder window */ }
            }
        }
        catch (Exception) { }
        return [];
    }

    /// <summary>
    /// When Windows started nekodrop from the Share sheet (the sparse package's
    /// share target): the shared files' paths, and the sheet is told it is done.
    /// A link, text or picture shared without a file (Edge's "Share", #167) is
    /// written to a file first: a link or text as .txt, a picture in its own
    /// format. None for an ordinary start.
    /// </summary>
    public static string[] SharedFiles()
    {
        try
        {
            if (Windows.ApplicationModel.AppInstance.GetActivatedEventArgs() is not
                Windows.ApplicationModel.Activation.ShareTargetActivatedEventArgs share) return [];
            var op = share.ShareOperation;
            string[] paths = [];
            try
            {
                op.ReportStarted();
                // Read off this STA thread, with a limit: Edge renders a shared
                // link on request, and a blocking WinRT wait on the UI thread can
                // leave the share sheet (and Edge with it) waiting for an answer
                // that never comes (#167).
                var read = Task.Run(() => SharedPaths(op.Data));
                if (read.Wait(TimeSpan.FromSeconds(20))) paths = read.Result;
                op.ReportDataRetrieved();
            }
            catch (Exception) { }
            finally
            {
                // Always answer the sheet, whatever happened above.
                try { op.ReportCompleted(); } catch (Exception) { }
            }
            return paths;
        }
        catch (Exception) { return []; /* not packaged, or not a share */ }
    }

    static string[] SharedPaths(Windows.ApplicationModel.DataTransfer.DataPackageView data)
    {
        var formats = Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems;
        if (data.Contains(formats))
        {
            var items = data.GetStorageItemsAsync().AsTask().GetAwaiter().GetResult();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToArray();
            if (paths.Length > 0) return paths;
        }
        var title = data.Properties?.Title;
        if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap))
        {
            var reference = data.GetBitmapAsync().AsTask().GetAwaiter().GetResult();
            using var stream = reference.OpenReadAsync().AsTask().GetAwaiter().GetResult().AsStreamForRead();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            var bytes = buffer.ToArray();
            if (bytes.Length > 0) return [WriteShared(title, "image", PictureExtension(bytes), bytes)];
        }
        if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.WebLink))
        {
            var link = data.GetWebLinkAsync().AsTask().GetAwaiter().GetResult();
            if (link != null)
            {
                if (SendRules.IsSendableUrl(link.AbsoluteUri)) return [link.AbsoluteUri];
                var text = (string.IsNullOrWhiteSpace(title) ? "" : title.Trim() + "\r\n") + link.AbsoluteUri + "\r\n";
                return [WriteShared(title, "link", ".txt", System.Text.Encoding.UTF8.GetBytes(text))];
            }
        }
        if (data.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text))
        {
            var text = data.GetTextAsync().AsTask().GetAwaiter().GetResult();
            if (!string.IsNullOrEmpty(text))
            {
                var trimmed = text.Trim();
                if (SendRules.IsSendableUrl(trimmed)) return [trimmed];
                return [WriteShared(title, "text", ".txt", System.Text.Encoding.UTF8.GetBytes(text))];
            }
        }
        return [];
    }

    /// <summary>The extension a picture's bytes call for (PNG unless it says otherwise).</summary>
    internal static string PictureExtension(byte[] b) =>
        b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? ".jpg"
        : b.Length >= 4 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' ? ".gif"
        : b.Length >= 2 && b[0] == (byte)'B' && b[1] == (byte)'M' ? ".bmp"
        : b.Length >= 12 && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P' ? ".webp"
        : ".png";

    /// <summary>A file name from a share's title: no characters Windows refuses, at most 60 long.</summary>
    internal static string ShareFileName(string? title, string fallback)
    {
        var bad = Path.GetInvalidFileNameChars();
        var name = new string((title ?? "").Select(c => bad.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        if (name.Length > 60) name = name[..60].Trim();
        return name.Length == 0 ? fallback : name;
    }

    /// <summary>Fallback for protocols that only transfer files: materializes web URL(s) as a UTF-8 .txt file.</summary>
    internal static string WriteSharedUrls(IReadOnlyList<string> urls)
    {
        var label = urls.Count == 1 ? TransferHistory.ShortUrlLabel(urls[0]) : "links";
        var text = string.Join("\r\n", urls) + "\r\n";
        return WriteShared(label, "link", ".txt", System.Text.Encoding.UTF8.GetBytes(text));
    }

    internal static string WriteShared(string? title, string fallback, string extension, byte[] bytes)
    {
        var root = Path.Combine(Path.GetTempPath(), "nekodrop-share");
        try
        {
            // Earlier shares' files: sent long ago (a day is far past any transfer).
            foreach (var old in Directory.Exists(root) ? Directory.GetDirectories(root) : [])
                if (Directory.GetCreationTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) Directory.Delete(old, true);
        }
        catch (Exception) { }
        var folder = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, ShareFileName(title, fallback) + extension);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
