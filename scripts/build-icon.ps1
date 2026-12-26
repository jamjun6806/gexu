$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assetDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Organizer.App\Assets'
$masterPath = Join-Path $assetDirectory 'gexu.png'
if (-not (Test-Path -LiteralPath $masterPath)) {
    throw "Master icon PNG not found: $masterPath"
}
# Export multi-size Windows ICO from the authoritative 512x512 transparent RGBA master (Assets/gexu.png).
$master = [System.Drawing.Bitmap]::FromFile($masterPath)
$images = @()
try {
    foreach ($size in @(16, 20, 24, 32, 40, 48, 64, 128, 256)) {
        $bitmap = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bitmap)
        $stream = New-Object IO.MemoryStream
        try {
            $g.Clear([System.Drawing.Color]::Transparent)
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $g.DrawImage($master, [System.Drawing.Rectangle]::new(0, 0, $size, $size))
            $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
            $images += [pscustomobject]@{ Size = $size; Bytes = $stream.ToArray() }
        } finally { $g.Dispose(); $bitmap.Dispose(); $stream.Dispose() }
    }
    $icoPath = Join-Path $assetDirectory 'Gexu.ico'
    $file = [IO.File]::Create($icoPath)
    $writer = New-Object IO.BinaryWriter $file
    try {
        $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$images.Count)
        $offset = 6 + 16 * $images.Count
        foreach ($item in $images) {
            $dimension = if ($item.Size -eq 256) { 0 } else { $item.Size }
            $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
            $writer.Write([byte]0); $writer.Write([byte]0); $writer.Write([uint16]1); $writer.Write([uint16]32)
            $writer.Write([uint32]$item.Bytes.Length); $writer.Write([uint32]$offset)
            $offset += $item.Bytes.Length
        }
        foreach ($item in $images) { $writer.Write([byte[]]$item.Bytes) }
    } finally { $writer.Dispose(); $file.Dispose() }
} finally { $master.Dispose() }
Write-Output ('Icon exported from gexu.png: ' + (Join-Path $assetDirectory 'Gexu.ico'))
