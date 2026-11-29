# Exercise cache validation without making a network request.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\verified-download.ps1"
$file = [IO.Path]::GetTempFileName()
try {
  [IO.File]::WriteAllText($file, 'offline fixture')
  $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
  Get-File 'https://example.invalid/fixture' $file $hash -Offline
  foreach ($bad in '', 'bad', ('0' * 64)) {
    $rejected = $false
    try { Get-File 'https://example.invalid/fixture' $file $bad -Offline } catch { $rejected = $true }
    if (-not $rejected) { throw 'An invalid or incorrect digest was accepted' }
  }
  $rejected = $false
  try { Get-File 'https://example.invalid/fixture' "$file.missing" $hash -Offline } catch { $rejected = $true }
  if (-not $rejected) { throw 'Missing offline dependency was accepted' }
  'Download integrity fixtures passed'
} finally { Remove-Item -LiteralPath $file -Force }
