param([switch]$Native, [switch]$Shell, [switch]$UI, [switch]$AllowInteractiveDesktop, [switch]$KeepArtifacts)
$ErrorActionPreference = 'Stop'
if (($Native -or $Shell) -and -not $AllowInteractiveDesktop) {
    throw 'Live desktop tests require -AllowInteractiveDesktop and an explicit agreement that the user is available. Use -UI for isolated checks.'
}
$projectRoot = Split-Path -Parent $PSScriptRoot
$artifacts = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))
$testTemp = Join-Path $artifacts 'test-temp'

function Assert-RegularDirectory([IO.DirectoryInfo]$folder) {
    for ($ancestor = $folder; $null -ne $ancestor; $ancestor = $ancestor.Parent) {
        $ancestor.Refresh()
        if (-not $ancestor.Exists -or ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Expected a regular directory: $($ancestor.FullName)"
        }
    }
}

function New-PrivateDesktopOutput([string]$kind) {
    Assert-RegularDirectory ([IO.DirectoryInfo]::new($artifacts))
    $path = Join-Path $artifacts ("$kind-test-" + [guid]::NewGuid().ToString('N'))
    # No -Force: successful creation is required before this script can clean it.
    $folder = New-Item -Path $path -ItemType Directory
    return [pscustomobject]@{ Path = $path; Created = $folder.CreationTimeUtc; Kind = $kind }
}

