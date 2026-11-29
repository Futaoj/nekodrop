# Build and exercise portable policies, Windows IPC and radio tests without binding a card.
param([switch]$AddressSanitizer)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\toolchain.ps1"
$tools = Initialize-Toolchain
$repo = Split-Path $PSScriptRoot -Parent
$suffix = if ($AddressSanitizer) { 'asan' } else { 'release' }
$ctest = Join-Path (Split-Path $tools.CMake) 'ctest.exe'
foreach ($target in 'driver/common/tests','kdriver/tests','app/shellext/tests','iwxradio','mtradio','mtkradio','mt7925-fast') {
  $source = if ($target -eq 'mt7925-fast') { 'mtkradio' } else { $target }
  $build = Join-Path $repo ("build/native-$suffix/" + $target.Replace('/', '-'))
  $options = @("-DCMAKE_MAKE_PROGRAM=$($tools.Ninja)", "-DCMAKE_C_COMPILER=$($tools.Cl)", "-DCMAKE_CXX_COMPILER=$($tools.Cl)", '-DCMAKE_BUILD_TYPE=Release')
  if ($AddressSanitizer) { $options += '-DCMAKE_C_FLAGS=/fsanitize=address /Zi', '-DCMAKE_CXX_FLAGS=/fsanitize=address /Zi /EHsc', '-DCMAKE_EXE_LINKER_FLAGS=/DEBUG /INCREMENTAL:NO' }
  if ($target -eq 'mt7925-fast') { $options += '-DNEKODROP_E138_FAST=ON' }
  & $tools.CMake -S (Join-Path $repo $source) -B $build -G Ninja @options
  if ($LASTEXITCODE) { throw "$source configuration failed" }
  & $tools.CMake --build $build
  if ($LASTEXITCODE) { throw "$source build failed" }
  & $ctest --test-dir $build --output-on-failure --no-tests=error
  if ($LASTEXITCODE) { throw "$source test failed" }
  if ($source -eq 'iwxradio') {
    & "$build\iwx_selftest.exe"
    if ($LASTEXITCODE) { throw 'Intel self-test failed' }
  }
}
