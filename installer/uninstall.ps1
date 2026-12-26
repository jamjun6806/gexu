$ErrorActionPreference = 'Stop'
$installTarget = [IO.Path]::GetFullPath($PSScriptRoot)
$markerPath = Join-Path $installTarget '.gexu-install'
if (-not (Test-Path -LiteralPath $markerPath)) { throw 'Install marker missing; no files removed.' }
$recordedTarget = [IO.Path]::GetFullPath((Get-Content -LiteralPath $markerPath -Raw).Trim())
if ($recordedTarget -ne $installTarget -or $installTarget -eq [IO.Path]::GetPathRoot($installTarget)) { throw 'Install directory verification failed.' }
$application = Join-Path $installTarget 'Organizer.exe'
$runningApp = Get-Process -Name Organizer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $application }
if ($runningApp) { throw 'Please quit Gexu from the tray before uninstalling.' }
$startupKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startupValue = (Get-ItemProperty -Path $startupKey -Name DesktopOrganizer -ErrorAction SilentlyContinue).DesktopOrganizer
if ($startupValue -and $startupValue.Contains($application)) { Remove-ItemProperty -Path $startupKey -Name DesktopOrganizer }
$classes = 'HKCU:\Software\Classes'
$background = $classes + '\DesktopBackground'
$menuChanged = $false
$staticVerb = $background + '\shell\Gexu.NewPanel'
$staticCommandKey = $staticVerb + '\command'
$staticCommand = if (Test-Path -LiteralPath $staticCommandKey) { (Get-Item -LiteralPath $staticCommandKey).GetValue('') }
$staticCommandPrefix = '"' + $application.Replace('%', '%%') + '" --new-panel --data-dir '
if ($staticCommand -is [string] -and $staticCommand.StartsWith($staticCommandPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    Remove-Item -LiteralPath $staticVerb -Recurse
    $menuChanged = $true
}
# An older Gexu build may have registered multiple CLSIDs for this install over successive updates.
$nativeClasses = @{}
$legacyIdPattern = '^\{47e7b601-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}$'
$legacyLibrary = Join-Path $installTarget 'Organizer.NativeBridge.dll'
$nativeDirectory = (Join-Path $installTarget 'native-bridge') + '\'
foreach ($entry in (Get-ChildItem -LiteralPath ($classes + '\CLSID') -ErrorAction SilentlyContinue)) {
    if ($entry.PSChildName -notmatch $legacyIdPattern) { continue }
    $server = $entry.OpenSubKey('InprocServer32')
    if ($null -eq $server) { continue }
    try { $library = $server.GetValue('') } finally { $server.Dispose() }
    if ($library -is [string] -and ($library -eq $legacyLibrary -or
        ($library.StartsWith($nativeDirectory, [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($library) -eq 'Organizer.NativeBridge.dll'))) {
        $nativeClasses[$entry.PSChildName] = $entry.PSPath
    }
}
$nativeHandlers = $background + '\shellex\ContextMenuHandlers'
foreach ($handler in (Get-ChildItem -LiteralPath $nativeHandlers -ErrorAction SilentlyContinue)) {
    if ($handler.PSChildName -notmatch '^Gexu\.Native(\..+)?$') { continue }
    $nativeId = $handler.GetValue('')
    if ($nativeId -is [string] -and $nativeClasses.ContainsKey($nativeId)) {
        Remove-Item -LiteralPath $handler.PSPath -Recurse
        $menuChanged = $true
    }
}
foreach ($nativeClass in $nativeClasses.Values) { Remove-Item -LiteralPath $nativeClass -Recurse }
$nativeConfig = 'HKCU:\Software\Gexu\NativeBridge'
if ((Test-Path -LiteralPath $nativeConfig) -and (Get-Item -LiteralPath $nativeConfig).GetValue('Application') -eq $application) {
    Remove-Item -LiteralPath $nativeConfig
}
if ($menuChanged) {
    if (-not ('Gexu.UninstallShell' -as [type])) {
        Add-Type -Namespace Gexu -Name UninstallShell -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("shell32.dll")]
public static extern void SHChangeNotify(int evt, uint flags, System.IntPtr first, System.IntPtr second);
'@
    }
    [Gexu.UninstallShell]::SHChangeNotify(0x08000000, 0x2000, [IntPtr]::Zero, [IntPtr]::Zero)
}
$menuTarget = Join-Path ([Environment]::GetFolderPath('Programs')) 'Gexu\格序.lnk'
if (Test-Path -LiteralPath $menuTarget) { Remove-Item -LiteralPath $menuTarget }
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Gexu'
if (Test-Path -LiteralPath $uninstallKey) { Remove-Item -LiteralPath $uninstallKey }
# The absolute target is checked against an install marker before this recursive removal.
Remove-Item -LiteralPath $installTarget -Recurse -Force
Write-Output 'Uninstalled. Layouts in LocalAppData\Gexu are retained.'
