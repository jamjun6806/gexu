param([switch]$FrameworkDependent, [switch]$SelfContained, [switch]$Offline, [string]$OutputDirectory)
if ($FrameworkDependent -and $SelfContained) { throw 'Choose only one runtime mode.' }
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $projectRoot
. (Join-Path $PSScriptRoot 'tool-cache.ps1')
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $projectRoot 'artifacts'
    if ($SelfContained) { $OutputDirectory = Join-Path $OutputDirectory 'standalone' }
}
$packageRoot = Join-Path $OutputDirectory 'Gexu-0.1.0-win-x64'
$appOutput = Join-Path $packageRoot 'app'
if (Test-Path -LiteralPath $packageRoot) {
    throw 'Expanded package already exists. Use clean.ps1 -Deep -Apply for identical copies or choose a fresh -OutputDirectory.'
}
$dotnetExe = Get-ProjectDotNet
& (Join-Path $PSScriptRoot 'build-native.ps1')
$recoveryOutput = Join-Path $projectRoot 'artifacts\recovery-publish'
$contained = if ($SelfContained) { 'true' } else { 'false' }
$sources = @('-p:UseSharedCompilation=false')
if ($SelfContained) {
    $feed = Get-OfflineFeed
    if ($feed) { $sources += '--source', $feed.FullName }
    if (-not $Offline) { $sources += '--source', 'https://api.nuget.org/v3/index.json' }
}
& $dotnetExe publish src\Organizer.App\Organizer.App.csproj -c Release -r win-x64 --self-contained $contained -o $appOutput @sources -p:PublishTrimmed=false --nologo -m:1 -nr:false
if ($LASTEXITCODE -ne 0) { throw 'App publish failed.' }
& $dotnetExe publish src\Organizer.Recovery\Organizer.Recovery.csproj -c Release -r win-x64 --self-contained $contained -o $recoveryOutput @sources -p:PublishTrimmed=false --nologo -m:1 -nr:false
if ($LASTEXITCODE -ne 0) { throw 'Recovery publish failed.' }
Get-ChildItem -LiteralPath $recoveryOutput -Filter 'Organizer.Recovery.*' -File | Copy-Item -Destination $appOutput -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'artifacts\native\Organizer.NativeBridge.dll') -Destination $appOutput -Force
# A fresh publish must not inherit an earlier release's verification claims.
$buildInfo = [ordered]@{
    Build = 'gexu-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
    SelfContained = [bool]$SelfContained
    AppSHA256 = (Get-FileHash -LiteralPath (Join-Path $appOutput 'Organizer.dll')).Hash
    BridgeSHA256 = (Get-FileHash -LiteralPath (Join-Path $appOutput 'Organizer.NativeBridge.dll')).Hash
}
$buildInfo | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $appOutput 'Organizer.build-info.json') -Encoding UTF8
Set-Content -LiteralPath (Join-Path $appOutput 'portable.mode') -Value 'project-local' -Encoding ASCII
Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\install.ps1') -Destination $packageRoot -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\uninstall.ps1') -Destination $packageRoot -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\安装格序.cmd') -Destination $packageRoot -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination $packageRoot -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs') -Destination $packageRoot -Recurse -Force
$zip = "$packageRoot.zip"
foreach ($name in @('Launch.ps1', 'Launch.vbs')) { Copy-Item -LiteralPath (Join-Path $projectRoot ('installer\' + $name)) -Destination $appOutput -Force }
Compress-Archive -Path (Join-Path $packageRoot '*') -DestinationPath $zip -Force
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
Set-Content -LiteralPath "$packageRoot.sha256" -Value ($hash + '  ' + [IO.Path]::GetFileName($zip)) -Encoding ASCII
Write-Output $zip
