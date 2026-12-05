param([string]$ShortcutName = '桌面整理工具', [switch]$StageUpdate)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$packageRoot = Join-Path $projectRoot 'artifacts\Gexu-0.1.0-win-x64'
$installTarget = Join-Path $projectRoot 'installed\桌面整理工具'
$dataTarget = Join-Path $installTarget 'data\Desktop'
if ([string]::IsNullOrWhiteSpace($ShortcutName) -or $ShortcutName.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) { throw 'Invalid shortcut name.' }
# Skip the default Start menu and registry registration: this installation stays in the project.
if ($StageUpdate) { & (Join-Path $PSScriptRoot 'stage-update.ps1') -InstallDirectory $installTarget }
else { & (Join-Path $packageRoot 'install.ps1') -InstallDirectory $installTarget -SkipShortcuts }
if (-not (Test-Path -LiteralPath (Join-Path $installTarget 'Organizer.exe'))) { throw 'Installation failed.' }
Set-Content -LiteralPath (Join-Path $installTarget 'portable.mode') -Value 'Store application data next to the executable.' -Encoding UTF8
New-Item -ItemType Directory -Path $dataTarget -Force | Out-Null
$desktop = [Environment]::GetFolderPath('DesktopDirectory')
if (-not (Test-Path -LiteralPath $desktop)) { throw 'Desktop directory not found.' }
$shortcutPath = Join-Path $desktop ($ShortcutName + '.lnk')
$wsh = New-Object -ComObject WScript.Shell
try {
    if (Test-Path -LiteralPath $shortcutPath) {
        $existing = $wsh.CreateShortcut($shortcutPath)
        try {
            if ($existing.TargetPath -ne (Join-Path $installTarget 'Organizer.exe')) {
                $backupDir = Join-Path $projectRoot ('installed\shortcut-backups\' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
                New-Item -ItemType Directory -Path $backupDir -Force | Out-Null
                Copy-Item -LiteralPath $shortcutPath -Destination $backupDir
            }
        } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($existing) }
    }
    $shortcut = $wsh.CreateShortcut($shortcutPath)
    try {
        $shortcut.TargetPath = Join-Path $env:WINDIR 'System32\wscript.exe'
        $shortcut.Arguments = '//B //Nologo "' + (Join-Path $installTarget 'Launch.vbs') + '"'
        $shortcut.WorkingDirectory = $installTarget
        $shortcut.IconLocation = (Join-Path $installTarget 'Gexu.ico') + ',0'
        $shortcut.Description = $ShortcutName
        $shortcut.Save()
    } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shortcut) }
    $verified = $wsh.CreateShortcut($shortcutPath)
    try {
        if ($verified.TargetPath -ne (Join-Path $env:WINDIR 'System32\wscript.exe') -or $verified.Arguments -ne ('//B //Nologo "' + (Join-Path $installTarget 'Launch.vbs') + '"')) { throw 'Shortcut verification failed.' }
        [pscustomobject]@{Executable=$verified.TargetPath;Data=$dataTarget;Shortcut=$shortcutPath;Arguments=$verified.Arguments;Portable=(Test-Path -LiteralPath (Join-Path $installTarget 'portable.mode'))} | ConvertTo-Json
    } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($verified) }
} finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($wsh) }
