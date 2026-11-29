// SPDX-License-Identifier: GPL-2.0-only
// NekoDropService: runs as LocalSystem, so taking the Wi-Fi card, locking DMA
// memory, creating the AWDL adapter and reading the Wi-Fi profile need no UAC.
using NekoDrop.Service;
using Microsoft.Extensions.Hosting.WindowsServices;

// --selftest: checks the card catalog offline (no card, registry or administrator
// rights), so scripts\build-installer.ps1 runs it on the build machine.
if (args.Contains("--dump-catalog"))
{
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(CardCatalog.ActiveProfiles.Select(p => new {
        p.VendorId, p.DeviceId, p.HardwareId, p.Capabilities.SupportsConcurrentWifi
    })));
    return;
}
if (args.Contains("--selftest"))
{
    var failures = CardCatalog.SelfTest();
    foreach (var f in failures) Console.Error.WriteLine("FAIL: " + f);
    Console.WriteLine(failures.Count == 0
        ? $"card catalog self-test passed ({CardCatalog.AllProfiles.Count} profiles, {CardCatalog.ActiveProfiles.Count} active)"
        : $"card catalog self-test: {failures.Count} failure(s)");
    Environment.ExitCode = failures.Count == 0 ? 0 : 1;
    return;
}

if (args is ["--configure-preshutdown"])
{
    RadioServiceLifetime.ConfigurePreshutdown();
    return;
}

using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
if (args.Contains("--give-back") || (!args.Contains("--status") && identity.IsSystem))
    ServiceConfig.EnsureSecureDirectory();

// The card the user matched to a model by hand, for every path below that looks for the card.
{
    var manual = ServiceConfig.Load();
    Card.Manual = new(manual.ManualCard, manual.ManualModel);
}

// --give-back: hand the card to the vendor's driver (Intel's today) and exit (uninstall, recovery).
if (args.Contains("--give-back"))
{
    using var s = new Supervisor();
    s.Stop("--give-back", giveBack: true);
    // The process ends here: wait for the vendor driver's interface and restore in line.
    WlanBackup.Restore(Console.WriteLine, TimeSpan.FromSeconds(60));
    return;
}

// --status: what the service would work with (no keys are read or printed).
if (args.Contains("--status"))
{
    var card = Card.Find();
    Console.WriteLine(card is null ? "card: none found"
        : $"card: {card.InstanceId}{Environment.NewLine}  driver service {card.Service}, INF {card.InfPath}, taken by nekodrop: {Card.TakenByProxy(card)}");
    if (card is not null)
    {
        var p = card.Profile;
        var c = p.Capabilities;
        Console.WriteLine($"  profile: {p.VendorName} {p.FamilyName} ({p.VendorId}:{p.DeviceId}), radio {p.Backend}, " +
                          $"concurrent Wi-Fi {c.SupportsConcurrentWifi}, register BAR >= 0x{c.MinBarBytes:x}");
        // Whether the bound driver looks like the vendor's own (only informative:
        // the service records any non-proxy driver to give the card back to).
        Console.WriteLine($"  bound driver provider \"{card.Provider}\": " +
                          (Card.BoundToProxy(card) ? "nekodrop's register proxy"
                           : CardCatalog.IsVendorProviderMatch(p, card.Provider) ? $"{p.VendorName}'s driver" : "not recognised as the vendor's driver"));
    }
    var net = Wlan.Current(out var why, readKey: false);
    Console.WriteLine(net is null ? $"wifi: {why}"
        : $"wifi: \"{net.Ssid}\" {net.Bssid} channel {net.Channel}, {net.Security}{(why == "" ? "" : " - " + why)}");
    var cfg = ServiceConfig.Load();
    Console.WriteLine($"mode {cfg.Mode}, start channel {cfg.StartChannel}, country \"{cfg.Country}\", peer channel {cfg.PeerChannel}");
    return;
}

// The service owns the card and reads the Wi-Fi key: only as LocalSystem.
if (!identity.IsSystem)
{
    Console.Error.WriteLine("NekoDropService runs as a Windows service (LocalSystem). Use --status, --selftest or --give-back here.");
    return;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "NekoDropService");
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = RadioServiceLifetime.RestoreTimeout);
builder.Services.AddSingleton<Supervisor>();
if (WindowsServiceHelpers.IsWindowsService()) builder.Services.AddSingleton<IHostLifetime, RadioServiceLifetime>();
builder.Services.AddHostedService<Worker>();
builder.Build().Run();

sealed class Worker(Supervisor sup, IHostLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        sup.Boot();
        await new ControlPipe(sup).Run(stoppingToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        sup.BeginShutdown();
        try { await base.StopAsync(cancellationToken); }
        finally
        {
            if (lifetime is RadioServiceLifetime scm) await scm.WaitForPower();
            sup.Dispose();
        }
    }
}
