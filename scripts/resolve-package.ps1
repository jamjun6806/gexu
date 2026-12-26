# Expand the checked ZIP on demand. A partial extraction never becomes the live package.
$ErrorActionPreference = 'Stop'
$artifacts = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'
$package = Join-Path $artifacts 'Gexu-0.1.0-win-x64'
if (-not (Test-Path -LiteralPath $package)) {
    $zip = "$package.zip"
    if (-not (Test-Path -LiteralPath $zip) -or -not (Test-Path -LiteralPath "$package.sha256")) {
        throw 'Run scripts/package.ps1 before installing or staging an update.'
    }
    $expected = ((Get-Content -LiteralPath "$package.sha256" -Raw) -split '\s+')[0]
    if ($expected -notmatch '^[a-fA-F0-9]{64}$' -or (Get-FileHash -LiteralPath $zip).Hash -ne $expected) {
        throw 'Package SHA256 mismatch. Rebuild before installing.'
    }
    $temp = Join-Path $artifacts ('unpack-' + [guid]::NewGuid().ToString('N'))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $temp)
    if (-not (Test-Path -LiteralPath (Join-Path $temp 'app\Organizer.exe') -PathType Leaf)) {
        throw 'Package is missing Organizer.exe.'
    }
    [IO.Directory]::Move($temp, $package)
}
Write-Output $package
