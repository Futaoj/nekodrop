// SPDX-License-Identifier: GPL-2.0-only
namespace NekoDrop;

internal static class ShellSelfTest
{
    internal static int Run()
    {
        try
        {
            RunAsync().GetAwaiter().GetResult();
            Console.WriteLine("shell self-test: sparse-first context menu reconciliation passed");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine("FAIL " + e.Message);
            return 1;
        }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static async Task RunAsync()
    {
        foreach (var setting in Enum.GetValues<Windows.UI.Notifications.NotificationSetting>())
            Check(Shell.Blocked(setting) is null == (setting == Windows.UI.Notifications.NotificationSetting.Enabled),
                  $"notification setting {setting}");
        await CheckFreshInstallRegistersSparseAndClearsClassic();
        await CheckUpToDateMatchingDirSkipsAddAndClearsClassic();
        await CheckOlderSparseVersionUpgradesAndClearsClassic();
        await CheckMovedInstallDirReregistersSparse();
        await CheckBrokenStalePackageIsRemovedAndRetried();
        await CheckFailedUpgradeKeepsWorkingOlderSparseWithoutDuplicate();
        await CheckFailedRegistrationFallsBackToClassicAndLogs();
        await CheckDevRunReusesInstalledSparseWithoutDuplicate();
        await CheckDevRunWithoutWorkingSparseWritesClassicFallback();
    }

    sealed class Harness
    {
        public string ExePath { get; init; } = @"C:\Program Files\nekodrop\nekodrop.exe";
        public HashSet<string> ExistingFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<Shell.RegisteredMenuPackage> Packages { get; } = [];
        public List<(string Msix, string Dir)> AddCalls { get; } = [];
        public List<string> RemoveCalls { get; } = [];
        public List<string> Logs { get; } = [];
        public int WriteClassicCount { get; private set; }
        public int RemoveClassicCount { get; private set; }
        public Func<int, string, string, Task>? OnAddAsync { get; set; }

        public void AddInstallFiles(string dir, bool includeMsix = true)
        {
            ExistingFiles.Add(System.IO.Path.Combine(dir, "nekodrop.exe"));
            ExistingFiles.Add(System.IO.Path.Combine(dir, "nekodrop-shell.dll"));
            if (includeMsix) ExistingFiles.Add(System.IO.Path.Combine(dir, "shell", "nekodrop-shell.msix"));
        }

        public Shell.ContextMenuEnvironment Build() => new(
            ExePath: ExePath,
            FileExists: p => ExistingFiles.Contains(p),
            ListPackages: () => Packages.ToList(),
            AddPackageAsync: async (msix, dir) =>
            {
                AddCalls.Add((msix, dir));
                if (OnAddAsync is not null) await OnAddAsync(AddCalls.Count, msix, dir);
            },
            RemovePackageAsync: fullName =>
            {
                RemoveCalls.Add(fullName);
                Packages.RemoveAll(p => p.FullName == fullName);
                return Task.CompletedTask;
            },
            WriteClassicMenu: () => WriteClassicCount++,
            RemoveClassicMenu: () => RemoveClassicCount++,
            Log: Logs.Add);
    }

    static async Task CheckFreshInstallRegistersSparseAndClearsClassic()
    {
        var h = new Harness();
        h.AddInstallFiles(@"C:\Program Files\nekodrop");
        var sparseOwned = await Shell.ReconcileContextMenuAsync(h.Build());
        Check(sparseOwned, "fresh install should use sparse package");
        Check(h.AddCalls.Count == 1, "fresh install should register sparse package once");
        Check(h.RemoveClassicCount == 1 && h.WriteClassicCount == 0, "fresh install should remove classic keys without writing them");
        Check(h.Logs.Count == 0, "fresh install should not log errors");
    }

    static async Task CheckUpToDateMatchingDirSkipsAddAndClearsClassic()
    {
        var h = new Harness { ExePath = @"c:\program files\nekodrop\nekodrop.exe" };
        h.AddInstallFiles(@"C:\Program Files\nekodrop");
        h.Packages.Add(new("nekodrop.shell_0.4.0.0_neutral__abc", 0, 4, @"C:\Program Files\nekodrop\"));
        var sparseOwned = await Shell.ReconcileContextMenuAsync(h.Build());
        Check(sparseOwned, "up-to-date package should keep sparse ownership");
        Check(h.AddCalls.Count == 0, "up-to-date matching package should not call AddPackageAsync");
        Check(h.RemoveClassicCount == 1 && h.WriteClassicCount == 0, "up-to-date matching package should clean up classic keys");
    }

    static async Task CheckOlderSparseVersionUpgradesAndClearsClassic()
    {
        var h = new Harness();
        h.AddInstallFiles(@"C:\Program Files\nekodrop");
        h.Packages.Add(new("nekodrop.shell_0.3.0.0_neutral__abc", 0, 3, @"C:\Program Files\nekodrop\"));
        var sparseOwned = await Shell.ReconcileContextMenuAsync(h.Build());
        Check(sparseOwned, "upgraded sparse package should own the menu");
        Check(h.AddCalls.Count == 1, "0.3.0.0 package should trigger upgrade to 0.4.0.0");
        Check(h.RemoveClassicCount == 1 && h.WriteClassicCount == 0, "upgrade should remove classic keys");
    }

    static async Task CheckMovedInstallDirReregistersSparse()
    {
        var h = new Harness { ExePath = @"D:\nekodrop\nekodrop.exe" };
        h.AddInstallFiles(@"D:\nekodrop");
        h.AddInstallFiles(@"C:\Program Files\nekodrop");
        h.Packages.Add(new("nekodrop.shell_0.4.0.0_neutral__abc", 0, 4, @"C:\Program Files\nekodrop\"));
        var sparseOwned = await Shell.ReconcileContextMenuAsync(h.Build());
        Check(sparseOwned, "moved install should re-register sparse package");
        Check(h.AddCalls.Count == 1 && h.AddCalls[0].Dir == @"D:\nekodrop", "moved install should point sparse package to D:\\nekodrop");
        Check(h.RemoveClassicCount == 1 && h.WriteClassicCount == 0, "moved install should remove classic keys");
    }

    static async Task CheckBrokenStalePackageIsRemovedAndRetried()
    {
        var h = new Harness { ExePath = @"D:\nekodrop\nekodrop.exe" };
        h.AddInstallFiles(@"D:\nekodrop");
        h.Packages.Add(new("nekodrop.shell_0.4.0.0_neutral__old", 0, 4, @"C:\Deleted\nekodrop\"));
        h.OnAddAsync = (attempt, _, _) =>
        {
            if (attempt == 1) throw new InvalidOperationException("certificate mismatch");
            return Task.CompletedTask;
        };
        var sparseOwned = await Shell.ReconcileContextMenuAsync(h.Build());
        Check(sparseOwned, "retry after removing broken stale package should succeed");
        Check(h.RemoveCalls.SequenceEqual(["nekodrop.shell_0.4.0.0_neutral__old"]), "broken stale package should be removed before retry");
        Check(h.AddCalls.Count == 2, "registration should retry once after removing broken stale package");
        Check(h.RemoveClassicCount == 1 && h.WriteClassicCount == 0, "successful retry should remove classic keys");
    }

    static async Task CheckFailedUpgradeKeepsWorkingOlderSparseWithoutDuplicate()
    {
        var h = new Harness();
        h.AddInstallFiles(@"C:\Program Files\nekodrop");
        h.Packages.Add(new("nekodrop.shell_0.3.0.0_neutral__abc", 0, 3, @"C:\Program Files\nekodrop\"));
        h.OnAddAsync = (_, _, _) => throw new InvalidOperationException("unsigned package");
        var sparseOwned = await Shell.ReconcileContextMenuAsync(h.Build());
        Check(sparseOwned, "working 0.3.0.0 sparse package should stay active when upgrade fails");
        Check(h.RemoveCalls.Count == 0, "working older sparse package must not be removed");
        Check(h.RemoveClassicCount == 1 && h.WriteClassicCount == 0, "must not write duplicate classic keys while 0.3.0.0 works");
        Check(h.Logs.Any(l => l.Contains("unsigned package")) && h.Logs.Any(l => l.Contains("keeping existing working sparse")),
              "failed upgrade should log both the error and the reuse decision");
    }

    static async Task CheckFailedRegistrationFallsBackToClassicAndLogs()
    {
        var h = new Harness();
        h.AddInstallFiles(@"C:\Program Files\nekodrop");
        h.OnAddAsync = (_, _, _) => throw new UnauthorizedAccessException("sideloading disabled");
        var sparseOwned = await Shell.ReconcileContextMenuAsync(h.Build());
        Check(!sparseOwned, "failed registration with no existing package should fall back to classic");
        Check(h.WriteClassicCount == 1 && h.RemoveClassicCount == 0, "fallback should write classic keys");
        Check(h.Logs.Any(l => l.Contains("sideloading disabled")) && h.Logs.Any(l => l.Contains("falling back to classic")),
              "fallback should be logged");
    }

    static async Task CheckDevRunReusesInstalledSparseWithoutDuplicate()
    {
        var h = new Harness { ExePath = @"E:\GitHub\nekodrop\app\client\bin\Debug\nekodrop.exe" };
        h.ExistingFiles.Add(h.ExePath);
        h.AddInstallFiles(@"D:\nekodrop", includeMsix: false);
        h.Packages.Add(new("nekodrop.shell_0.3.0.0_neutral__abc", 0, 3, @"D:\nekodrop\"));
        var sparseOwned = await Shell.ReconcileContextMenuAsync(h.Build());
        Check(sparseOwned, "dev run should reuse existing working sparse package");
        Check(h.AddCalls.Count == 0, "dev run without msix must not call AddPackageAsync");
        Check(h.RemoveClassicCount == 1 && h.WriteClassicCount == 0, "dev run should remove stale classic keys to prevent duplicates");
    }

    static async Task CheckDevRunWithoutWorkingSparseWritesClassicFallback()
    {
        // Case A: no sparse packages at all
        var clean = new Harness { ExePath = @"E:\GitHub\nekodrop\app\client\bin\Debug\nekodrop.exe" };
        clean.ExistingFiles.Add(clean.ExePath);
        var cleanOwned = await Shell.ReconcileContextMenuAsync(clean.Build());
        Check(!cleanOwned && clean.WriteClassicCount == 1 && clean.RemoveClassicCount == 0,
              "dev run without any sparse package should write classic fallback");

        // Case B: orphaned sparse package whose external DLL no longer exists
        var orphaned = new Harness { ExePath = @"E:\GitHub\nekodrop\app\client\bin\Debug\nekodrop.exe" };
        orphaned.ExistingFiles.Add(orphaned.ExePath);
        orphaned.Packages.Add(new("nekodrop.shell_0.4.0.0_neutral__abc", 0, 4, @"D:\Removed\nekodrop\"));
        var orphanedOwned = await Shell.ReconcileContextMenuAsync(orphaned.Build());
        Check(!orphanedOwned && orphaned.WriteClassicCount == 1 && orphaned.RemoveClassicCount == 0,
              "dev run with broken orphaned sparse package should write classic fallback");
    }
}
