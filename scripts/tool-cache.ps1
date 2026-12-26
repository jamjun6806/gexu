# The optional, machine-local cache index pins both compressed and expanded contents.
function Get-LocalToolCache {
    $index = Join-Path (Split-Path -Parent $PSScriptRoot) '.tools\cache.json'
    if (Test-Path -LiteralPath $index -PathType Leaf) {
        Get-Content -LiteralPath $index -Raw -Encoding UTF8 | ConvertFrom-Json
    }
}

function Get-OfflineFeed {
    $local = Join-Path (Split-Path -Parent $PSScriptRoot) '.tools\offline-packages'
    if (Test-Path -LiteralPath $local -PathType Container) { return Get-Item -LiteralPath $local }
    $cache = Get-LocalToolCache
    if (!$cache.Feed -or !(Test-Path -LiteralPath $cache.Feed -PathType Container)) { return }
    $feed = Get-Item -LiteralPath $cache.Feed
    $packages = @($feed.EnumerateFiles('*.nupkg'))
    if ($packages.Count -ne $cache.Packages.Count) { throw 'Unexpected offline feed contents.' }
    foreach ($package in $packages) {
        $expected = $cache.Packages | Where-Object Name -eq $package.Name
        if ((Get-FileHash -LiteralPath $package.FullName).Hash -ne $expected.SHA256) { throw 'Offline feed hash mismatch.' }
    }
    return $feed
}

function Get-ToolFingerprint([string]$Directory) {
    $root = [IO.DirectoryInfo]::new($Directory)
    $paths = [Collections.Generic.List[string]]::new()
    $pending = [Collections.Generic.Stack[IO.DirectoryInfo]]::new()
    $pending.Push($root)
    while ($pending.Count) {
        foreach ($entry in $pending.Pop().EnumerateFileSystemInfos()) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Link in tool: $entry" }
            if ($entry -is [IO.DirectoryInfo]) { $pending.Push($entry) }
            else { $paths.Add($entry.FullName) }
        }
    }
    $paths.Sort([StringComparer]::Ordinal)
    $sha = [Security.Cryptography.SHA256]::Create()
    $list = [Text.StringBuilder]::new()
    try {
        foreach ($path in $paths) {
            $stream = [IO.File]::OpenRead($path)
            try { $digest = [BitConverter]::ToString($sha.ComputeHash($stream)) }
            finally { $stream.Dispose() }
            [void]$list.Append($digest).Append($path.Substring($root.FullName.Length)).Append([char]10)
        }
        [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($list.ToString()))).Replace('-', '')
    } finally { $sha.Dispose() }
}

function Get-CachedTool([ValidateSet('dotnet','zig-x86_64-windows-0.15.2','diagnostics')][string]$Name) {
    $cache = Get-LocalToolCache
    $record = $cache.Tools.$Name
    if (!$record -or !(Test-Path -LiteralPath $record.Path -PathType Leaf)) { return }
    if ((Get-FileHash -LiteralPath $record.Path).Hash -ne $record.SHA256) { throw "Damaged offline archive: $Name" }
    return $record
}

function Restore-CachedTool([string]$Name) {
    $tools = Join-Path (Split-Path -Parent $PSScriptRoot) '.tools'
    $target = Join-Path $tools $Name
    if (Test-Path -LiteralPath $target) { return }
    $record = Get-CachedTool $Name
    if (!$record) { return }
    if ((Get-Item -LiteralPath $tools -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Invalid .tools directory.' }
    $temp = Join-Path $tools ('restore-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $temp | Out-Null
    & "$env:WINDIR\System32\tar.exe" -xf $record.Path -C $temp
    if ($LASTEXITCODE -ne 0) { throw "Could not restore $Name from cache." }
    $expanded = Join-Path $temp $Name
    if ((Get-ToolFingerprint $expanded) -ne $record.TreeSHA256) { throw "Restored files differ: $Name" }
    [IO.Directory]::Move($expanded, $target)
    [IO.Directory]::Delete($temp, $false)
}

function Get-ProjectDotNet {
    $root = Split-Path -Parent $PSScriptRoot
    $local = Join-Path $root '.tools\dotnet\dotnet.exe'
    $env:DOTNET_CLI_HOME = Join-Path $root '.tools\cli-home'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    if (!(Test-Path -LiteralPath $local)) {
        $system = Get-Command dotnet.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($system -and (& $system.Source --list-sdks | Where-Object { $_ -match '^10\.0\.4(?:0[2-9]|[1-9]\d) ' })) {
            return $system.Source
        }
        Restore-CachedTool dotnet
    }
    if (!(Test-Path -LiteralPath $local)) { throw 'Install the SDK specified by global.json or restore the local SDK cache.' }
    return $local
}
