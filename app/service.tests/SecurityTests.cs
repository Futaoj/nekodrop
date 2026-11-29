// SPDX-License-Identifier: GPL-2.0-only
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NekoDrop.Service;
using Xunit;

namespace NekoDrop.Service.Tests;

public sealed class AdministratorFactAttribute : FactAttribute
{
    public AdministratorFactAttribute()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            Skip = "Setting an Administrators-owned directory needs an elevated Windows token";
    }
}

public class SecurityTests
{
    [Fact]
    public async Task ServiceDispatcherRejectsOrdinaryProcessBeforeStartingRadio()
    {
        using var host = new HostBuilder().Build();
        using var lifetime = new RadioServiceLifetime(host.Services.GetRequiredService<IHostApplicationLifetime>(),
            null!, NullLogger<RadioServiceLifetime>.Instance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var error = await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => lifetime.WaitForStartAsync(timeout.Token));
        Assert.Equal(1063, error.NativeErrorCode); // ERROR_FAILED_SERVICE_CONTROLLER_CONNECT
        await lifetime.StopAsync(timeout.Token);
    }

    [Fact]
    public void WindowsServiceAcceptsPreshutdownAndAllResumeSignals()
    {
        Assert.Equal(0x145u, RadioServiceLifetime.Accepted);
        Assert.Equal(TimeSpan.FromMinutes(3), RadioServiceLifetime.RestoreTimeout);
        Assert.True(RadioServiceLifetime.PowerAction(PowerBroadcastStatus.Suspend));
        foreach (var resume in new[] { PowerBroadcastStatus.ResumeAutomatic, PowerBroadcastStatus.ResumeSuspend, PowerBroadcastStatus.ResumeCritical })
            Assert.False(RadioServiceLifetime.PowerAction(resume));
        Assert.Null(RadioServiceLifetime.PowerAction(PowerBroadcastStatus.PowerStatusChange));
    }

    [Fact]
    public void StatusAcknowledgesOnlyTheSendingClientsGuid()
    {
        string token = Guid.NewGuid().ToString("N");
        var request = new JsonObject { ["token"] = token };
        Assert.Equal(token, (string?)ControlPipe.Status(new(), request)["token"]);
        foreach (var invalid in new JsonNode?[] { null, 4, " " + token, Guid.NewGuid().ToString(), new JsonObject() })
            Assert.False(ControlPipe.Status(new(), new JsonObject { ["token"] = invalid }).ContainsKey("token"));
    }

    [Fact]
    public async Task PipeReadsUtf8AndRetainsBufferedCommands()
    {
        var text = new string('A', PipeLines.Limit) + "\n飞行\r\nend";
        var reader = new PipeLines(new MemoryStream(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(PipeLines.Limit, (await reader.ReadAsync(default))!.Length);
        Assert.Equal("飞行", await reader.ReadAsync(default));
        Assert.Equal("end", await reader.ReadAsync(default));
        Assert.Null(await reader.ReadAsync(default));
    }

    [Fact]
    public async Task PipeRejectsOversizeBeforeDecoding()
    {
        var reader = new PipeLines(new MemoryStream(new byte[PipeLines.Limit + 1]));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync(default));
    }

    [Fact]
    public void PipeSecuritySupportsOwnerVerificationWithoutCreatingInstances()
    {
        var acl = ControlPipe.Security();
        Assert.True(((SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier))!).IsWellKnown(WellKnownSidType.LocalSystemSid));
        var rules = acl.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        var interactive = rules.Single(r => ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.InteractiveSid));
        Assert.True(interactive.PipeAccessRights.HasFlag(PipeAccessRights.ReadPermissions));
        Assert.False(interactive.PipeAccessRights.HasFlag(PipeAccessRights.CreateNewInstance));
        Assert.Contains(rules, r => ((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.NetworkSid)
            && r.AccessControlType == AccessControlType.Deny);
        foreach (var cmd in new[] { "card-manual", "wifi-forget", "mode", "fast-unlock", "coex-plan", "high-throughput", "e138-indoor-cn" })
            Assert.True(ControlPipe.NeedsAdmin(cmd));
        Assert.False(ControlPipe.NeedsAdmin("status"));
    }

