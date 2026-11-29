// SPDX-License-Identifier: GPL-2.0-only
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace NekoDrop.Service;

/// <summary>Windows refused to bind a driver to the card (with its error code).</summary>
public sealed class CardBindException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Which driver owns the Wi-Fi card. Taking it binds the register-proxy driver
/// (what devcon's "update" does: UpdateDriverForPlugAndPlayDevices with
/// INSTALLFLAG_FORCE, since the vendor's driver ranks higher); giving it back
/// binds the vendor's own INF the same way, so no package is ever deleted.
/// Which cards, and their proxy and driver names, come from CardCatalog.
/// </summary>
public static class Card
{
    /// <summary>
    /// The PCI device IDs of the cards the service takes, without the vendor.
    /// Kept for callers of the earlier list; new code uses CardCatalog, where a
    /// device ID is only meaningful with its vendor ID.
    /// </summary>
    public static readonly string[] DeviceIds = CardCatalog.ActiveProfiles.Select(p => p.DeviceId).ToArray();

    /// <param name="Profile">the catalog entry the card matched: vendor, radio, capabilities, proxy names</param>
    /// <param name="Provider">the bound driver's provider (class key ProviderName)</param>
    /// <param name="Problem">Device Manager's problem code (0: none, or the device is not started yet)</param>
    public sealed record Info(string InstanceId, string HardwareId, string Service, string InfPath,
                              AdapterProfile Profile, string Provider = "", uint Problem = 0);

    /// <summary>The user's manual choice (Settings, "Wi-Fi card"): a PCI hardware ID and a CardCatalog.ManualModels key.</summary>
    public sealed record ManualSelection(string HardwareId, string Model);
    public static volatile ManualSelection Manual = new("", "");

