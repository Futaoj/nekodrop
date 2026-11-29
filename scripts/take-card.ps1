#Requires -RunAsAdministrator
# Gives the Intel Wi-Fi card to the register-proxy driver, so the radio daemon
# can drive it. WINDOWS LOSES WI-FI while the card is taken: have a cable or
# USB tethering up first. give-card.ps1 hands the card back to Intel's driver.
# From winawdl's install-driver.ps1.
param([switch]$Force)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\toolchain.ps1"
. "$PSScriptRoot\driver-settings.ps1"
. "$repoRoot\installer\signing.ps1"

$package = $DriverSettings.PackageDir
$inf = Join-Path $package $DriverSettings.InfName
$certFile = Join-Path $package $DriverSettings.CertFile
if (-not (Test-Path $certFile)) { throw 'Run scripts\package-driver.ps1 first.' }
$hardwareId = Get-WifiCardHardwareId
if (-not $hardwareId) { throw 'No supported Intel Wi-Fi card found.' }
if (-not (Test-OtherNetwork) -and -not $Force) {
  throw ('No other network connection is up. Taking the card turns Wi-Fi off; ' +
         'plug in a cable or USB tethering first, or pass -Force.')
}

'Before:'
Show-WifiCardDriver

$tools = Initialize-Toolchain
$work = New-NekoSigningStage
try {
  # Old development packages may still have a live key. Trust only the
  # certificate generated and destroyed by this elevated invocation.
  foreach ($file in 'winawdl_regproxy.inf', 'winawdl_regproxy.dll', 'winawdl_regproxy.cat') {
    $src = Join-Path $package $file
    Assert-NekoPlainPath $src
    Copy-Item -LiteralPath $src -Destination $work
  }
  $signed = @((Join-Path $work 'winawdl_regproxy.dll'), (Join-Path $work 'winawdl_regproxy.cat'))
  New-NekoSignedPackage $DriverSettings.CertSubject $signed (Join-Path $work 'public.cer') $tools.SignTool -Trust
  $inf = Join-Path $work $DriverSettings.InfName
  pnputil /add-driver $inf
  if ($LASTEXITCODE -ne 0) { throw "pnputil could not add the package ($LASTEXITCODE)" }
  & $tools.DevCon update $inf $hardwareId
  $devconExit = $LASTEXITCODE
} finally { Remove-NekoSigningStage $work }

'After:'
Show-WifiCardDriver
if ($devconExit -eq 1) { 'devcon reports that a reboot is needed.' }
if ($devconExit -gt 1) { throw "devcon could not bind the driver ($devconExit)" }
