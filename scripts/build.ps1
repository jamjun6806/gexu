param([ValidateSet('Debug','Release')][string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $projectRoot
. (Join-Path $PSScriptRoot 'tool-cache.ps1')
$dotnetExe = Get-ProjectDotNet
& (Join-Path $PSScriptRoot 'build-native.ps1')
# Do not leave a Roslyn server holding files in the test or native temp tree.
& $dotnetExe build Organizer.slnx --configuration $Configuration --nologo -m:1 -nr:false -p:UseSharedCompilation=false
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
