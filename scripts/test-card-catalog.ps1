# SPDX-License-Identifier: GPL-2.0-only
# Compare the service's active profiles with each standalone detector and driver.
# Offline after building the service. Does not enumerate devices or require elevation.
param([string]$ServiceExe = "$PSScriptRoot\..\build\stage\NekoDropService.exe")
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$json = & $ServiceExe --dump-catalog
if ($LASTEXITCODE -ne 0) { throw "Service catalog command failed: $LASTEXITCODE" }
$profiles = ConvertFrom-Json ($json -join "`n")
if (-not $profiles.Count) { throw 'The service returned an empty catalog' }

function Compare-Catalog($Name, [string[]]$Expected, [string[]]$Actual) {
  $diff = @(Compare-Object ($Expected | Sort-Object) ($Actual | Sort-Object))
  if ($diff.Count) {
    throw "$Name differs from the service catalog (<= service, => $Name):`n$($diff | Format-Table -AutoSize | Out-String)"
  }
}

function Read-InfIds($Path) {
  $inf = Get-Content -Raw -LiteralPath (Join-Path $repo $Path)
  foreach ($m in [regex]::Matches($inf, '(?im)^\s*%[^%\r\n]+%\s*=\s*[^,\r\n]+,\s*(PCI\\VEN_[\dA-F]{4}&DEV_[\dA-F]{4}(?:&[A-Z\d_]+)*)\s*(?:;[^\r\n]*)?$')) {
    $m.Groups[1].Value
  }
}

$ids = @($profiles.HardwareId)
if (@($ids | Sort-Object -Unique).Count -ne $ids.Count) { throw 'Duplicate hardware ID in the service catalog' }
$modes = @($profiles | ForEach-Object { "$($_.HardwareId) concurrent=$($_.SupportsConcurrentWifi)" })
foreach ($name in 'install', 'report') {
  $rows = @(& (Join-Path $repo "installer\$name.ps1") -DumpCatalog)
  Compare-Catalog $name $modes @($rows | ForEach-Object { "$($_.HardwareId) concurrent=$($_.SupportsConcurrentWifi)" })
}
$restore = @(& (Join-Path $repo 'installer\restore.ps1') -DumpCatalog)
Compare-Catalog 'restore' $ids $restore.HardwareId

$header = Get-Content -Raw -LiteralPath (Join-Path $repo 'iwxradio\src\cards.h')
$list = [regex]::Match($header, '\bkDeviceIds\[\]\s*=\s*\{([^}]+)\}')
$radio = @([regex]::Matches($list.Groups[1].Value, '(?i)0x([0-9a-f]{4})\b') | ForEach-Object { $_.Groups[1].Value })
Compare-Catalog 'iwxradio' @($profiles | Where-Object VendorId -eq '8086' | ForEach-Object DeviceId) $radio

$generic = @($ids | Where-Object { $_ -notmatch '&SUBSYS_' })
$scoped = @($ids | Where-Object { $_ -match '&SUBSYS_' })
Compare-Catalog 'register-proxy INF' $generic @(Read-InfIds 'driver\regproxy\winawdl_regproxy.inf')
Compare-Catalog 'MT7925 board INF' $scoped @(Read-InfIds 'mt7925\driver\mt7925_bringup.inf')
Compare-Catalog 'MT7925 fast INF' $scoped @(Read-InfIds 'driver\mt7925-fast\nekodrop_mt7925_sar.inf')
Write-Output "Card catalog parity passed ($($ids.Count) service profiles, install/report modes, restore, Intel table and all three shipped driver INFs)."
