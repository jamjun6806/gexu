param([switch]$FrameworkDependent)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $projectRoot
$localSdk = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$dotnetExe = if (Test-Path -LiteralPath $localSdk) { $localSdk } else { 'dotnet' }
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.tools\cli-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
& (Join-Path $PSScriptRoot 'build-native.ps1')
$packageRoot = Join-Path $projectRoot 'artifacts\Gexu-0.1.0-win-x64'
$appOutput = Join-Path $packageRoot 'app'
$recoveryOutput = Join-Path $projectRoot 'artifacts\recovery-publish'
$contained = if ($FrameworkDependent) { 'false' } else { 'true' }
& $dotnetExe publish src\Organizer.App\Organizer.App.csproj -c Release -r win-x64 --self-contained $contained -o $appOutput --source 'https://api.nuget.org/v3/index.json' -p:PublishTrimmed=false --nologo -m:1 -nr:false
if ($LASTEXITCODE -ne 0) { throw 'App publish failed.' }
& $dotnetExe publish src\Organizer.Recovery\Organizer.Recovery.csproj -c Release -r win-x64 --self-contained $contained -o $recoveryOutput --source 'https://api.nuget.org/v3/index.json' -p:PublishTrimmed=false --nologo -m:1 -nr:false
if ($LASTEXITCODE -ne 0) { throw 'Recovery publish failed.' }
Get-ChildItem -LiteralPath $recoveryOutput -Filter 'Organizer.Recovery.*' -File | Copy-Item -Destination $appOutput -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'artifacts\native\Organizer.NativeBridge.dll') -Destination $appOutput -Force
Set-Content -LiteralPath (Join-Path $appOutput 'portable.mode') -Value 'project-local' -Encoding ASCII
Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\install.ps1') -Destination $packageRoot -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\uninstall.ps1') -Destination $packageRoot -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\安装格序.cmd') -Destination $packageRoot -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'README.md') -Destination $packageRoot -Force
Copy-Item -LiteralPath (Join-Path $projectRoot 'docs') -Destination $packageRoot -Recurse -Force
$zip = Join-Path $projectRoot 'artifacts\Gexu-0.1.0-win-x64.zip'
foreach ($name in @('Launch.ps1', 'Launch.vbs')) { Copy-Item -LiteralPath (Join-Path $projectRoot ('installer\' + $name)) -Destination $appOutput -Force }
Compress-Archive -Path (Join-Path $packageRoot '*') -DestinationPath $zip -Force
Write-Output $zip
