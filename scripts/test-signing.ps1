# SPDX-License-Identifier: GPL-2.0-only
# Offline tests of signing and cleanup order. Every certificate operation is a fixture.
$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'installer\signing.ps1')

function Test-Signing([string]$Failure) {
  $events = [Collections.Generic.List[string]]::new()
  $fixture = [pscustomobject]@{ Thumbprint = '123456' }
  $fixture | Add-Member ScriptMethod Dispose { }
  function Remove-NekoSigningKeys { $events.Add('sweep') }
  function New-SelfSignedCertificate { $events.Add('issue'); return $fixture }
  function Export-Certificate { $events.Add('export') }
  function Set-AuthenticodeSignature {
    $events.Add('sign')
    if ($Failure -eq 'sign') { throw 'simulated signing failure' }
    [pscustomobject]@{ SignerCertificate = $fixture }
  }
  function Import-Certificate { $events.Add('import'); return $fixture }
  function Get-AuthenticodeSignature {
    $events.Add('verify')
    $signer = if ($Failure -eq 'publisher') { [pscustomobject]@{ Thumbprint = '000000' } } else { $fixture }
    [pscustomobject]@{ Status = 'Valid'; SignerCertificate = $signer }
  }
  function Test-Path { return $true }
  function Remove-Item([string]$LiteralPath, [switch]$DeleteKey) {
    if ($DeleteKey) {
      $events.Add('erase')
      if ($Failure -eq 'erase') { throw 'simulated key deletion failure' }
    } else { $events.Add('untrust') }
  }
  $completed = $false
  try {
    New-NekoSignedPackage 'CN=offline test' @('sample.dll','sample.cat') public.cer $null -Trust
    $completed = $true
  } catch { if (!$Failure) { throw } }
  $expected = switch ($Failure) {
    'sign' { 'sweep,issue,export,sign,erase' }
    'erase' { 'sweep,issue,export,sign,sign,erase' }
    'publisher' { 'sweep,issue,export,sign,sign,erase,import,import,verify,untrust,untrust' }
    default { 'sweep,issue,export,sign,sign,erase,import,import,verify,verify' }
  }
  if ($completed -ne (!$Failure) -or ($events -join ',') -ne $expected) {
    throw "Unexpected signing sequence ($Failure): $($events -join ',')"
  }
}
foreach ($failure in '', 'sign', 'erase', 'publisher') { Test-Signing $failure }
'Signing lifecycle: success, signing failure, private key removal failure and publisher mismatch passed.'