    [Fact]
    public async Task PipeChecksTheConnectedIdentificationToken()
    {
        var name = $"nekodrop-test-{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await Task.WhenAll(server.WaitForConnectionAsync(timeout.Token), client.ConnectAsync(timeout.Token));
        await Task.WhenAll(client.WriteAsync(new byte[] { 1 }, timeout.Token).AsTask(),
            server.ReadExactlyAsync(new byte[1], timeout.Token).AsTask());
        using var expected = WindowsIdentity.GetCurrent();
        Assert.Equal(new WindowsPrincipal(expected).IsInRole(WindowsBuiltInRole.Administrator), ControlPipe.IsAdministrator(server));
    }

    [Fact]
    public void StationFieldsAndManualCardsAreCheckedBeforeUse()
    {
        Assert.True(Wlan.ValidStationField("机场 Wi-Fi"));
        foreach (var c in new[] { '\r', '\n', '\0', '\t' }) Assert.False(Wlan.ValidStationField("a" + c + "b"));
        var netClass = Guid.Parse("4d36e972-e325-11ce-bfc1-08002be10318");
        Assert.True(Card.IsManualClass(netClass, @"PCI\CC_028000"));
        Assert.False(Card.IsManualClass(netClass, @"PCI\CC_020000"));
        Assert.False(Card.IsManualClass(Guid.Empty, @"PCI\CC_028000"));
    }

    [Fact]
    public void BackupSelectsOnlyTheBoundPciInterface()
    {
        var usb = Guid.NewGuid();
        var pci = Guid.NewGuid();
        Assert.Equal(pci, WlanBackup.SelectInterface(pci, [usb, pci]));
        Assert.Null(WlanBackup.SelectInterface(pci, [usb]));
        Assert.Null(WlanBackup.SelectInterface(null, [usb]));
    }

    [Fact]
    public void ExistingDpapiProfileOpensWithoutKeepingPasswordInMetadata()
    {
        var dir = Directory.CreateTempSubdirectory();
        var file = Path.Combine(dir.FullName, "networks.dat");
        try
        {
            byte[] legacy = """[{"Ssid":"test","Passphrase":"example-password","AutoConnect":true}]"""u8.ToArray();
            File.WriteAllBytes(file, ProtectedData.Protect(legacy, null, DataProtectionScope.LocalMachine));
            var networks = KnownNetworks.Load(file);
            Assert.True(networks.Find("test")?.HasKey);
            Assert.DoesNotContain("example-password", System.Text.Json.JsonSerializer.Serialize(networks.All()));
            Assert.Equal("example-password", networks.ReadCredentials("test")?.Passphrase);
        }
        finally { File.Delete(file); dir.Delete(); }
    }

