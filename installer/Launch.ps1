param([switch]$UpdateOnly)
$ErrorActionPreference = 'Stop'
$installTarget = [IO.Path]::GetFullPath($PSScriptRoot)
$application = Join-Path $installTarget 'Organizer.exe'
$backupRoot = [IO.Path]::GetFullPath((Join-Path $installTarget 'update-backups'))
function Get-UpdateHash([string]$path) {
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose() }
    } finally { $hash.Dispose() }
}
function Test-OrdinaryItem($item) {
    return ($null -ne $item -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and -not $item.LinkType)
}
function Get-UpdateBackupFiles([string]$path, [hashtable]$allowed) {
    $folder = Get-Item -LiteralPath $path -Force
    if (-not $folder.PSIsContainer -or -not (Test-OrdinaryItem $folder) -or
        $folder.Parent.FullName -ne $backupRoot -or $folder.Name -notmatch '^[0-9a-f]{32}$') { return }
    $contents = @(Get-ChildItem -LiteralPath $folder.FullName -Force)
    foreach ($item in $contents) {
        if ($item.PSIsContainer -or -not (Test-OrdinaryItem $item) -or -not $allowed.ContainsKey($item.Name)) { return }
    }
    return $contents
}
function Remove-OldUpdateBackups([string]$currentBackup, [hashtable]$allowed) {
    $root = Get-Item -LiteralPath $backupRoot -Force
    if (-not $root.PSIsContainer -or -not (Test-OrdinaryItem $root) -or $root.Parent.FullName -ne $installTarget) { return }
    $eligible = foreach ($folder in (Get-ChildItem -LiteralPath $root.FullName -Directory -Force)) {
        if ($folder.FullName -ne $currentBackup -and $folder.Name -match '^[0-9a-f]{32}$' -and (Test-OrdinaryItem $folder) -and
            @(Get-UpdateBackupFiles $folder.FullName $allowed).Count -gt 0) { $folder }
    }
    # The freshly created backup occupies one slot. Keep the newest eligible previous backup.
    $expired = $eligible | Sort-Object CreationTimeUtc, Name -Descending | Select-Object -Skip 1
    foreach ($folder in $expired) {
        try {
            $contents = @(Get-UpdateBackupFiles $folder.FullName $allowed)
            if ($contents.Count -eq 0) { continue }
            foreach ($item in $contents) { [IO.File]::Delete($item.FullName) }
            [IO.Directory]::Delete($folder.FullName, $false)
        } catch { Write-Warning -Message ('Could not remove an old update backup: ' + $_.Exception.Message) -WarningAction Continue }
    }
}
$sha = [Security.Cryptography.SHA256]::Create()
try { $key = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($installTarget))).Replace('-', '').Substring(0, 20) } finally { $sha.Dispose() }
$mutex = New-Object Threading.Mutex($false, ('Local\Gexu.Update.' + $key))
$locked = $false
try {
    try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
    if (-not $locked) { exit 0 }
    if (Get-Process -Name Organizer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $application }) { exit 0 }
    $pending = Join-Path $installTarget 'pending-update'
    $manifestPath = Join-Path $pending 'ready.json'
    if (Test-Path -LiteralPath $manifestPath) {
        if (-not (Test-Path -LiteralPath (Join-Path $installTarget '.gexu-install'))) { throw 'Installation marker missing.' }
        $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
        $files = @($manifest.Files)
        if ($files.Count -eq 0) { throw 'Update manifest is empty.' }
        $allowed = @{}
        foreach ($file in $files) {
            if ($file.Name -notmatch '^Organizer[A-Za-z0-9_.-]*\.(dll|exe|pdb|json)$' -or $file.SHA256 -notmatch '^[0-9A-Fa-f]{64}$') { throw 'Invalid update entry.' }
            if ((Get-UpdateHash (Join-Path $pending $file.Name)) -ne $file.SHA256) { throw 'Update integrity check failed.' }
            $allowed[$file.Name] = $true
        }
        if (-not (Test-OrdinaryItem (Get-Item -LiteralPath $installTarget -Force))) { throw 'Invalid installation directory.' }
        if (-not (Test-Path -LiteralPath $backupRoot)) { New-Item -ItemType Directory -Path $backupRoot | Out-Null }
        $backupFolder = Get-Item -LiteralPath $backupRoot -Force
        if (-not $backupFolder.PSIsContainer -or -not (Test-OrdinaryItem $backupFolder)) { throw 'Invalid update backup directory.' }
        $backup = Join-Path $backupRoot ([guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $backup | Out-Null
        $existed = @{}
        foreach ($file in $files) {
            $target = Join-Path $installTarget $file.Name
            $existed[$file.Name] = Test-Path -LiteralPath $target
            if ($existed[$file.Name]) { Copy-Item -LiteralPath $target -Destination $backup }
        }
        try {
            foreach ($file in $files) {
                $target = Join-Path $installTarget $file.Name
                Copy-Item -LiteralPath (Join-Path $pending $file.Name) -Destination $target -Force
                if ((Get-UpdateHash $target) -ne $file.SHA256) { throw 'Installed update does not match its manifest.' }
            }
        } catch {
            foreach ($file in $files) {
                $target = Join-Path $installTarget $file.Name
                if ($existed[$file.Name]) { Copy-Item -LiteralPath (Join-Path $backup $file.Name) -Destination $target -Force }
                elseif (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
            }
            throw
        }
        Remove-Item -LiteralPath $manifestPath
        foreach ($file in $files) { Remove-Item -LiteralPath (Join-Path $pending $file.Name) }
        Remove-Item -LiteralPath $pending
        try { Remove-OldUpdateBackups $backup $allowed }
        catch { Write-Warning -Message ('Could not rotate update backups: ' + $_.Exception.Message) -WarningAction Continue }
    }
    if (-not $UpdateOnly) {
        $data = Join-Path $installTarget 'data\Desktop'
        Start-Process -FilePath $application -WorkingDirectory $installTarget -ArgumentList @('--data-dir', ('"' + $data + '"')) -WindowStyle Hidden
    }
} catch {
    Add-Content -LiteralPath (Join-Path $installTarget 'launcher.log') -Value ((Get-Date).ToString('o') + ' ' + $_.Exception.Message) -Encoding UTF8
    exit 1
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
