#Requires -RunAsAdministrator
# Installs NekoDrop's NetAdapterCx virtual Ethernet adapter (ROOT\NEKODROP_VNIC,
# *IfType = 6 / IF_TYPE_ETHERNET_CSMACD), names it "nekodrop", configures DHCP
# and metric 500, and smoothly migrates any legacy TAP-Windows "nekodrop" adapter
# to "nekodrop-tap-backup" so fallback stays intact without name collisions.
param(
  [string]$VnicInf = (Join-Path $PSScriptRoot 'vnic\nekodrop_vnic.inf'),
  [string]$AdapterName = 'nekodrop'
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $VnicInf)) {
  throw "NekoDrop VNIC INF not found: $VnicInf"
}
$VnicInf = (Resolve-Path -LiteralPath $VnicInf).Path

$VnicHwId = 'ROOT\NEKODROP_VNIC'
$VnicDescLike = 'NekoDrop Virtual Ethernet Adapter*'
$TapDescLike = 'TAP-Windows Adapter V9*'

function LiveVnicAdapters {
  @(Get-NetAdapter -IncludeHidden -ErrorAction SilentlyContinue |
    Where-Object { $_.InterfaceDescription -like $VnicDescLike -and $_.Status -ne 'Not Present' })
}

# Inline SetupAPI + Newdev helper: creates a ROOT\NEKODROP_VNIC net device node
# and binds the INF without requiring external devcon.exe.
if (-not ('NekoDrop.VnicSetup' -as [type])) {
  Add-Type -Namespace NekoDrop -Name VnicSetup -MemberDefinition @'
[DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid ClassGuid, IntPtr hwndParent);

[DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern bool SetupDiCreateDeviceInfo(
    IntPtr DeviceInfoSet, string DeviceName, ref Guid ClassGuid,
    string DeviceDescription, IntPtr hwndParent, uint CreationFlags,
    ref SP_DEVINFO_DATA DeviceInfoData);

[DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern bool SetupDiSetDeviceRegistryProperty(
    IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData,
    uint Property, byte[] PropertyBuffer, uint PropertyBufferSize);

[DllImport("setupapi.dll", SetLastError = true)]
public static extern bool SetupDiCallClassInstaller(
    uint InstallFunction, IntPtr DeviceInfoSet, ref SP_DEVINFO_DATA DeviceInfoData);

[DllImport("setupapi.dll", SetLastError = true)]
public static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

[DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern bool UpdateDriverForPlugAndPlayDevices(
    IntPtr hwndParent, string HardwareId, string FullInfPath,
    uint InstallFlags, out bool bRebootRequired);

[StructLayout(LayoutKind.Sequential)]
public struct SP_DEVINFO_DATA {
    public uint cbSize;
    public Guid ClassGuid;
    public uint DevInst;
    public IntPtr Reserved;
}

public static void CreateRootDeviceAndInstall(string hwId, string infPath) {
    Guid netClass = new Guid("4d36e972-e325-11ce-bfc1-08002be10318");
    IntPtr devInfo = SetupDiCreateDeviceInfoList(ref netClass, IntPtr.Zero);
    if (devInfo == new IntPtr(-1))
        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfoList failed");
    try {
        SP_DEVINFO_DATA data = new SP_DEVINFO_DATA();
        data.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
        const uint DICD_GENERATE_ID = 0x00000001;
        if (!SetupDiCreateDeviceInfo(devInfo, "Net", ref netClass, null, IntPtr.Zero, DICD_GENERATE_ID, ref data))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCreateDeviceInfo failed");

        byte[] multiSz = System.Text.Encoding.Unicode.GetBytes(hwId + "\0\0");
        const uint SPDRP_HARDWAREID = 0x00000001;
        if (!SetupDiSetDeviceRegistryProperty(devInfo, ref data, SPDRP_HARDWAREID, multiSz, (uint)multiSz.Length))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "SetupDiSetDeviceRegistryProperty failed");

        const uint DIF_REGISTERDEVICE = 0x00000019;
        if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, devInfo, ref data))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "SetupDiCallClassInstaller(DIF_REGISTERDEVICE) failed");
    } finally {
        SetupDiDestroyDeviceInfoList(devInfo);
    }

    const uint INSTALLFLAG_FORCE = 0x00000001;
    bool reboot = false;
    if (!UpdateDriverForPlugAndPlayDevices(IntPtr.Zero, hwId, infPath, INSTALLFLAG_FORCE, out reboot))
        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "UpdateDriverForPlugAndPlayDevices failed");
}
'@
}

# 1. Remove stale phantom ("Not Present") adapters holding the target name.
foreach ($ghost in @(Get-NetAdapter -Name $AdapterName -IncludeHidden -ErrorAction SilentlyContinue | Where-Object Status -eq 'Not Present')) {
  "removing stale '$AdapterName' adapter ($($ghost.PnPDeviceID))"
  if ($ghost.PnPDeviceID) {
    try { & pnputil.exe /remove-device $ghost.PnPDeviceID | Out-Host } catch { }
  }
}