    [AdministratorFact]
    public void SecureProfileFileIsAtomicAndKeepsSystemAndAdministratorAcl()
    {
        var dir = Directory.CreateTempSubdirectory();
        var file = Path.Combine(dir.FullName, "networks.dat");
        try
        {
            var store = KnownNetworks.Load(file);
            store.Remember("test", "original-password", null, false);
            store.Remember("test", "updated-password", null, false);
            var reopened = KnownNetworks.Load(file);
            Assert.Equal("updated-password", reopened.ReadCredentials("test")?.Passphrase);
            var acl = new FileInfo(file).GetAccessControl();
            Assert.True(acl.AreAccessRulesProtected);
            var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
            Assert.Equal(2, rules.Length);
            Assert.All(rules, rule => Assert.True(((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid)
                || ((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)));
            Assert.Single(dir.GetFiles());
        }
        finally { File.Delete(file); dir.Delete(); }
    }

    [Fact]
    public void FailedProfileWriteLeavesTheActiveNetworkListIntact()
    {
        var dir = Directory.CreateTempSubdirectory();
        var parent = Path.Combine(dir.FullName, "unavailable");
        var path = Path.Combine(parent, "networks.dat");
        var store = KnownNetworks.Load(path);
        File.WriteAllText(parent, "fixture");
        try
        {
            var error = Record.Exception(() => store.Remember("test", null, null, open: true));
            Assert.NotNull(error);
            Assert.Empty(store.All());
        }
        finally { File.Delete(parent); dir.Delete(); }
    }

    [Fact]
    public void DaemonShutdownWaitsForQuitAndReleasesTheProcess()
    {
        var runner = new DaemonRunner(_ => { });
        var command = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var process = runner.StartRadio(command, ["-NoProfile", "-NonInteractive", "-Command",
            "if ([Console]::ReadLine() -ne 'quit') { exit 2 }"], _ => { });
        var id = process.Id;
        try { runner.Stop(RadioBackendKind.MtkRadio); }
        finally { if (!runner.RadioDown) runner.Stop(RadioBackendKind.Iwx); }
        Assert.True(runner.RadioDown && runner.AwdlDown);
        Assert.Throws<ArgumentException>(() => System.Diagnostics.Process.GetProcessById(id));
        runner.Stop(RadioBackendKind.MtkRadio);
    }

    [Fact]
    public void StationCoordinatorRejectsInvalidBssidBeforePersisting()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "networks.dat");
            var coordinator = new WifiStationCoordinator(KnownNetworks.Load(path));
            var candidate = new System.Text.Json.Nodes.JsonObject { ["security"] = "open", ["bssid"] = "invalid\n" };
            Assert.NotEmpty(coordinator.Prepare(candidate, "network", null, true, false, out var network));
            Assert.Null(network);
            Assert.False(File.Exists(path));
        }
        finally { dir.Delete(); }
    }

    [Fact]
    public void SupervisorDefersWakeUntilLastStopAndSuppressesItDuringShutdown()
    {
        var life = new RadioLifecycle();
        life.BeginStop();
        life.BeginStop();
        Assert.False(life.RequestStart());
        Assert.False(life.EndStop());
        Assert.True(life.EndStop());
        Assert.True(life.Suspend(wanted: true));
        Assert.False(life.Suspend(wanted: false));
        Assert.False(life.RequestStart());
        Assert.True(life.Resume(out bool wanted));
        Assert.True(wanted);
        Assert.False(life.Resume(out _));
        life.BeginStop();
        Assert.False(life.RequestStart());
        Assert.True(life.Shutdown());
        Assert.False(life.Shutdown());
        Assert.False(life.EndStop());
        Assert.False(life.RequestStart());
    }

    [Fact]
    public async Task PnpBindTimeoutDoesNotOverlapVendorRestore()
    {
        using var firstEntered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        int calls = 0, active = 0;
        var binds = new PnpBindQueue((id, inf) =>
        {
            Assert.Equal(1, Interlocked.Increment(ref active));
            Interlocked.Increment(ref calls);
            try
            {
                if (inf == "proxy.inf")
                {
                    firstEntered.Set();
                    Assert.True(release.Wait(TimeSpan.FromSeconds(5)));
                    throw new InvalidOperationException("late bind failure");
                }
                return false;
            }
            finally { Interlocked.Decrement(ref active); }
        });
        var first = binds.Enqueue("card", "proxy.inf");
        Assert.True(firstEntered.Wait(TimeSpan.FromSeconds(5)));
        Assert.Same(first, binds.Enqueue("CARD", "PROXY.INF"));
        var restore = binds.Enqueue("card", "vendor.inf");
        release.Set();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.False(await restore);
        await binds.WhenIdle();
        Assert.Equal(2, calls);
    }
}
