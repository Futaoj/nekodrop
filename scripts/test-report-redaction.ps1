# Exercise the standalone report's privacy filters without reading the machine's logs.
$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path $PSScriptRoot -Parent) 'installer\report.ps1'
$errors = $null
$tree = [Management.Automation.Language.Parser]::ParseFile($src, [ref]$null, [ref]$errors)
if ($errors) { throw $errors[0] }
foreach ($name in 'Add-SavedSsids', 'Redact') {
  $func = $tree.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name }, $true)
  . ([scriptblock]::Create($func.Extent.Text))
}
$root = Join-Path ([IO.Path]::GetTempPath()) ("nekodrop-report-test-" + [guid]::NewGuid())
$backup = Join-Path $root 'wlan-backup'
$machine = $env:COMPUTERNAME
try {
  [void][IO.Directory]::CreateDirectory($backup)
  $env:COMPUTERNAME = 'Desk-21'
  $UserName = 'Bao'
  $short = [string][char]0x7f51 + [char]0x7edc
  [IO.File]::WriteAllText((Join-Path $backup 'profile.xml'), "<WLANProfile><SSIDConfig><SSID><name>$short</name><hex>4E657446697874757265</hex></SSID></SSIDConfig></WLANProfile>")
  [IO.File]::WriteAllText((Join-Path $root 'service.json'), '{"recent":[{"ssid":"FixtureNetwork"}]}')
  $ssids = New-Object 'System.Collections.Generic.List[string]'
  Add-SavedSsids $root $ssids
  $ssidList = $ssids
  $macMap = @{}
  $ipMap = @{}
  foreach ($secret in $short, 'FixtureNetwork', 'NetFixture', 'BAO', 'desk-21', 'fe80::1', '+86 138 1234 5678', '+1 (415) 555-0102') {
    if ((Redact "before [$secret] after").Contains($secret)) { throw 'A fixture identifier was visible after redaction' }
  }
  foreach ($line in '{"name":"case\"private"}', '{"files":["private].jpg","private2"]}', '{"urls":["https://private"]}', '{"sender":"private user"}') {
    if ((Redact $line).Contains('private user') -or (Redact $line).Contains('case') -or (Redact $line) -match 'jpg|https|private2') { throw 'A structured field was visible' }
  }
  if ((Redact 'baozi in xDesk-21x') -ne 'baozi in xDesk-21x') { throw 'Partial names must be preserved' }
  'Report privacy fixtures passed'
} finally {
  $env:COMPUTERNAME = $machine
  if ((Split-Path $root -Parent) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and (Split-Path $root -Leaf) -match '^nekodrop-report-test-[0-9a-f-]{36}$') {
    Remove-Item -LiteralPath $root -Recurse -Force
  }
}