# 2. Stage and update the driver package in the Windows driver store.
& pnputil.exe /add-driver $VnicInf /install | Out-Host
if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 259 -and $LASTEXITCODE -ne 3010) {
  throw "pnputil /add-driver $VnicInf failed ($LASTEXITCODE)"
}

# 3. Migrate any legacy TAP-Windows adapter currently named 'nekodrop' so it
#    stays available as a fallback without colliding with the new VNIC alias.
$legacyTap = Get-NetAdapter -Name $AdapterName -IncludeHidden -ErrorAction SilentlyContinue |
             Where-Object { $_.Status -ne 'Not Present' -and $_.InterfaceDescription -like $TapDescLike } |
             Select-Object -First 1
if ($legacyTap) {
  $backupName = "$AdapterName-tap-backup"
  if (Get-NetAdapter -Name $backupName -IncludeHidden -ErrorAction SilentlyContinue) {
    $backupName = "$AdapterName-tap-backup-$(Get-Date -Format 'HHmmss')"
  }
  Rename-NetAdapter -Name $legacyTap.Name -NewName $backupName
  "migrated legacy TAP-Windows adapter '$AdapterName' -> '$backupName'"
}

# 4. Find an existing live NekoDrop VNIC or create a new ROOT\NEKODROP_VNIC node.
$vnic = LiveVnicAdapters | Select-Object -First 1
if (-not $vnic) {
  $before = LiveVnicAdapters | ForEach-Object InterfaceGuid
  [NekoDrop.VnicSetup]::CreateRootDeviceAndInstall($VnicHwId, $VnicInf)
  $deadline = (Get-Date).AddSeconds(20)
  while (-not $vnic -and (Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
    $vnic = LiveVnicAdapters | Where-Object { $before -notcontains $_.InterfaceGuid } | Select-Object -First 1
  }
  if (-not $vnic) { throw 'no new NekoDrop Virtual Ethernet Adapter appeared after driver install' }
  "created NekoDrop VNIC ($($vnic.PnPDeviceID))"
}

if ($vnic.Status -eq 'Disabled') {
  Enable-NetAdapter -Name $vnic.Name -Confirm:$false -ErrorAction SilentlyContinue
  Start-Sleep -Milliseconds 500
}
if ($vnic.Name -ne $AdapterName) {
  Rename-NetAdapter -Name $vnic.Name -NewName $AdapterName
  "renamed NekoDrop VNIC to '$AdapterName'"
}

# 5. Wait for IPv4 interface, enable DHCP, clear stale static settings, set metric 500.
$deadline = (Get-Date).AddSeconds(30)
while (-not (Get-NetIPInterface -InterfaceAlias $AdapterName -AddressFamily IPv4 -ErrorAction SilentlyContinue)) {
  if ((Get-Date) -gt $deadline) {
    $a = Get-NetAdapter -Name $AdapterName -IncludeHidden -ErrorAction SilentlyContinue
    throw "the '$AdapterName' adapter has no IPv4 interface after 30 s (status: $(if ($a) { $a.Status } else { 'missing' }))"
  }
  Start-Sleep -Milliseconds 500
}

Set-NetIPInterface -InterfaceAlias $AdapterName -AddressFamily IPv4 -Dhcp Enabled
Get-NetIPAddress -InterfaceAlias $AdapterName -AddressFamily IPv4 -PrefixOrigin Manual -ErrorAction SilentlyContinue |
  Remove-NetIPAddress -Confirm:$false -ErrorAction SilentlyContinue
Get-NetRoute -InterfaceAlias $AdapterName -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
  Where-Object Protocol -eq 'NetMgmt' | Remove-NetRoute -Confirm:$false -ErrorAction SilentlyContinue
Set-DnsClientServerAddress -InterfaceAlias $AdapterName -ResetServerAddresses
Set-NetIPInterface -InterfaceAlias $AdapterName -AddressFamily IPv4 -InterfaceMetric 500 -ErrorAction SilentlyContinue
Set-NetIPInterface -InterfaceAlias $AdapterName -AddressFamily IPv6 -InterfaceMetric 500 -ErrorAction SilentlyContinue

$final = Get-NetAdapter -Name $AdapterName -ErrorAction Stop
if ($final.InterfaceType -ne 6) {
  throw "adapter '$AdapterName' reported InterfaceType=$($final.InterfaceType), expected 6 (IF_TYPE_ETHERNET_CSMACD)"
}
Get-NetAdapter -Name $AdapterName | Select-Object Name, InterfaceDescription, InterfaceType, Status, MacAddress, DriverFileName
