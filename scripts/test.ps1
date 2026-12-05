param([switch]$Native, [switch]$Shell, [switch]$UI, [switch]$AllowInteractiveDesktop)
$ErrorActionPreference = 'Stop'
if (($Native -or $Shell) -and -not $AllowInteractiveDesktop) {
    throw 'Live desktop tests require -AllowInteractiveDesktop and an explicit agreement that the user is available. Use -UI for isolated checks.'
}
$projectRoot = Split-Path -Parent $PSScriptRoot
$testTemp = Join-Path $projectRoot 'artifacts\test-temp'
New-Item -ItemType Directory -Path $testTemp -Force | Out-Null
$env:TEMP = $testTemp
$env:TMP = $testTemp
& (Join-Path $PSScriptRoot 'build.ps1') -Configuration Debug
$testExe = Join-Path $projectRoot 'tests\Organizer.Tests\bin\Debug\net10.0-windows\Organizer.Tests.exe'
& $testExe
if ($LASTEXITCODE -ne 0) { throw 'Core or persistence tests failed.' }
& (Join-Path $PSScriptRoot 'test-update.ps1')
if ($Native) {
    & $testExe --probe
    if ($LASTEXITCODE -ne 0) { throw 'Desktop catalog probe failed.' }
    & $testExe --host-test (Join-Path $projectRoot 'src\Organizer.Recovery\bin\Debug\net10.0-windows\Organizer.Recovery.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Desktop takeover or recovery test failed.' }
}
if ($Shell) {
    & $testExe --shell-test
    if ($LASTEXITCODE -ne 0) { throw 'Shell integration tests failed.' }
}
if ($UI) {
    & (Join-Path $PSScriptRoot 'build-native.ps1') -TestExports
    & $testExe --isolated-native (Join-Path $projectRoot ('artifacts\native-test-' + [guid]::NewGuid().ToString('N')))
    if ($LASTEXITCODE -ne 0) { throw 'Isolated native Shell test failed.' }
    $uiData = Join-Path $projectRoot ('artifacts\ui-test-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $uiData -Force | Out-Null
    $appExe = Join-Path $projectRoot 'src\Organizer.App\bin\Debug\net10.0-windows\Organizer.exe'
    & $testExe --isolated-ui $appExe $uiData
    if ($LASTEXITCODE -ne 0) { throw "Isolated UI test failed; inspect $uiData" }
}
