#Requires -RunAsAdministrator
# Installs the nekodrop kernel driver (build\kdriver\package) on this PC and
# moves the AX201 to it. Needs test signing (bcdedit /set testsigning on, then
# a reboot), which this script checks but never changes.
#   1. remembers which INF the card uses now (Intel's), for kdriver-restore.ps1
#   2. signs the package with a certificate made here, trusts it, deletes its key
#   3. adds the package to the driver store and binds it to the card
# Log: %ProgramData%\nekodrop\kdriver-install.log. Undo: kdriver-restore.ps1.
# The package: beside this script when installed, else the build output.
param([string]$Package = $(if (Test-Path (Join-Path $PSScriptRoot 'nekodrop-wlan.inf')) { $PSScriptRoot }
                          else { Join-Path (Split-Path $PSScriptRoot -Parent) 'build\kdriver\package' }))
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$signing = Join-Path $PSScriptRoot 'signing.ps1'
if (-not (Test-Path -LiteralPath $signing)) { $signing = Join-Path $repo 'installer\signing.ps1' }
. $signing
$work = New-NekoSigningStage
$state = Join-Path $env:ProgramData 'nekodrop'
New-Item -ItemType Directory -Force $state | Out-Null
Start-Transcript (Join-Path $state 'kdriver-install.log') -Force | Out-Null
try {
  $boot = bcdedit /enum '{current}' | Out-String
  if ($boot -notmatch 'testsigning\s+Yes') {
    throw "Test signing is off. Run 'bcdedit /set testsigning on' as administrator, reboot, then run this again."
  }
  $dev = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match 'PCI\\VEN_8086&DEV_(43F0|A0F0|02F0|06F0|34F0|3DF0|4DF0)' } |
         Select-Object -First 1
  if (-not $dev) { throw 'No Intel AX201-family card found.' }
  $inf = (Get-PnpDeviceProperty -InstanceId $dev.InstanceId -KeyName DEVPKEY_Device_DriverInfPath).Data
  "card $($dev.InstanceId), driver INF now: $inf"
  $provider = (Get-PnpDeviceProperty -InstanceId $dev.InstanceId -KeyName DEVPKEY_Device_DriverProvider).Data
  if ($inf -match '^oem[0-9]+\.inf$' -and $provider -match 'Intel') {
    Set-Content (Join-Path $state 'vendor-inf.txt') (Join-Path "$env:windir\INF" $inf)
  }

  $files = @('nekodrop-wlan.sys', 'nekodrop-wlan.cat')
  foreach ($file in $files + 'nekodrop-wlan.inf') {
    $sourceFile = Join-Path $Package $file
    Assert-NekoPlainPath $sourceFile
    Copy-Item -LiteralPath $sourceFile -Destination $work
  }
  $signFiles = @($files | ForEach-Object { Join-Path $work $_ })
  $tool = Join-Path $repo 'shell\signtool.exe'
  if (-not (Test-Path -LiteralPath $tool)) { $tool = $null }
  New-NekoSignedPackage 'CN=nekodrop driver (signed on this PC)' $signFiles (Join-Path $work 'public.cer') $tool -Trust
  $issued = [Security.Cryptography.X509Certificates.X509Certificate2]::new((Join-Path $work 'public.cer'))
  try { Set-Content -LiteralPath (Join-Path $state 'kdriver-signing-thumbprint.txt') $issued.Thumbprint }
  finally { $issued.Dispose() }
  'signed'

  pnputil /add-driver (Join-Path $work 'nekodrop-wlan.inf') | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "pnputil could not add the package ($LASTEXITCODE)" }

  # Intel's driver ranks higher: bind ours the way devcon update does.
  Add-Type -Namespace Neko -Name NewDev -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("newdev.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
public static extern bool UpdateDriverForPlugAndPlayDevicesW(System.IntPtr hwnd, string hardwareId, string infPath, uint flags, out bool reboot);
'@
  $hwid = ($dev.InstanceId -split '&SUBSYS')[0]
  $reboot = $false
  if (-not [Neko.NewDev]::UpdateDriverForPlugAndPlayDevicesW([IntPtr]::Zero, $hwid, (Join-Path $work 'nekodrop-wlan.inf'), 1, [ref]$reboot)) {
    throw "binding failed: $([ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error()).Message)"
  }
  Start-Sleep 5
  $now = Get-PnpDevice -InstanceId $dev.InstanceId
  "device now: $($now.FriendlyName), status $($now.Status), problem $($now.Problem)$(if ($reboot) { ' (reboot requested)' })"
  Get-NetAdapter | Where-Object InterfaceDescription -match 'nekodrop' | Format-Table Name, InterfaceDescription, Status, MacAddress
  'Open Windows Wi-Fi settings: the nekodrop adapter should list networks.'
} catch {
  $_ | Out-String
  Write-Warning 'scripts\kdriver-restore.ps1 gives the card back to Intel.'
  throw
} finally {
  Remove-NekoSigningStage $work
  Stop-Transcript | Out-Null
}
