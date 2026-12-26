# Preview by default. Only generated outputs are eligible, never an entire
# artifacts, .tools, installed, or source directory.
[CmdletBinding()]
param([switch]$Apply, [switch]$Deep, [switch]$Tools)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'tool-cache.ps1')
$root = (Get-Item -LiteralPath (Split-Path -Parent $PSScriptRoot)).FullName
if (-not (Test-Path -LiteralPath (Join-Path $root 'Organizer.slnx') -PathType Leaf)) {
    throw 'Missing Organizer.slnx'
}

function Get-GeneratedFolder([string]$relative) {
    $path = $root
    foreach ($part in $relative.Split('\')) {
        if ($part -in @('', '.', '..') -or $part -match '[:/]') { throw "Invalid segment: $part" }
        $path = Join-Path $path $part
        if (-not (Test-Path -LiteralPath $path)) { return }
        $folder = Get-Item -LiteralPath $path -Force
        if (-not $folder.PSIsContainer -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Expected a regular directory: $path"
        }
    }
    if ($folder.FullName -ne "$root\$relative") { throw "Unexpected path: $path" }
    return $folder
}

function Get-GeneratedBytes([IO.DirectoryInfo]$folder) {
    $size = 0L
    $stack = New-Object 'System.Collections.Generic.Stack[System.IO.DirectoryInfo]'
    $stack.Push($folder)
    while ($stack.Count) {
        foreach ($entry in $stack.Pop().EnumerateFileSystemInfos()) {
            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $entry.Name -in @('.git', '.gexu-install', 'desktop-lease.json', 'session-ready.json') -or
                $entry.Name -like 'workspace.db*') {
                throw "Protected data or link in generated folder: $($entry.FullName)"
            }
            if ($entry -is [IO.DirectoryInfo]) { $stack.Push($entry) }
            else { $size += $entry.Length }
        }
    }
    return $size
}

# Compare every file, not just the size of the expanded release. A local edit,
# portable workspace or unrecognized file must survive deep cleaning.
function Test-ReleaseCopy([IO.DirectoryInfo]$folder) {
    $path = $folder.FullName
    if (-not (Test-Path -LiteralPath "$path.zip" -PathType Leaf) -or
        -not (Test-Path -LiteralPath "$path.sha256" -PathType Leaf) -or
        (Test-Path -LiteralPath (Join-Path $path 'app\data'))) { return $false }
    $expected = ((Get-Content -LiteralPath "$path.sha256" -Raw) -split '\s+')[0]
    if ((Get-FileHash -LiteralPath "$path.zip").Hash -ne $expected) { return $false }
    [void](Get-GeneratedBytes $folder)
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead("$path.zip")
    try {
        $files = $folder.GetFiles('*', [IO.SearchOption]::AllDirectories)
        if ($files.Count -ne $archive.Entries.Count -or
            -not (Test-Path -LiteralPath (Join-Path $path 'app\Organizer.exe') -PathType Leaf)) { return $false }
        foreach ($file in $files) {
            $key = $file.FullName.Substring($path.Length + 1).Replace('\', '/')
            $entry = $archive.GetEntry($key)
            # Windows PowerShell 5 can emit backslashes in ZIP entries.
            if (-not $entry) { $entry = $archive.GetEntry($key.Replace('/', '\')) }
            if (-not $entry -or $entry.Length -ne $file.Length) { return $false }
            $stream = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash }
            finally { $stream.Dispose() }
            if ($hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { return $false }
        }
        return $true
    } finally { $archive.Dispose() }
}

$targets = @('artifacts\native', 'artifacts\native-temp', 'artifacts\test-temp',
    'artifacts\probe-temp', 'artifacts\recovery-publish', 'artifacts\zig-local-cache')
foreach ($project in @('src\Organizer.App','src\Organizer.Core','src\Organizer.Persistence',
    'src\Organizer.Recovery','src\Organizer.Windows','tests\Organizer.Tests')) {
    $targets += "$project\bin", "$project\obj"
}
if ($Deep) {
    $targets += '.tools\zig-cache'
    $releases = @('artifacts\Gexu-0.1.0-win-x64','artifacts\standalone\Gexu-0.1.0-win-x64')
    foreach ($release in $releases) {
        $expandedRelease = Get-GeneratedFolder $release
        if ($expandedRelease) {
            if (Test-ReleaseCopy $expandedRelease) { $targets += $release }
            else { Write-Warning 'Keeping expanded release: missing, modified, or unverified package.' }
        }
    }
    # Only delete expanded versions that can be restored byte-for-byte offline.
    $feed = Get-OfflineFeed
    if ($feed) {
        foreach ($archive in $feed.EnumerateFiles('*.nupkg')) {
            if ($archive.Name -notmatch '^(microsoft\.(?:aspnetcore|netcore|windowsdesktop)\.app\.runtime\.win-x64)\.(\d+\.\d+\.\d+)\.nupkg$') { continue }
            $relative = ".tools\cli-home\.nuget\packages\$($Matches[1])\$($Matches[2])"
            $expanded = Get-GeneratedFolder $relative
            if (-not $expanded) { continue }
            $original = Join-Path $expanded.FullName $archive.Name
            if ((Test-Path -LiteralPath $original -PathType Leaf) -and
                (Get-FileHash -LiteralPath $original).Hash -eq (Get-FileHash -LiteralPath $archive.FullName).Hash) {
                $targets += $relative
            }
        }
    }
}
$cached = @{}
if ($Tools) {
    foreach ($name in @('dotnet','zig-x86_64-windows-0.15.2','diagnostics')) {
        $relative = ".tools\$name"
        $folder = Get-GeneratedFolder $relative
        if (!$folder) { continue }
        $record = Get-CachedTool $name
        if ($record -and (Get-ToolFingerprint $folder.FullName) -eq $record.TreeSHA256) {
            $targets += $relative
            $cached[$relative] = $name
        } else { Write-Warning "Keeping $name because the offline copy is missing or differs." }
    }
}
$plan = foreach ($target in $targets) {
    $folder = Get-GeneratedFolder $target
    if ($folder) {
        [pscustomobject]@{ Directory = $target; Bytes = (Get-GeneratedBytes $folder) }
    }
}
$total = 0L
foreach ($row in $plan) {
    $total += $row.Bytes
    if ($Apply) {
        $folder = Get-GeneratedFolder $row.Directory
        if (-not $folder -or $folder.FullName -ne "$root\$($row.Directory)" -or
            (Get-GeneratedBytes $folder) -ne $row.Bytes) { throw "Target changed: $($row.Directory)" }
        if ($Deep -and $row.Directory -in $releases -and -not (Test-ReleaseCopy $folder)) {
            throw 'Package changed during cleanup.'
        }
        if ($cached.ContainsKey($row.Directory)) {
            $record = Get-CachedTool $cached[$row.Directory]
            if (!$record -or (Get-ToolFingerprint $folder.FullName) -ne $record.TreeSHA256) { throw 'Tool cache changed.' }
        }
        Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    }
    $row
}
if ($Apply) { Write-Output "Removed $total bytes." }
else { Write-Output "Preview: $total bytes. Use -Apply to remove these outputs." }
