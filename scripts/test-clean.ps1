$ErrorActionPreference = 'Stop'
$artifacts = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'))
$testRoot = Join-Path $artifacts ('cleanup-test-' + [guid]::NewGuid().ToString('N'))
$scripts = Join-Path $testRoot 'scripts'
$package = Join-Path $testRoot 'artifacts\Gexu-0.1.0-win-x64'
$binary = Join-Path $package 'app\Organizer.exe'
$output = Join-Path $testRoot 'src\Organizer.App\bin'
$repository = Join-Path $testRoot 'artifacts\github-gexu\.git'
$clean = Join-Path $scripts 'clean.ps1'
$resolve = Join-Path $scripts 'resolve-package.ps1'
try {
    foreach ($path in @($scripts, (Split-Path -Parent $binary), $output, $repository)) {
        New-Item -ItemType Directory -Path $path -Force | Out-Null
    }
    foreach ($name in @('clean.ps1', 'resolve-package.ps1', 'tool-cache.ps1')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $scripts
    }
    Set-Content -LiteralPath (Join-Path $testRoot 'Organizer.slnx') -Value '<Solution/>'
    Set-Content -LiteralPath (Join-Path $output 'probe.dll') -Value 'build output'
    Set-Content -LiteralPath $binary -Value 'original'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($package, "$package.zip")
    $hash = (Get-FileHash -LiteralPath "$package.zip").Hash
    Set-Content -LiteralPath "$package.sha256" -Value $hash
    & $clean -Deep | Out-Null
    if (!(Test-Path -LiteralPath $output) -or !(Test-Path -LiteralPath $binary)) { throw 'Preview removed files.' }
    Set-Content -LiteralPath $binary -Value 'modified'
    & $clean -Deep -Apply -WarningAction SilentlyContinue | Out-Null
    if ((Test-Path -LiteralPath $output) -or !(Test-Path -LiteralPath $repository) -or
        (Get-Content -LiteralPath $binary) -ne 'modified') { throw 'Incorrect cleanup scope.' }
    Write-Output 'PASS cleanup is opt-in and protects the repository and same-size release edits'
    Set-Content -LiteralPath $binary -Value 'original'
    & $clean -Deep -Apply | Out-Null
    if (Test-Path -LiteralPath $package) { throw 'Identical expanded package was not cleaned.' }
    Set-Content -LiteralPath "$package.sha256" -Value ('0' * 64)
    $rejected = $false
    try { & $resolve | Out-Null } catch { $rejected = $_.Exception.Message -like '*SHA256 mismatch*' }
    if (!$rejected -or (Test-Path -LiteralPath $package)) { throw 'Unverified archive accepted.' }
    Set-Content -LiteralPath "$package.sha256" -Value $hash
    if ((& $resolve) -ne $package -or (Get-Content -LiteralPath $binary) -ne 'original') { throw 'Restore failed.' }
    Write-Output 'PASS installation rejects a bad checksum and restores a verified ZIP on demand'
} finally {
    if ((Split-Path -Parent $testRoot) -eq $artifacts -and
        (Split-Path -Leaf $testRoot) -match '^cleanup-test-[a-f0-9]{32}$' -and
        (Test-Path -LiteralPath $testRoot) -and (Resolve-Path -LiteralPath $testRoot).Path -eq $testRoot) {
        Remove-Item -LiteralPath $testRoot -Recurse -Force
    }
}
