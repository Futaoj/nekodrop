# Builds the Realtek RTL8852CE user-mode radio daemon (winawdl_radio.exe,
# backed by raph559/devourer) into build\rtlradio and runs its offline unit
# tests. Links statically against MSVC runtime (/MT) and vcpkg x64-windows-static
# so the target PC needs neither vcruntime140.dll nor libusb-1.0.dll.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\toolchain.ps1"

$repo = Split-Path $PSScriptRoot -Parent
$tools = Initialize-Toolchain
# Stage the radio and its matching register-proxy ABI together. Upstream's
# CMake uses paths relative to radio/ for both devourer and the ABI header.
$rtlStage = & python -I "$PSScriptRoot\stage-source.py" rtl
if ($LASTEXITCODE) { throw 'Preparing the pinned Realtek source failed' }
$stageRadio = Join-Path $rtlStage 'radio'
$stageProxy = Join-Path $rtlStage 'driver\regproxy'
New-Item -ItemType Directory -Force $stageProxy | Out-Null
Copy-Item "$repo\driver\regproxy\regproxy_ioctl.h" $stageProxy -Force
& python -I "$PSScriptRoot\patch-radio-rtl.py" $rtlStage
if ($LASTEXITCODE -ne 0) { throw 'RTL radio patch failed' }

$vcpkgCandidates = New-Object System.Collections.Generic.List[string]
foreach ($c in $env:VCPKG_ROOT, $env:VCPKG_INSTALLATION_ROOT, 'C:\vcpkg') {
  if ($c) { $vcpkgCandidates.Add($c) }
}
if ($tools.VsRoot) {
  $vcpkgCandidates.Add((Join-Path $tools.VsRoot 'VC\vcpkg'))
}
foreach ($pf in $env:ProgramFiles, ${env:ProgramFiles(x86)}) {
  if (-not $pf) { continue }
  foreach ($edition in 'Enterprise', 'Professional', 'Community', 'BuildTools') {
    $vcpkgCandidates.Add((Join-Path $pf "Microsoft Visual Studio\2022\$edition\VC\vcpkg"))
  }
}

$vcpkgRoot = $null
foreach ($c in $vcpkgCandidates) {
  if ((Test-Path (Join-Path $c 'vcpkg.exe')) -and (Test-Path (Join-Path $c 'scripts\buildsystems\vcpkg.cmake'))) {
    $vcpkgRoot = $c
    break
  }
}
if (-not $vcpkgRoot) {
  throw "vcpkg not found (need vcpkg.exe and scripts\buildsystems\vcpkg.cmake). Checked: $($vcpkgCandidates -join ', ')"
}
$env:VCPKG_ROOT = $vcpkgRoot

$build = Join-Path $repo 'build\rtlradio'
$objects = Join-Path $build 'cmake-pinned'
& $tools.CMake -S $stageRadio -B $objects -G Ninja `
  "-DCMAKE_MAKE_PROGRAM=$($tools.Ninja)" `
  "-DCMAKE_C_COMPILER=$($tools.Cl)" `
  "-DCMAKE_CXX_COMPILER=$($tools.Cl)" `
  "-DCMAKE_C_FLAGS=/DWIN32 /D_WINDOWS /utf-8 /GS /guard:cf" `
  "-DCMAKE_CXX_FLAGS=/DWIN32 /D_WINDOWS /GR /EHsc /permissive- /utf-8 /GS /guard:cf" `
  "-DCMAKE_EXE_LINKER_FLAGS=/machine:x64 /guard:cf" `
  -DCMAKE_BUILD_TYPE=Release `
  "-DCMAKE_RUNTIME_OUTPUT_DIRECTORY=$build" `
  "-DCMAKE_TOOLCHAIN_FILE=$vcpkgRoot\scripts\buildsystems\vcpkg.cmake" `
  "-DVCPKG_MANIFEST_DIR=$rtlStage\deps" `
  -DVCPKG_TARGET_TRIPLET=x64-windows-static `
  -DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded
if ($LASTEXITCODE -ne 0) { throw "cmake configure failed ($LASTEXITCODE)" }

$tests = 'block_ack_test', 'channel_width_test', 'dma_address_test', 'frame_capture_test',
         'outgoing_session_test', 'pipe_server_test', 'rate_ladder_test', 'reorder_buffer_test'
& $tools.CMake --build $objects --target winawdl_radio @tests
if ($LASTEXITCODE -ne 0) { throw "build failed ($LASTEXITCODE)" }

foreach ($test in $tests) {
  & (Join-Path $build "$test.exe")
  if ($LASTEXITCODE -ne 0) { throw "$test failed ($LASTEXITCODE)" }
}

$exe = Join-Path $build 'winawdl_radio.exe'
if (-not (Test-Path $exe)) { throw "expected binary missing: $exe" }
Get-ChildItem $build -Filter *.exe | Select-Object Name, Length