    /// <summary>
    /// The card to drive: a card the catalog recognizes by its ID first; when
    /// there is none, the card the user matched to a model by hand.
    /// </summary>
    public static Info? Find(string? instanceId = null)
    {
        Info? manual = null, automatic = null;
        var (manualHw, manualModel) = Manual;
        var set = SetupDiGetClassDevsW(IntPtr.Zero, "PCI", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (set == new IntPtr(-1)) return null;
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var id = InstanceId(set, ref data);
                if (instanceId is not null && !id.Equals(instanceId, StringComparison.OrdinalIgnoreCase)) continue;
                // Only active profiles: cards listed for diagnostics only are never taken.
                var profile = CardCatalog.MatchActive(id);
                if (profile is null && manual is null && manualHw.Length > 0 &&
                    id.StartsWith(manualHw, StringComparison.OrdinalIgnoreCase) &&
                    (id.Length == manualHw.Length || id[manualHw.Length] is '&' or '\\'))
                {
                    if (MaySelect(set, ref data) && CardCatalog.ManualProfile(id, manualModel) is { } mp)
                        manual = Describe(set, ref data, id, mp);
                    continue;
                }
                if (profile is null) continue;
                if (manualModel != "mt7925" || profile.HardwareId.Equals(manualHw, StringComparison.OrdinalIgnoreCase))
                    return Describe(set, ref data, id, profile);
                automatic ??= Describe(set, ref data, id, profile);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return automatic ?? manual;
    }

    static Info Describe(IntPtr set, ref SP_DEVINFO_DATA data, string id, AdapterProfile profile)
    {
        var service = RegistryProperty(set, ref data, SPDRP_SERVICE);
        var (inf, provider) = DriverInf(id);
        uint problem = 0;
        if (CM_Get_DevNode_Status(out _, out var p, data.DevInst, 0) == 0) problem = p;
        return new Info(id, profile.HardwareId, service, inf, profile, provider, problem);
    }

    /// <summary>A PCI device that may be a Wi-Fi card, for the manual choice.</summary>
    /// <param name="HardwareId">"PCI\VEN_xxxx&amp;DEV_yyyy"</param>
    /// <param name="Recognized">the catalog takes it by its ID</param>
    public sealed record Candidate(string HardwareId, string Name, bool Recognized);

    static readonly Guid NetClass = new("4d36e972-e325-11ce-bfc1-08002be10318");
    static readonly Guid RadioClass = new("42c93386-3172-4834-9a73-d5dbe38443f8");
    internal static bool IsManualClass(Guid guid, string compatibleIds) => guid == RadioClass ||
        (guid == NetClass && compatibleIds.Split('\0').Any(id => id.Contains("&CC_0280", StringComparison.OrdinalIgnoreCase)
            || id.StartsWith(@"PCI\CC_0280", StringComparison.OrdinalIgnoreCase)));

    static bool MaySelect(IntPtr set, ref SP_DEVINFO_DATA data) =>
        IsManualClass(data.ClassGuid, RegistryProperty(set, ref data, 0x02 /* SPDRP_COMPATIBLEIDS */));

    /// <summary>
    /// Recognized cards and wireless PCI network controllers from vendors with a nekodrop backend, for Settings' card list.
    /// </summary>
    public static IReadOnlyList<Candidate> Candidates()
    {
        var list = new List<Candidate>();
        var vendors = CardCatalog.ManualModels.Select(m => m.VendorId).ToHashSet();
        var set = SetupDiGetClassDevsW(IntPtr.Zero, "PCI", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (set == new IntPtr(-1)) return list;
        try
        {
            var data = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var id = InstanceId(set, ref data);
                if (!CardCatalog.TryParsePciId(id, out var v, out var d) || !vendors.Contains(v)) continue;
                var profile = CardCatalog.MatchActive(id);
                var recognized = profile is not null;
                if (!recognized && !MaySelect(set, ref data)) continue;
                var name = RegistryProperty(set, ref data, SPDRP_FRIENDLYNAME);
                if (name.Length == 0) name = RegistryProperty(set, ref data, SPDRP_DEVICEDESC);
                list.Add(new Candidate(profile?.HardwareId ?? $"PCI\\VEN_{v}&DEV_{d}", name, recognized));
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    public static bool TakenByProxy(Info card) =>
        string.Equals(card.Service, card.Profile.ProxyService, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Bound to nekodrop's proxy, running or not. The INF name says nothing
    /// (Windows renames it oemNN.inf), so the proxy INF's Provider tells it
    /// apart: a proxy that failed to start was taken for the vendor's driver
    /// and recorded as the one to give the card back to (issue #12).
    /// </summary>
    public static bool BoundToProxy(Info card) =>
        TakenByProxy(card) || string.Equals(card.Provider, card.Profile.ProxyProvider, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The card is bound to nekodrop-wlan.sys: Windows' Wi-Fi and AWDL on one
    /// driver. Only for cards that driver supports (all the Intel ones).
    /// </summary>
    public static bool ByKernelDriver(Info card) =>
        card.Profile.Capabilities.SupportsKernelDriver &&
        string.Equals(card.Service, "nekodrop-wlan", StringComparison.OrdinalIgnoreCase);

    /// <summary>Binds `inf` to the card, whatever ranks higher.</summary>
    /// <summary>
    /// Binds `inf` to the card, whatever ranks higher. The call has been seen to
    /// block for minutes (hardware, 2026-11-17); after `timeout` the caller goes
    /// on and checks which driver owns the card.
    /// </summary>
    public static void Bind(string hardwareId, string inf, TimeSpan? timeout = null)
    {
        var call = Bindings.Enqueue(hardwareId, inf);
        try { call.WaitAsync(timeout ?? TimeSpan.FromSeconds(45)).GetAwaiter().GetResult(); }
        catch (TimeoutException) { /* The caller polls the device. Later binds wait for this one. */ }
    }

    static readonly PnpBindQueue Bindings = new(BindDriver);

    internal static void WaitForPendingBind() => Bindings.WhenIdle().GetAwaiter().GetResult();

    internal static bool BindNow(string hardwareId, string inf) => Bindings.Enqueue(hardwareId, inf).GetAwaiter().GetResult();

    static bool BindDriver(string hardwareId, string inf)
    {
        if (UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, inf, INSTALLFLAG_FORCE, out var reboot))
            return reboot;
        var w = new Win32Exception(Marshal.GetLastWin32Error());
        throw new CardBindException($"binding {Path.GetFileName(inf)} failed: 0x{w.NativeErrorCode:x8} {w.Message}", w);
    }

    static string InstanceId(IntPtr set, ref SP_DEVINFO_DATA data)
    {
        var sb = new StringBuilder(512);
        return SetupDiGetDeviceInstanceIdW(set, ref data, sb, sb.Capacity, out _) ? sb.ToString() : "";
    }

    static string RegistryProperty(IntPtr set, ref SP_DEVINFO_DATA data, uint property)
    {
        var buf = new byte[1024];
        return SetupDiGetDeviceRegistryPropertyW(set, ref data, property, out _, buf, (uint)buf.Length, out var size)
            ? Encoding.Unicode.GetString(buf, 0, (int)Math.Max(0, size - 2)).TrimEnd('\0')
            : "";
    }

    /// <summary>The INF the card is bound to, as a full path (C:\Windows\INF\oemNN.inf), and its provider.</summary>
    static (string Inf, string Provider) DriverInf(string instanceId)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Enum\{instanceId}");
        var driver = key?.GetValue("Driver") as string;
        if (driver is null) return ("", "");
        using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Control\Class\{driver}");
        var inf = cls?.GetValue("InfPath") as string;
        var provider = cls?.GetValue("ProviderName") as string ?? "";
        return (inf is null ? "" : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", inf), provider);
    }

    internal static Guid? InterfaceGuid(string instanceId)
    {
        using var device = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instanceId}");
        if (device?.GetValue("Driver") is not string driver) return null;
        using var cls = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driver}");
        return Guid.TryParse(cls?.GetValue("NetCfgInstanceId") as string, out var id) ? id : null;
    }

    const uint DIGCF_PRESENT = 0x2, DIGCF_ALLCLASSES = 0x4, SPDRP_SERVICE = 0x4, INSTALLFLAG_FORCE = 0x1,
               SPDRP_DEVICEDESC = 0x0, SPDRP_CLASS = 0x7, SPDRP_FRIENDLYNAME = 0xC;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public uint cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr parent, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, uint property,
        out uint type, byte[] buffer, uint size, out uint required);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("cfgmgr32.dll")]
    static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);
    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hardwareId, string infPath,
        uint flags, out bool reboot);
}
