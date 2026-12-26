param([switch]$TestExports)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$compiler = Join-Path $projectRoot '.tools\zig-x86_64-windows-0.15.2\zig.exe'
. (Join-Path $PSScriptRoot 'tool-cache.ps1')
Restore-CachedTool 'zig-x86_64-windows-0.15.2'
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Native compiler missing: run scripts/setup-native.ps1.' }
$env:ZIG_GLOBAL_CACHE_DIR = Join-Path $projectRoot '.tools\zig-cache'
$env:ZIG_LOCAL_CACHE_DIR = Join-Path $projectRoot 'artifacts\zig-local-cache'
$nativeTemp = Join-Path $projectRoot 'artifacts\native-temp'
New-Item -ItemType Directory -Path $nativeTemp -Force | Out-Null
$output = Join-Path $projectRoot 'artifacts\native'
New-Item -ItemType Directory -Path $output -Force | Out-Null
$name = if ($TestExports) { 'Organizer.NativeBridge.Test.dll' } else { 'Organizer.NativeBridge.dll' }
$arguments = @('c++','-target','x86_64-windows-gnu','-std=c++20','-shared','-O2','-g','-DUNICODE','-D_UNICODE','-Wno-dll-attribute-on-redeclaration',
    (Join-Path $projectRoot 'src\Organizer.NativeBridge\DesktopProjection.cpp'),
    (Join-Path $projectRoot 'src\Organizer.NativeBridge\ViewThread.cpp'),
    (Join-Path $projectRoot 'src\Organizer.NativeBridge\ComServer.cpp'),
    '-lole32','-loleaut32','-lshell32','-luser32','-ladvapi32','-luuid','-lshlwapi','-lcomctl32','-o',(Join-Path $output $name))
if ($TestExports) { $arguments += '-DORGANIZER_BRIDGE_TEST_EXPORTS' }
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
try {
    $env:TEMP = $env:TMP = $nativeTemp
    & $compiler @arguments
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
}
if ($LASTEXITCODE -ne 0) { throw 'Native bridge build failed.' }
Write-Output (Join-Path $output $name)
