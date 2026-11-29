# Builds driver\vnic\nekodrop_vnic.sys (KMDF 1.31, NetAdapterCx 2.0, Release x64,
# /W4 /WX), validates nekodrop_vnic.inf with InfVerif /w, generates nekodrop_vnic.cat
# via Inf2Cat, and optionally test-signs or packages a WHQL / Attestation .cab.
param(
  [switch]$TestSign,
  [switch]$WhqlCab,
  [string]$CertSubject = 'CN=nekodrop driver (signed on this PC)',
  [string]$Version = '',
  [string]$WdkRoot = '',
  [switch]$BuildSelfTest
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\..\scripts\toolchain.ps1"

$repo = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$tools = Initialize-Toolchain
$kit = 'C:\Program Files (x86)\Windows Kits\10'

# Locate WDK headers/libs/tools: explicit -WdkRoot, env NEKODROP_WDK_ROOT,
# installed WDK, or repo third_party\wdk-nuget\wdk\c.
$wdkCandidates = @()
if ($WdkRoot) { $wdkCandidates += $WdkRoot }
if ($env:NEKODROP_WDK_ROOT) { $wdkCandidates += $env:NEKODROP_WDK_ROOT }
$wdkCandidates += @(
  $kit,
  (Join-Path $repo 'third_party\wdk-nuget\wdk\c')
)
$wdk = $null
foreach ($cand in $wdkCandidates) {
  if ($cand -and (Test-Path "$cand\Include\wdf\kmdf\1.31")) {
    $wdk = $cand
    break
  }
}
if (-not $wdk) {
  throw "WDK (KMDF 1.31 + NetAdapterCx 2.0) not found. Install WDK, run scripts\fetch-deps.ps1, or pass -WdkRoot."
}

$ver = Get-ChildItem "$wdk\Include" -Directory |
       Where-Object { Test-Path "$($_.FullName)\km\netcx\kmdf\adapter\2.1\netadaptercx.h" } |
       Sort-Object Name | Select-Object -Last 1 -ExpandProperty Name
if (-not $ver) {
  throw "NetAdapterCx 2.1 headers not found under $wdk\Include"
}

$kitVer = Get-ChildItem "$kit\Include" -Directory |
          Where-Object { Test-Path "$($_.FullName)\shared\netcx\shared\1.0\net\virtualaddress.h" } |
          Sort-Object Name | Select-Object -Last 1 -ExpandProperty Name
if (-not $kitVer) { $kitVer = $ver }

$wdkBinVer = Get-ChildItem "$wdk\bin" -Directory -ErrorAction SilentlyContinue |
             Where-Object { $_.Name -like '10.*' -and (Test-Path "$($_.FullName)\x64\stampinf.exe") } |
             Sort-Object Name | Select-Object -Last 1 -ExpandProperty Name
$wdkToolsDir = Get-ChildItem "$wdk\Tools" -Directory -ErrorAction SilentlyContinue |
               Where-Object { Test-Path "$($_.FullName)\x64\infverif.exe" } |
               Sort-Object Name | Select-Object -Last 1

$infVerif = if ($wdkToolsDir) { Join-Path $wdkToolsDir.FullName 'x64\infverif.exe' } else { $tools.InfVerif }
$inf2Cat  = if ($wdkBinVer)   { Join-Path $wdk "bin\$wdkBinVer\x86\Inf2Cat.exe" } else { $tools.Inf2Cat }
$stampInf = if ($wdkBinVer)   { Join-Path $wdk "bin\$wdkBinVer\x64\stampinf.exe" } else { $tools.StampInf }

$msvc = Split-Path (Split-Path (Split-Path (Split-Path $tools.Cl)))
$link = Join-Path (Split-Path $tools.Cl) 'link.exe'

$inc = @(
  (Join-Path $wdk "Include\$ver\km"),
  (Join-Path $wdk "Include\$ver\km\crt"),
  (Join-Path $wdk "Include\$ver\shared"),
  (Join-Path $kit "Include\$kitVer\shared"),
  (Join-Path $kit "Include\$kitVer\shared\netcx\shared\1.0"),
  (Join-Path $wdk 'Include\wdf\kmdf\1.31'),
  (Join-Path $wdk "Include\$ver\km\netcx\kmdf\adapter\2.1"),
  (Join-Path $msvc 'include')
)
$lib = @(
  (Join-Path $wdk "Lib\$ver\km\x64"),
  (Join-Path $wdk 'Lib\wdf\kmdf\x64\1.31'),
  (Join-Path $wdk "Lib\$ver\km\x64\netcx\kmdf\adapter\2.1"),
  (Join-Path $msvc 'lib\x64')
)

$savedInclude = $env:INCLUDE
$savedLib = $env:LIB

$out = Join-Path $PSScriptRoot 'build'
$pkg = Join-Path $out 'package'
New-Item -ItemType Directory -Force $out | Out-Null
if (Test-Path $pkg) { Remove-Item $pkg -Recurse -Force }
New-Item -ItemType Directory -Force $pkg | Out-Null

try {
  $env:INCLUDE = $inc -join ';'
  $env:LIB = $lib -join ';'

  $defs = @(
    '/D_AMD64_', '/D_WIN64', '/DAMD64',
    '/DNTDDI_VERSION=0x0A000010', '/D_WIN32_WINNT=0x0A00',
    '/DKMDF_VERSION_MAJOR=1', '/DKMDF_VERSION_MINOR=31',
    '/DNET_ADAPTER_CX_2_1',
    '/DNETADAPTER_VERSION_MAJOR=2', '/DNETADAPTER_VERSION_MINOR=1',
    '/DNET_VERSION_MAJOR=2', '/DNET_VERSION_MINOR=1',
    '/DPOOL_NX_OPTIN=1', '/DPOOL_ZERO_DOWN_LEVEL_SUPPORT'
  )

  # Compile Release x64 with /W4 /WX, /GS, Control Flow Guard (/guard:cf), /Zi.
  # C4324 is struct padding inside WDK headers (wdfrequest.h).
  & $tools.Cl /nologo /TC /c /kernel /GS /guard:cf /Gy /Zp8 /W4 /WX /wd4324 /O2 /Zi /utf-8 `
      @defs "/Fd$out\nekodrop_vnic.pdb" "/Fo$out\vnic.obj" "$PSScriptRoot\vnic.c"
  if ($LASTEXITCODE -ne 0) { throw "vnic.c failed to compile ($LASTEXITCODE)" }

  & $link /nologo /DRIVER /SUBSYSTEM:NATIVE,10.00 /ENTRY:FxDriverEntry /NODEFAULTLIB `
      /INTEGRITYCHECK /GUARD:CF /OPT:REF /OPT:ICF /INCREMENTAL:NO /DEBUG `
      "/PDB:$out\nekodrop_vnic.pdb" '/PDBALTPATH:%_PDB%' `
      "/OUT:$out\nekodrop_vnic.sys" "$out\vnic.obj" `
      ntoskrnl.lib hal.lib wmilib.lib BufferOverflowFastFailK.lib `
      wdfldr.lib wdfdriverentry.lib netadaptercxstub.lib ndis.lib wdmsec.lib
  if ($LASTEXITCODE -ne 0) { throw "nekodrop_vnic.sys failed to link ($LASTEXITCODE)" }
} finally {
  $env:INCLUDE = $savedInclude
  $env:LIB = $savedLib
}

Copy-Item "$out\nekodrop_vnic.sys", "$PSScriptRoot\nekodrop_vnic.inf" $pkg -Force

if (-not $Version) {
  $now = Get-Date
  $Version = "1.0.$(($now - [datetime]'2026-01-01').Days).$($now.Hour * 60 + $now.Minute)"
}
& $stampInf -f "$pkg\nekodrop_vnic.inf" -d * -a amd64 -v $Version | Out-Host
if ($LASTEXITCODE -ne 0) { throw "stampinf failed ($LASTEXITCODE)" }

& $infVerif /w "$pkg\nekodrop_vnic.inf" | Out-Host
if ($LASTEXITCODE -ne 0) { throw "InfVerif /w failed ($LASTEXITCODE)" }

& $inf2Cat "/driver:$pkg" /os:10_X64 /uselocaltime | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Inf2Cat failed ($LASTEXITCODE)" }

if ($TestSign) {
  $cert = Get-ChildItem Cert:\CurrentUser\My |
          Where-Object { $_.Subject -eq $CertSubject -and $_.HasPrivateKey } |
          Sort-Object NotAfter | Select-Object -Last 1
  if (-not $cert) {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert `
              -Subject $CertSubject `
              -CertStoreLocation Cert:\CurrentUser\My `
              -KeyExportPolicy NonExportable -HashAlgorithm SHA256 `
              -NotAfter (Get-Date).AddYears(5)
  }
  & $tools.SignTool sign /v /fd SHA256 /s My /sha1 $cert.Thumbprint `
      "$pkg\nekodrop_vnic.sys" "$pkg\nekodrop_vnic.cat" | Out-Host
  if ($LASTEXITCODE -ne 0) { throw "signtool failed ($LASTEXITCODE)" }
  Export-Certificate -Cert $cert -FilePath "$pkg\nekodrop-signing.cer" | Out-Null
  "Test-signed package ready in $pkg (thumbprint $($cert.Thumbprint))"
}

if ($WhqlCab) {
  $whqlDir = Join-Path $out 'whql'
  if (Test-Path $whqlDir) { Remove-Item $whqlDir -Recurse -Force }
  New-Item -ItemType Directory -Force $whqlDir | Out-Null
  Copy-Item "$pkg\nekodrop_vnic.sys", "$pkg\nekodrop_vnic.inf", "$out\nekodrop_vnic.pdb" $whqlDir -Force

  $ddfPath = Join-Path $whqlDir 'nekodrop_vnic.ddf'
  $ddf = @"
.OPTION EXPLICIT
.Set CabinetFileCountThreshold=0
.Set FolderFileCountThreshold=0
.Set FolderSizeThreshold=0
.Set MaxCabinetSize=0
.Set MaxDiskFileCount=0
.Set MaxDiskSize=0
.Set CompressionType=MSZIP
.Set Cabinet=on
.Set Compress=on
.Set CabinetNameTemplate=nekodrop_vnic_whql.cab
.Set DiskDirectoryTemplate=$whqlDir
.Set DestinationDir=nekodrop_vnic
"$whqlDir\nekodrop_vnic.inf"
"$whqlDir\nekodrop_vnic.sys"
"$whqlDir\nekodrop_vnic.pdb"
"@
  [IO.File]::WriteAllText($ddfPath, $ddf, (New-Object System.Text.ASCIIEncoding))
  Push-Location $whqlDir
  try {
    & makecab.exe /f $ddfPath | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "makecab failed ($LASTEXITCODE)" }
  } finally { Pop-Location }
  "WHQL/Attestation submission cabinet ready: $whqlDir\nekodrop_vnic_whql.cab"
}

if ($BuildSelfTest) {
  & $tools.Cl /nologo /EHsc /W4 /WX /O2 /MT /std:c++20 /utf-8 `
      /DWIN32_LEAN_AND_MEAN /DNOMINMAX /DUNICODE /D_UNICODE `
      "/I$PSScriptRoot" "/Fo$out\vnic_selftest.obj" "/Fe$out\vnic_selftest.exe" `
      "$PSScriptRoot\vnic_selftest.cpp" `
      /link advapi32.lib iphlpapi.lib ws2_32.lib
  if ($LASTEXITCODE -ne 0) { throw "vnic_selftest.cpp failed to compile ($LASTEXITCODE)" }
}

Get-ChildItem $pkg | Select-Object Name, Length
