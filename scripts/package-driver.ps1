# Builds, stages and signs the register-proxy driver package. Needs no
# elevation and changes no trust settings: the signing certificate only lands
# in the personal store, non-exportable. From winawdl's package-driver.ps1.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\toolchain.ps1"
. "$PSScriptRoot\driver-settings.ps1"
. "$repoRoot\installer\signing.ps1"

& "$repoRoot\driver\regproxy\build.ps1" | Out-Null
$tools = Initialize-Toolchain

$package = $DriverSettings.PackageDir
Assert-NekoPlainPath $package
if ([IO.Path]::GetFullPath($package) -ne [IO.Path]::GetFullPath((Join-Path $DriverSettings.BuildDir 'package'))) { throw "Unexpected package path: $package" }
if (Test-Path -LiteralPath $package) { Remove-Item -LiteralPath $package -Recurse -Force }
New-Item -ItemType Directory -Force $package | Out-Null
foreach ($file in $DriverSettings.PackageFiles) {
  Copy-Item (Join-Path $DriverSettings.BuildDir $file) $package
}

$now = Get-Date
$version = "0.1.$(($now - [datetime]'2026-01-01').Days).$($now.Hour * 60 + $now.Minute)"
& $tools.StampInf -f (Join-Path $package $DriverSettings.InfName) -d * -v $version | Out-Null
if ($LASTEXITCODE -ne 0) { throw "stampinf failed ($LASTEXITCODE)" }

& $tools.Inf2Cat "/driver:$package" /os:10_X64 /uselocaltime
if ($LASTEXITCODE -ne 0) { throw "Inf2Cat failed ($LASTEXITCODE)" }

$signed = @((Join-Path $package 'winawdl_regproxy.dll'), (Join-Path $package 'winawdl_regproxy.cat'))
New-NekoSignedPackage $DriverSettings.CertSubject $signed (Join-Path $package $DriverSettings.CertFile) $tools.SignTool
"Package ready in $package"
