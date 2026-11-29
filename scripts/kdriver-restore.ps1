#Requires -RunAsAdministrator
# Gives the AX201 back to Intel's driver and removes the nekodrop kernel
# driver package. Safe to run more than once.
$ErrorActionPreference = 'Continue'
$signing = Join-Path $PSScriptRoot 'signing.ps1'
if (-not (Test-Path -LiteralPath $signing)) { $signing = Join-Path (Split-Path $PSScriptRoot -Parent) 'installer\signing.ps1' }
. $signing
$state = Join-Path $env:ProgramData 'nekodrop'
$issuer = Get-Content -LiteralPath (Join-Path $state 'kdriver-signing-thumbprint.txt') -ErrorAction SilentlyContinue
function Remove-KernelSigningTrust {
  $subject = 'CN=nekodrop driver (signed on this PC)'
  if ($issuer -match '^[a-f0-9]{40}$') { Remove-NekoTrust $subject $issuer; return }
  # Old packages shared a subject with the UMDF package. Keep its public
  # trust if still installed, but dispose any stale private keys.
  if ((pnputil /enum-drivers | Out-String) -match 'winawdl_regproxy\.inf|mt7925_bringup\.inf|nekodrop_mt7925_sar\.inf') {
    Remove-NekoSigningKeys $subject
  } else { Remove-NekoTrust $subject }
}
$dev = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match 'PCI\\VEN_8086&DEV_(43F0|A0F0|02F0|06F0|34F0|3DF0|4DF0)' } |
       Select-Object -First 1
if (-not $dev) { Remove-KernelSigningTrust; 'No Intel AX201-family card found.'; return }
$vendor = Get-Content (Join-Path $state 'vendor-inf.txt') -ErrorAction SilentlyContinue
if ($vendor -match '^oem[0-9]+\.inf$') { $vendor = Join-Path "$env:windir\INF" $vendor }
if ($vendor -and ([IO.Path]::GetDirectoryName($vendor) -ne "$env:windir\INF" -or
    [IO.Path]::GetFileName($vendor) -notmatch '^oem[0-9]+\.inf$' -or -not (Test-Path -LiteralPath $vendor -PathType Leaf))) {
  $vendor = $null
}
if (-not $vendor) {
  # Intel's package in the driver store: provider Intel, class Net, Netwtw*.
  $store = [xml](pnputil /enum-drivers /format xml | Out-String)
  $vendor = $store.PnpUtil.Driver | Where-Object { $_.ProviderName -match 'Intel' -and $_.ClassName -eq 'Net' } |
            Sort-Object DriverVersion -Descending | Select-Object -First 1 -ExpandProperty DriverName
  if ($vendor) { $vendor = Join-Path $env:windir "INF\$vendor" }
}
if (-not $vendor) { 'Intel''s driver package was not found; reinstall it from Intel or Windows Update.'; return }
"giving the card back to $vendor"
Add-Type -Namespace Neko -Name NewDev -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("newdev.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern bool UpdateDriverForPlugAndPlayDevicesW(System.IntPtr hwnd, string hardwareId, string infPath, uint flags, out bool reboot);
'@
$hwid = ($dev.InstanceId -split '&SUBSYS')[0]
$reboot = $false
if (-not [Neko.NewDev]::UpdateDriverForPlugAndPlayDevicesW([IntPtr]::Zero, $hwid, $vendor, 1, [ref]$reboot)) {
  throw "binding Intel's driver failed: $([ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error()).Message)"
}
$store = [xml](pnputil /enum-drivers /format xml | Out-String)
$store.PnpUtil.Driver | Where-Object { $_.OriginalName -eq 'nekodrop-wlan.inf' } |
  ForEach-Object { pnputil /delete-driver $_.DriverName /force | Out-Null; "removed $($_.DriverName)" }
Remove-KernelSigningTrust
Start-Sleep 3
$now = Get-PnpDevice -InstanceId $dev.InstanceId
"device now: $($now.FriendlyName), status $($now.Status)$(if ($reboot) { ' (reboot requested)' })"
