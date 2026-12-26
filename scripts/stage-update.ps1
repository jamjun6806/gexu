param([string]$InstallDirectory)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
if (-not $InstallDirectory) { $InstallDirectory = Join-Path $projectRoot 'installed\桌面整理工具' }
$installTarget = [IO.Path]::GetFullPath($InstallDirectory)
if (-not (Test-Path -LiteralPath (Join-Path $installTarget '.gexu-install'))) { throw 'Existing project installation required.' }
$packageRoot = & (Join-Path $PSScriptRoot 'resolve-package.ps1')
$published = Join-Path $packageRoot 'app'
foreach ($runtimeFile in @('System.Private.CoreLib.dll', 'PresentationFramework.dll', 'System.Drawing.Common.dll')) {
    $source = Join-Path $published $runtimeFile
    $target = Join-Path $installTarget $runtimeFile
    $bundled = Test-Path -LiteralPath $source -PathType Leaf
    if ($bundled -ne (Test-Path -LiteralPath $target -PathType Leaf) -or
        ($bundled -and (Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash)) {
        throw 'The runtime changed; use the full installer after quitting the application.'
    }
}
$pending = Join-Path $installTarget 'pending-update'
if (Test-Path -LiteralPath $pending) { throw 'An update is already staged. Apply it before staging another.' }
New-Item -ItemType Directory -Path $pending | Out-Null
$files = @()
foreach ($file in Get-ChildItem -LiteralPath $published -Filter 'Organizer*' -File) {
    if ($file.Name -notmatch '^Organizer[A-Za-z0-9_.-]*\.(dll|exe|pdb|json)$') { throw 'Unsupported update payload.' }
    Copy-Item -LiteralPath $file.FullName -Destination $pending
    $files += [pscustomobject]@{ Name = $file.Name; SHA256 = (Get-FileHash -LiteralPath (Join-Path $pending $file.Name)).Hash }
}
if ($files.Count -eq 0) { throw 'No published application files.' }
foreach ($name in @('Launch.ps1', 'Launch.vbs', 'uninstall.ps1')) { Copy-Item -LiteralPath (Join-Path $projectRoot ('installer\' + $name)) -Destination $installTarget -Force }
# The shortcut's standalone artwork is safe to update while the program runs.
Copy-Item -LiteralPath (Join-Path $published 'Gexu.ico') -Destination $installTarget -Force
$manifest = [pscustomobject]@{ PreparedAt = (Get-Date).ToString('o'); Files = $files }
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $pending 'ready.json') -Encoding UTF8
Write-Output ('Staged update for next launch: ' + $installTarget)
