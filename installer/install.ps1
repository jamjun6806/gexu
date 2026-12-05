param([string]$InstallDirectory = (Join-Path $env:LOCALAPPDATA 'Programs\Gexu'), [switch]$SkipShortcuts)
$ErrorActionPreference = 'Stop'
$installTarget = [System.IO.Path]::GetFullPath($InstallDirectory)
if ($installTarget -eq [IO.Path]::GetPathRoot($installTarget)) { throw 'Cannot install to a drive root.' }
if ((Test-Path -LiteralPath $installTarget) -and (Get-ChildItem -LiteralPath $installTarget -Force | Select-Object -First 1) -and -not (Test-Path -LiteralPath (Join-Path $installTarget '.gexu-install'))) { throw 'Choose an empty directory or an existing Gexu installation.' }
$sourceApp = Join-Path $PSScriptRoot 'app'
if (-not (Test-Path -LiteralPath (Join-Path $sourceApp 'Organizer.exe'))) { throw 'Missing app/Organizer.exe. Extract the full package first.' }
$runningApp = Get-Process -Name Organizer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $installTarget 'Organizer.exe') }
if ($runningApp) { throw 'Please quit Gexu from the tray before installing.' }
New-Item -ItemType Directory -Path $installTarget -Force | Out-Null
Get-ChildItem -LiteralPath $sourceApp -Force | Copy-Item -Destination $installTarget -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination $installTarget -Force
Set-Content -LiteralPath (Join-Path $installTarget '.gexu-install') -Value $installTarget -Encoding UTF8
if (-not $SkipShortcuts) {
    $startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Gexu'
    New-Item -ItemType Directory -Path $startMenu -Force | Out-Null
    $wsh = New-Object -ComObject WScript.Shell
    try {
        $shortcut = $wsh.CreateShortcut((Join-Path $startMenu '格序.lnk'))
        $shortcut.TargetPath = Join-Path $installTarget 'Organizer.exe'
        $shortcut.WorkingDirectory = $installTarget
        $shortcut.IconLocation = (Join-Path $installTarget 'Gexu.ico') + ',0'
        $shortcut.Save()
    } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($wsh) }
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Gexu'
    New-Item -Path $key -Force | Out-Null
    New-ItemProperty -Path $key -Name DisplayName -Value '格序 · 桌面分区' -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $key -Name DisplayVersion -Value '0.1.0' -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $key -Name InstallLocation -Value $installTarget -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $key -Name UninstallString -Value ('powershell.exe -NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $installTarget 'uninstall.ps1') + '"') -PropertyType String -Force | Out-Null
}
Write-Output ('Installed: ' + (Join-Path $installTarget 'Organizer.exe'))