function Get-PrivateDesktopCleanup($output) {
    $folder = Get-Item -LiteralPath $output.Path -Force
    $namePattern = '^' + [regex]::Escape($output.Kind) + '-test-[a-f0-9]{32}$'
    if ($folder -isnot [IO.DirectoryInfo] -or $folder.FullName -ne $output.Path -or
        $folder.Parent.FullName -ne $artifacts -or $folder.Name -cnotmatch $namePattern -or
        $folder.CreationTimeUtc -ne $output.Created) {
        throw "Unexpected private desktop output: $($output.Path)"
    }
    Assert-RegularDirectory $folder
    if ($output.Kind -eq 'native') {
        $reportName = 'native-probe.json'
        $rootFiles = @($reportName, 'bootstrap-result.json', 'inline-rename-trace.json', 'surface-order.txt')
        $subfolders = @('files')
        $subfilePattern = '^(keep|renamed)-[0-9]+[.]txt$'
    } else {
        $reportName = 'smoke.json'
        $rootFiles = @($reportName, 'preview.png', 'drag-feedback.log', 'title-interaction.log',
            'client-pixel-preservation.json', 'header-resize-frames.json', 'header-resize-summary.json',
            'live-moving-background.json', 'live-resize-presentation.json', 'minimum-resize-frames.json', 'horizontal-burst.json',
            'native-client-readback.png', 'native-frame-clipping.json', 'native-minimum-tracking.json',
            'native-sizing-frames.json', 'native-surface-contract.json', 'resize-runtime-trace.json',
            'partition-clear-preview.png', 'partition-insertion.png', 'partition-left-resizing.png',
            'partition-long-list.png', 'partition-native-file-insertion.png', 'partition-search-narrow.png',
            'partition-search.png', 'partition-valid-items.png', 'partition.png',
            'ui-refresh-menu-timing.json', 'ui-single-insert.json', 'tab-icons.json',
            'workspace.before-gray-glass.bak', 'workspace.db')
        $subfolders = @('cancelled-retry', 'cancelled-start', 'failed-restore', 'failed-start',
            'lifecycle', 'mixed-dpi', 'tab-icons', 'non-timeout', 'timeout-exhausted', 'timeout-recovery')
        $subfilePattern = '^session-lifecycle[.]log$'
    }
    $files = [Collections.Generic.List[string]]::new()
    $directories = [Collections.Generic.List[string]]::new()
    foreach ($entry in $folder.EnumerateFileSystemInfos()) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Link in private desktop output: $($entry.FullName)"
        }
        if ($entry -is [IO.DirectoryInfo] -and $entry.Name -in $subfolders) {
            foreach ($file in $entry.EnumerateFileSystemInfos()) {
                if ($file -isnot [IO.FileInfo] -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                    $file.Name -notmatch $subfilePattern) {
                    throw "Unexpected private desktop test file: $($file.FullName)"
                }
                $files.Add($file.FullName)
            }
            $directories.Add($entry.FullName)
        } elseif ($entry -is [IO.FileInfo] -and $entry.Name -in $rootFiles) {
            $files.Add($entry.FullName)
        } else {
            throw "Unexpected private desktop test file: $($entry.FullName)"
        }
    }
    if (-not $files.Contains((Join-Path $folder.FullName $reportName))) {
        throw "Missing private desktop report: $($folder.FullName)"
    }
    $directories.Add($folder.FullName)
    return [pscustomobject]@{ Files = $files; Directories = $directories }
}
New-Item -ItemType Directory -Path $testTemp -Force | Out-Null
. (Join-Path $PSScriptRoot 'tool-cache.ps1')
$dotnetRoot = Split-Path -Parent (Get-ProjectDotNet)
$oldTemp, $oldTmp = $env:TEMP, $env:TMP
$oldDotNetRoot, $oldDotNetRootX64 = $env:DOTNET_ROOT, $env:DOTNET_ROOT_X64
try {
    $env:TEMP = $testTemp
    $env:TMP = $testTemp
    $env:DOTNET_ROOT = $dotnetRoot
    $env:DOTNET_ROOT_X64 = $dotnetRoot
    & (Join-Path $PSScriptRoot 'build.ps1') -Configuration Debug
    $testExe = Join-Path $projectRoot 'tests\Organizer.Tests\bin\Debug\net10.0-windows\Organizer.Tests.exe'
    & $testExe
    if ($LASTEXITCODE -ne 0) { throw 'Core or persistence tests failed.' }
    & (Join-Path $PSScriptRoot 'test-update.ps1')
    & (Join-Path $PSScriptRoot 'test-clean.ps1')
    if ($Native) {
        & $testExe --probe
        if ($LASTEXITCODE -ne 0) { throw 'Desktop catalog probe failed.' }
        & $testExe --host-test (Join-Path $projectRoot 'src\Organizer.Recovery\bin\Debug\net10.0-windows\Organizer.Recovery.exe')
        if ($LASTEXITCODE -ne 0) { throw 'Desktop takeover or recovery test failed.' }
    }
    if ($Shell) {
        & $testExe --shell-test
        if ($LASTEXITCODE -ne 0) { throw 'Shell integration tests failed.' }
    }
    if ($UI) {
        & (Join-Path $PSScriptRoot 'build-native.ps1') -TestExports
        $nativeOutput = New-PrivateDesktopOutput 'native'
        & $testExe --isolated-native $nativeOutput.Path
        if ($LASTEXITCODE -ne 0) { throw "Isolated native Shell test failed; inspect $($nativeOutput.Path)" }
        $uiOutput = New-PrivateDesktopOutput 'ui'
        $appExe = Join-Path $projectRoot 'src\Organizer.App\bin\Debug\net10.0-windows\Organizer.exe'
        & $testExe --isolated-ui $appExe $uiOutput.Path
        if ($LASTEXITCODE -ne 0) { throw "Isolated UI test failed; inspect $($uiOutput.Path) and $($nativeOutput.Path)" }

        if ($KeepArtifacts) {
            Write-Output "Private desktop reports kept in $($nativeOutput.Path) and $($uiOutput.Path)"
        } else {
            try {
                $cleanup = @((Get-PrivateDesktopCleanup $nativeOutput), (Get-PrivateDesktopCleanup $uiOutput))
                # Delete only the validated files and empty directories. A file
                # appearing after validation must not be removed recursively.
                foreach ($plan in $cleanup) {
                    foreach ($file in $plan.Files) { [IO.File]::Delete($file) }
                    foreach ($folder in $plan.Directories) { [IO.Directory]::Delete($folder, $false) }
                }
            } catch {
                Write-Warning "Could not finish cleaning private desktop outputs. See $($nativeOutput.Path) and $($uiOutput.Path). $_"
            }
        }
    }
} finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    if ($null -eq $oldDotNetRoot) { Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue } else { $env:DOTNET_ROOT = $oldDotNetRoot }
    if ($null -eq $oldDotNetRootX64) { Remove-Item Env:DOTNET_ROOT_X64 -ErrorAction SilentlyContinue } else { $env:DOTNET_ROOT_X64 = $oldDotNetRootX64 }
}
