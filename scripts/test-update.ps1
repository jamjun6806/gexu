$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$artifacts = [IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))
$testRoot = [IO.Path]::GetFullPath((Join-Path $artifacts ('update-test-' + [guid]::NewGuid().ToString('N'))))
if (-not $testRoot.StartsWith($artifacts + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid test directory.' }
New-Item -ItemType Directory -Path (Join-Path $testRoot 'data\Desktop') -Force | Out-Null
$windowsPowerShell = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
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
    New-Item -ItemType Directory -Path $pending | Out-Null
    Set-Content -LiteralPath $payload -Value 'corrupt application'
    $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $pending 'ready.json') -Encoding UTF8
    & $windowsPowerShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File (Join-Path $testRoot 'Launch.ps1') -UpdateOnly
    if ($LASTEXITCODE -eq 0 -or (Get-Content -LiteralPath $binary -Raw).Trim() -ne 'new application') { throw 'Corrupt payload was not rejected safely.' }
    Write-Output 'PASS corrupt update is rejected before existing binaries are changed'
    Copy-Item -LiteralPath (Join-Path $projectRoot 'installer\Launch.vbs') -Destination $testRoot
    $marker = Join-Path $testRoot 'hidden-launch-ok.txt'
    Set-Content -LiteralPath (Join-Path $testRoot 'Launch.ps1') -Value 'Set-Content -LiteralPath (Join-Path $PSScriptRoot "hidden-launch-ok.txt") -Value "OK"' -Encoding UTF8
    & (Join-Path $env:WINDIR 'System32\wscript.exe') //B //Nologo (Join-Path $testRoot 'Launch.vbs')
    $deadline = [DateTime]::UtcNow.AddSeconds(8)
    while (-not (Test-Path -LiteralPath $marker) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (-not (Test-Path -LiteralPath $marker)) { throw 'Hidden launcher could not start its isolated script.' }
    Write-Output 'PASS shortcut launcher starts a hidden script without opening the application'
} finally { Remove-Item -LiteralPath $testRoot -Recurse -Force }
