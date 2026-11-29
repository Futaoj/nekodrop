# SPDX-License-Identifier: GPL-2.0-only
# Shared by the installer, recovery tools and development driver packages.
function Assert-NekoPlainPath([string]$Path) {
  $full = [IO.Path]::GetFullPath($Path)
  while ($full) {
    try { $item = Get-Item -LiteralPath $full -Force -ErrorAction Stop }
    catch [Management.Automation.ItemNotFoundException] { $item = $null }
    if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
      throw "Refusing reparse point: $full"
    }
    $full = [IO.Path]::GetDirectoryName($full)
  }
}

function Initialize-NekoPrivateDirectory([string]$Path) {
  $acl = New-Object Security.AccessControl.DirectorySecurity
  $acl.SetAccessRuleProtection($true, $false)
  $admin = [Security.Principal.SecurityIdentifier]'S-1-5-32-544'
  $acl.SetOwner($admin)
  foreach ($sid in $admin, ([Security.Principal.SecurityIdentifier]'S-1-5-18')) {
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid, 'FullControl',
      'ContainerInherit,ObjectInherit', 'None', 'Allow'))
  }
  $dir = [IO.DirectoryInfo]$Path
  Assert-NekoPlainPath $dir.FullName
  if ($PSVersionTable.PSEdition -eq 'Core') { [IO.FileSystemAclExtensions]::Create($dir, $acl) }
  else { $dir.Create($acl) }
  $current = Get-Acl -LiteralPath $dir.FullName -ErrorAction Stop
  $owner = $current.GetOwner([Security.Principal.SecurityIdentifier]).Value
  $self = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
  if ($owner -notin 'S-1-5-18', 'S-1-5-32-544', $self) { throw "Untrusted owner of $($dir.FullName)" }
  Set-Acl -LiteralPath $dir.FullName -AclObject $acl -ErrorAction Stop
}

function New-NekoSigningStage {
  $root = Join-Path $env:ProgramData 'nekodrop'
  $stage = Join-Path $root 'stage'
  $dir = [IO.DirectoryInfo](Join-Path $stage ([guid]::NewGuid().ToString('N')))
  foreach ($path in $root, $stage, $dir.FullName) { Initialize-NekoPrivateDirectory $path }
  return $dir.FullName
}

function Remove-NekoSigningKeys([string]$Subject, [switch]$CurrentUserOnly) {
  $stores = @('Cert:\CurrentUser\My')
  if (-not $CurrentUserOnly) { $stores += 'Cert:\LocalMachine\My' }
  foreach ($store in $stores) {
    foreach ($entry in @(Get-ChildItem -LiteralPath $store | Where-Object { $_.Subject -eq $Subject -and $_.HasPrivateKey })) {
      Remove-Item -LiteralPath (Join-Path $store $entry.Thumbprint) -DeleteKey -ErrorAction Stop
    }
  }
}

function Remove-NekoTrust([string]$Subject, [string]$Thumbprint = '') {
  Remove-NekoSigningKeys $Subject
  foreach ($store in 'Root', 'TrustedPublisher') {
    Get-ChildItem -LiteralPath "Cert:\LocalMachine\$store" |
      Where-Object { $_.Subject -eq $Subject -and (!$Thumbprint -or $_.Thumbprint -eq $Thumbprint) } |
      Remove-Item -ErrorAction Stop
  }
}

function New-NekoSignedPackage([string]$Subject, [string[]]$Files, [string]$PublicCert, [string]$SignTool,
                               [switch]$Trust) {
  Remove-NekoSigningKeys $Subject -CurrentUserOnly:(-not $Trust)
  $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Subject -CertStoreLocation 'Cert:\CurrentUser\My' `
    -KeyExportPolicy NonExportable -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(10)
  $thumb = $cert.Thumbprint
  try {
    Export-Certificate -Cert $cert -FilePath $PublicCert -Force -ErrorAction Stop | Out-Null
    foreach ($file in $Files) {
      if ($SignTool) {
        & $SignTool sign /q /fd SHA256 /s My /sha1 $thumb $file | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Signing $file failed ($LASTEXITCODE)" }
      } else {
        $r = Set-AuthenticodeSignature -LiteralPath $file -Certificate $cert -HashAlgorithm SHA256
        # The freshly issued certificate is still untrusted here.
        if ($r.SignerCertificate.Thumbprint -ne $thumb) { throw "Signing $file failed: $($r.StatusMessage)" }
      }
    }
  } finally {
    $cert.Dispose()
    Remove-Item -LiteralPath "Cert:\CurrentUser\My\$thumb" -DeleteKey -ErrorAction Stop
  }
  if (-not $Trust) { return }

  try {
    foreach ($store in 'Root', 'TrustedPublisher') {
      $imported = Import-Certificate -FilePath $PublicCert -CertStoreLocation "Cert:\LocalMachine\$store" -ErrorAction Stop
      if ($imported.Thumbprint -ne $thumb) { throw "Unexpected certificate in $store" }
    }
    foreach ($file in $Files) {
      $sig = Get-AuthenticodeSignature -LiteralPath $file
      if ($sig.Status -eq 'Valid' -and $sig.SignerCertificate.Thumbprint -eq $thumb) { continue }
      # Some Windows builds do not decode catalog or MSIX signatures through
      # the PowerShell SIP. SignTool validates the package and reports its chain.
      if ($SignTool) {
        $verification = (& $SignTool verify /pa /v $file | Out-String)
        if ($LASTEXITCODE -eq 0 -and $verification -match [regex]::Escape($thumb)) {
          if ($sig.SignerCertificate -and $sig.SignerCertificate.Thumbprint -eq $thumb) { continue }
          if ((Get-NekoPackageSigner $file) -eq $thumb) { continue }
        }
      }
      throw "Signature or publisher mismatch: $file"
    }
  } catch {
    foreach ($store in 'Root', 'TrustedPublisher') {
      $path = "Cert:\LocalMachine\$store\$thumb"
      if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -ErrorAction Stop }
    }
    throw
  }
}

function Get-NekoPackageSigner([string]$Path) {
  Add-Type -AssemblyName System.Security
  if ([IO.Path]::GetExtension($Path) -eq '.cat') { $content = [IO.File]::ReadAllBytes($Path) }
  elseif ([IO.Path]::GetExtension($Path) -eq '.msix') {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
      $entry = $zip.GetEntry('AppxSignature.p7x')
      if (!$entry -or $entry.Length -lt 5 -or $entry.Length -gt 4MB) { return '' }
      $reader = [IO.BinaryReader]::new($entry.Open())
      try {
        if ($reader.ReadUInt32() -ne 0x58434b50) { return '' } # PKCX
        $content = $reader.ReadBytes([int]$entry.Length - 4)
      } finally { $reader.Dispose() }
    } finally { $zip.Dispose() }
  } else { return '' }
  $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
  $cms.Decode($content)
  if ($cms.SignerInfos.Count -eq 1) { return $cms.SignerInfos[0].Certificate.Thumbprint }
  return ''
}

function Remove-NekoSigningStage([string]$Path) {
  $root = [IO.Path]::GetFullPath((Join-Path $env:ProgramData 'nekodrop\stage'))
  $dir = [IO.DirectoryInfo]$Path
  if ($dir.Parent.FullName -ne $root -or $dir.Name -notmatch '^[a-fA-F0-9]{32}$') { throw "Unexpected staging path: $Path" }
  Assert-NekoPlainPath $dir.FullName
  Remove-Item -LiteralPath $dir.FullName -Recurse -Force -ErrorAction Stop
}
