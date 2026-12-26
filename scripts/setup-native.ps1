$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$version = '0.15.2'
$tools = Join-Path $projectRoot '.tools'
$compiler = Join-Path $tools "zig-x86_64-windows-$version\zig.exe"
. (Join-Path $PSScriptRoot 'tool-cache.ps1')
Restore-CachedTool "zig-x86_64-windows-$version"
if (Test-Path -LiteralPath $compiler) { & $compiler version; exit 0 }
New-Item -ItemType Directory -Path $tools -Force | Out-Null
$metadata = Invoke-RestMethod 'https://ziglang.org/download/index.json'
$package = $metadata.$version.'x86_64-windows'
if (-not $package -or $package.tarball -notlike 'https://ziglang.org/*') { throw 'Official compiler package not found.' }
$archive = Join-Path $tools "zig-$version.zip"
try {
    Invoke-WebRequest -Uri $package.tarball -OutFile $archive -UseBasicParsing
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $package.shasum) { throw 'Compiler SHA256 mismatch.' }
    Expand-Archive -LiteralPath $archive -DestinationPath $tools -Force
    & $compiler version
    if ($LASTEXITCODE -ne 0) { throw 'Compiler did not start.' }
} finally { if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive } }
