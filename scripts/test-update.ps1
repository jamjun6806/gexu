$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$artifacts = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))
$testRoot = [IO.Path]::GetFullPath((Join-Path $artifacts ('update-test-' + [guid]::NewGuid().ToString('N'))))
if (-not $testRoot.StartsWith($artifacts + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid test directory.' }
New-Item -ItemType Directory -Path (Join-Path $testRoot 'data\Desktop') -Force | Out-Null
$windowsPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
$junction = $null
try {
    Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\Launch.ps1') -Destination $testRoot
    Set-Content -LiteralPath (Join-Path $testRoot '.gexu-install') -Value $testRoot
    $data = Join-Path $testRoot 'data\Desktop\workspace.db'
    Set-Content -LiteralPath $data -Value 'Existing user metadata'
    $dataHash = (Get-FileHash -LiteralPath $data).Hash
    $binary = Join-Path $testRoot 'Organizer.dll'
    Set-Content -LiteralPath $binary -Value 'old application'
    $pending = Join-Path $testRoot 'pending-update'
    New-Item -ItemType Directory -Path $pending | Out-Null
    $payload = Join-Path $pending 'Organizer.dll'
    Set-Content -LiteralPath $payload -Value 'new application'
    $manifest = @{ Files = @(@{ Name = 'Organizer.dll'; SHA256 = (Get-FileHash -LiteralPath $payload).Hash }) }
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $pending 'ready.json') -Encoding UTF8
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $testRoot 'Launch.ps1') -UpdateOnly
    if ($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath $binary -Raw).Trim() -ne 'new application') { throw 'Pending update failed.' }
    if ((Get-FileHash -LiteralPath $data).Hash -ne $dataHash) { throw 'Update modified user metadata.' }
    Write-Output 'PASS pending update applies in Windows PowerShell 5 without launching the app or modifying metadata'

    $backupRoot = Join-Path $testRoot 'update-backups'
    $firstBackup = (Get-ChildItem -LiteralPath $backupRoot -Directory).FullName
    $oldBackups = @(1..2 | ForEach-Object {
        $folder = New-Item -ItemType Directory -Path (Join-Path $backupRoot ([guid]::NewGuid().ToString('N')))
        Set-Content -LiteralPath (Join-Path $folder.FullName 'Organizer.dll') -Value 'older application'
        $folder.CreationTimeUtc = [DateTime]::UtcNow.AddDays(-$_)
        $folder.FullName
    })
    $unknownFolder = New-Item -ItemType Directory -Path (Join-Path $backupRoot 'keep-manual-backup')
    Set-Content -LiteralPath (Join-Path $unknownFolder.FullName 'Organizer.dll') -Value 'manual backup'
    $foreignFolder = New-Item -ItemType Directory -Path (Join-Path $backupRoot ([guid]::NewGuid().ToString('N')))
    $foreignFile = Join-Path $foreignFolder.FullName 'Organizer.Unrelated.dll'
    Set-Content -LiteralPath $foreignFile -Value 'unknown file'
    Set-Content -LiteralPath (Join-Path $foreignFolder.FullName 'Organizer.dll') -Value 'must stay with the unknown file'
    $linkedFileFolder = New-Item -ItemType Directory -Path (Join-Path $backupRoot ([guid]::NewGuid().ToString('N')))
    $linkedFile = Join-Path $linkedFileFolder.FullName 'Organizer.dll'
    $hardLinkCreated = $false
    try {
        New-Item -ItemType HardLink -Path $linkedFile -Target $data | Out-Null
        $hardLinkCreated = $true
    } catch { Write-Output 'SKIP hard-link fixture: this environment rejected creating it' }
    $outside = New-Item -ItemType Directory -Path (Join-Path $testRoot 'not-a-backup')
    $outsideFile = Join-Path $outside.FullName 'Organizer.dll'
    Set-Content -LiteralPath $outsideFile -Value 'outside backup root'
    $junction = Join-Path $backupRoot ([guid]::NewGuid().ToString('N'))
    $junctionCreated = $false
    try {
        New-Item -ItemType Junction -Path $junction -Target $outside.FullName | Out-Null
        $junctionCreated = $true
    } catch { Write-Output 'SKIP junction fixture: this environment rejected creating it' }

    New-Item -ItemType Directory -Path $pending | Out-Null
    Set-Content -LiteralPath $payload -Value 'corrupt application'
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $pending 'ready.json') -Encoding UTF8
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $testRoot 'Launch.ps1') -UpdateOnly
    if ($LASTEXITCODE -eq 0 -or (Get-Content -LiteralPath $binary -Raw).Trim() -ne 'new application') { throw 'Corrupt payload was not rejected safely.' }
    Write-Output 'PASS corrupt update is rejected before existing binaries are changed'
    if (@($oldBackups | Where-Object { Test-Path -LiteralPath $_ }).Count -ne $oldBackups.Count) { throw 'A failed update removed older backups.' }
    Write-Output 'PASS failed update keeps existing backup history'

    Set-Content -LiteralPath $payload -Value 'latest application'
    $manifest.Files[0].SHA256 = (Get-FileHash -LiteralPath $payload).Hash
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $pending 'ready.json') -Encoding UTF8
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $testRoot 'Launch.ps1') -UpdateOnly
    if ($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath $binary -Raw).Trim() -ne 'latest application') { throw 'Second update failed.' }
    if (@($oldBackups | Where-Object { Test-Path -LiteralPath $_ }).Count -gt 0 -or -not (Test-Path -LiteralPath $firstBackup)) { throw 'Update did not retain the newest prior backup only.' }
    $saved = @(Get-ChildItem -LiteralPath $backupRoot -Directory | Where-Object { $_.FullName -notin @($firstBackup, $foreignFolder.FullName, $linkedFileFolder.FullName, $junction, $unknownFolder.FullName) })
    if ($saved.Count -ne 1 -or (Get-Content -LiteralPath (Join-Path $saved[0].FullName 'Organizer.dll') -Raw).Trim() -ne 'new application') { throw 'Current update backup missing or incorrect.' }
    Write-Output 'PASS a successful update retains its own backup and the newest prior backup'
    if (-not (Test-Path -LiteralPath (Join-Path $unknownFolder.FullName 'Organizer.dll')) -or -not (Test-Path -LiteralPath (Join-Path $foreignFolder.FullName 'Organizer.dll')) -or
        -not (Test-Path -LiteralPath $foreignFile) -or ($hardLinkCreated -and -not (Test-Path -LiteralPath $linkedFile)) -or
        ($junctionCreated -and -not (Test-Path -LiteralPath $junction)) -or
        (Get-Content -LiteralPath $outsideFile -Raw).Trim() -ne 'outside backup root' -or (Get-FileHash -LiteralPath $data).Hash -ne $dataHash) {
        throw 'Backup rotation changed data, a link, or an unknown backup.'
    }
    Write-Output 'PASS rotation leaves unknown backups and user data intact'
    if ($hardLinkCreated) { Write-Output 'PASS rotation preserves a hard-linked file' }
    if ($junctionCreated) { Write-Output 'PASS rotation preserves a junction and its target' }

    $lockedFolder = New-Item -ItemType Directory -Path (Join-Path $backupRoot ([guid]::NewGuid().ToString('N')))
    $lockedFolder.CreationTimeUtc = [DateTime]::UtcNow.AddDays(-7)
    $lockedFile = Join-Path $lockedFolder.FullName 'Organizer.dll'
    Set-Content -LiteralPath $lockedFile -Value 'this backup is in use'
    New-Item -ItemType Directory -Path $pending | Out-Null
    Set-Content -LiteralPath $payload -Value 'application with backup cleanup failure'
    $manifest.Files[0].SHA256 = (Get-FileHash -LiteralPath $payload).Hash
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $pending 'ready.json') -Encoding UTF8
    $handle = [IO.File]::Open($lockedFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $testRoot 'Launch.ps1') -UpdateOnly
        if ($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath $binary -Raw).Trim() -ne 'application with backup cleanup failure' -or
            -not (Test-Path -LiteralPath $lockedFile)) { throw 'A locked backup interfered with the successful update.' }
    } finally { $handle.Dispose() }
    Write-Output 'PASS inability to rotate a locked backup does not fail a successful update'

    $beforeRollback = @(Get-ChildItem -LiteralPath $backupRoot -Directory | ForEach-Object FullName)
    $blockedBinary = Join-Path $testRoot 'Organizer.Locked.dll'
    Set-Content -LiteralPath $blockedBinary -Value 'original locked binary'
    New-Item -ItemType Directory -Path $pending | Out-Null
    Set-Content -LiteralPath $payload -Value 'partially applied application'
    $blockedPayload = Join-Path $pending 'Organizer.Locked.dll'
    Set-Content -LiteralPath $blockedPayload -Value 'pending replacement for locked binary'
    $manifest.Files = @(
        @{ Name = 'Organizer.dll'; SHA256 = (Get-FileHash -LiteralPath $payload).Hash },
        @{ Name = 'Organizer.Locked.dll'; SHA256 = (Get-FileHash -LiteralPath $blockedPayload).Hash }
    )
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $pending 'ready.json') -Encoding UTF8
    $handle = [IO.File]::Open($blockedBinary, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $testRoot 'Launch.ps1') -UpdateOnly
        if ($LASTEXITCODE -eq 0 -or (Get-Content -LiteralPath $binary -Raw).Trim() -ne 'application with backup cleanup failure' -or
            (Get-Content -LiteralPath $blockedBinary -Raw).Trim() -ne 'original locked binary') { throw 'An interrupted binary replacement was not restored.' }
    } finally { $handle.Dispose() }
    $rollbackBackup = @(Get-ChildItem -LiteralPath $backupRoot -Directory | Where-Object { $_.FullName -notin $beforeRollback })
    if ($rollbackBackup.Count -ne 1 -or -not (Test-Path -LiteralPath (Join-Path $rollbackBackup[0].FullName 'Organizer.Locked.dll')) -or
        @($beforeRollback | Where-Object { -not (Test-Path -LiteralPath $_) }).Count -gt 0) { throw 'Failed replacement changed the existing backup history.' }
    Write-Output 'PASS failure during replacement rolls back the earlier binary and retains backups'

    Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\Launch.vbs') -Destination $testRoot
    $marker = Join-Path $testRoot 'hidden-launch-ok.txt'
    Set-Content -LiteralPath (Join-Path $testRoot 'Launch.ps1') -Value 'Set-Content -LiteralPath (Join-Path $PSScriptRoot "hidden-launch-ok.txt") -Value "OK"' -Encoding UTF8
    & (Join-Path $env:WINDIR 'System32\wscript.exe') //B //Nologo (Join-Path $testRoot 'Launch.vbs')
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    while (-not (Test-Path -LiteralPath $marker) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (-not (Test-Path -LiteralPath $marker)) { throw 'Hidden launcher could not start its isolated script.' }
    Write-Output 'PASS shortcut launcher starts a hidden script without opening the application'
} finally {
    if ($junction -and (Test-Path -LiteralPath $junction)) { [IO.Directory]::Delete($junction, $false) }
    Remove-Item -LiteralPath $testRoot -Recurse -Force
}
