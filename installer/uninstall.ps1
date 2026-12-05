$ErrorActionPreference = 'Stop'
$installTarget = [IO.Path]::GetFullPath($PSScriptRoot)
$markerPath = Join-Path $installTarget '.gexu-install'
if (-not (Test-Path -LiteralPath $markerPath)) { throw 'Install marker missing; no files removed.' }
$recordedTarget = [IO.Path]::GetFullPath((Get-Content -LiteralPath $markerPath -Raw).Trim())
if ($recordedTarget -ne $installTarget -or $installTarget -eq [IO.Path]::GetPathRoot($installTarget)) { throw 'Install directory verification failed.' }
$runningApp = Get-Process -Name Organizer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $installTarget 'Organizer.exe') }
if ($runningApp) { throw 'Please quit Gexu from the tray before uninstalling.' }
$startupKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startupValue = (Get-ItemProperty -Path $startupKey -Name DesktopOrganizer -ErrorAction SilentlyContinue).DesktopOrganizer
if ($startupValue -and $startupValue.Contains((Join-Path $installTarget 'Organizer.exe'))) { Remove-ItemProperty -Path $startupKey -Name DesktopOrganizer }
# Remove only the native menu registration belonging to this install.
$nativeHandlers = 'HKCU:\Software\Classes\DesktopBackground\shellex\ContextMenuHandlers'
foreach ($handler in @(Get-ChildItem -LiteralPath $nativeHandlers -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -eq 'Gexu.Native' -or $_.PSChildName.StartsWith('Gexu.Native.') })) {
    $nativeHandler = $handler.PSPath
    $nativeId = (Get-Item -LiteralPath $nativeHandler).GetValue('')
    if ($nativeId -match '^\{[0-9A-Fa-f-]{36}\}$') {
        $nativeClass = 'HKCU:\Software\Classes\CLSID\' + $nativeId
        $nativeServer = $nativeClass + '\InprocServer32'
        $server = if (Test-Path -LiteralPath $nativeServer) { (Get-Item -LiteralPath $nativeServer).GetValue('') } else { '' }
        if ($server -and $server.StartsWith((Join-Path $installTarget 'native-bridge') + '\', [StringComparison]::OrdinalIgnoreCase)) {
            Remove-Item -LiteralPath $nativeHandler
            Remove-Item -LiteralPath $nativeClass -Recurse
            $nativeConfig = 'HKCU:\Software\Gexu\NativeBridge'
            if (Test-Path -LiteralPath $nativeConfig) { Remove-Item -LiteralPath $nativeConfig }
        }
    }
}
$menuTarget = Join-Path ([Environment]::GetFolderPath('Programs')) 'Gexu\格序.lnk'
if (Test-Path -LiteralPath $menuTarget) { Remove-Item -LiteralPath $menuTarget }
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Gexu'
if (Test-Path -LiteralPath $uninstallKey) { Remove-Item -LiteralPath $uninstallKey }
# The absolute target is checked against an install marker before this recursive removal.
Remove-Item -LiteralPath $installTarget -Recurse -Force
Write-Output 'Uninstalled. Layouts in LocalAppData\Gexu are retained.'
