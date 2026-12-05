param([switch]$UpdateOnly)
$ErrorActionPreference = 'Stop'
$installTarget = [IO.Path]::GetFullPath($PSScriptRoot)
$application = Join-Path $installTarget 'Organizer.exe'
function Get-UpdateHash([string]$path) {
    $hash = [Security.Cryptography.SHA256]::Create()
    try {
        $stream = [IO.File]::OpenRead($path)
        try { return [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose() }
    } finally { $hash.Dispose() }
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
        foreach ($file in $files) {
            if ($file.Name -notmatch '^Organizer[A-Za-z0-9_.-]*\.(dll|exe|pdb|json)$' -or $file.SHA256 -notmatch '^[0-9A-Fa-f]{64}$') { throw 'Invalid update entry.' }
            if ((Get-UpdateHash (Join-Path $pending $file.Name)) -ne $file.SHA256) { throw 'Update integrity check failed.' }
        }
        $backup = Join-Path $installTarget ('update-backups\' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $backup -Force | Out-Null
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
