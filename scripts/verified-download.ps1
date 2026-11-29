# Validate downloads both on first fetch and when using an offline cache.
function Get-File([string]$url, [string]$out, [string]$sha256, [switch]$Offline) {
  if ($sha256 -notmatch '^[0-9A-Fa-f]{64}$') { throw "Missing or malformed SHA-256 for $out" }
  if (Test-Path -LiteralPath $out) {
    if ((Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -ne $sha256) { throw "Cached file failed SHA-256 verification: $out" }
    return
  }
  if ($Offline) { throw "Missing verified offline dependency: $out" }
  if (([uri]$url).Scheme -ne 'https') { throw "HTTPS required for $out" }
  $tmp = "$out.$([guid]::NewGuid()).part"
  try {
    Invoke-WebRequest $url -OutFile $tmp -UseBasicParsing
    if ((Get-FileHash -LiteralPath $tmp -Algorithm SHA256).Hash -ne $sha256) { throw "Download failed SHA-256 verification: $out" }
    try { [IO.File]::Move($tmp, $out) }
    catch [IO.IOException] {
      if (-not (Test-Path -LiteralPath $out) -or (Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash -ne $sha256) { throw }
    }
  } finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force } }
}

function Get-InstallerDownloads([string]$dir, [switch]$Offline) {
  New-Item -ItemType Directory -Force $dir | Out-Null
  $py = Join-Path $dir 'python-3.12.8-embed-amd64.zip'
  if (-not $Offline -or (Test-Path -LiteralPath $py)) {
    Get-File 'https://www.python.org/ftp/python/3.12.8/python-3.12.8-embed-amd64.zip' $py '8D3F33BE9EB810F23C102F08475AF2854E50484B8E4E06275E937BE61CE3D2FB' -Offline:$Offline
  }
  $tap = Join-Path $dir 'tap-windows-9.24.7-I601.exe'
  if ($Offline -and -not (Test-Path -LiteralPath $tap)) { return }
  Get-File 'https://build.openvpn.net/downloads/releases/tap-windows-9.24.7-I601-Win10.exe' $tap '1C44E77AB148DDFB174DE8041100EFC38C4F23500183FAFF88F9BADAC5782E3C' -Offline:$Offline
  $signature = Get-AuthenticodeSignature -LiteralPath $tap
  if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne 'AFDD2F4F9ACEE2AEB2E64B3F0439340436C556C9') {
    throw "TAP-Windows signer verification failed: $($signature.Status)"
  }
}
