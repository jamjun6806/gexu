$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assetDirectory = Join-Path (Split-Path -Parent $PSScriptRoot) 'src\Organizer.App\Assets'
function RoundedPath([single]$x, [single]$y, [single]$width, [single]$height, [single]$radius) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $radius * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $width - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $width - $d, $y + $height - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $height - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}
# Deterministic raster export of the geometry in Assets/gexu.svg.
$master = New-Object System.Drawing.Bitmap 1024,1024
$graphics = [System.Drawing.Graphics]::FromImage($master)
try {
    $graphics.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $graphics.ScaleTransform(4,4)
    $base = New-Object System.Drawing.Drawing2D.LinearGradientBrush ([System.Drawing.Point]::new(8,8)),([System.Drawing.Point]::new(248,248)),([System.Drawing.ColorTranslator]::FromHtml('#14B8A6')),([System.Drawing.ColorTranslator]::FromHtml('#2563EB'))
    $white = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#F8FAFC'))
    $mint = New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#99F6E4'))
    try {
        $path = RoundedPath 8 8 240 240 54
        try { $graphics.FillPath($base,$path) } finally { $path.Dispose() }
        foreach ($tile in @(@(56,56,58,144),@(132,56,68,63),@(132,137,68,63))) {
            $path = RoundedPath $tile[0] $tile[1] $tile[2] $tile[3] 13
            try { $graphics.FillPath($(if ($tile[1] -eq 137) { $mint } else { $white }),$path) } finally { $path.Dispose() }
        }
    } finally { $base.Dispose(); $white.Dispose(); $mint.Dispose() }
} finally { $graphics.Dispose() }
$images = @()
try {
    foreach ($size in @(16,20,24,32,40,48,64,128,256)) {
        $bitmap = New-Object System.Drawing.Bitmap $size,$size
        $g = [System.Drawing.Graphics]::FromImage($bitmap)
        $stream = New-Object IO.MemoryStream
        try {
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
            $g.DrawImage($master,[System.Drawing.Rectangle]::new(0,0,$size,$size))
            $bitmap.Save($stream,[System.Drawing.Imaging.ImageFormat]::Png)
            if ($size -eq 256) { $bitmap.Save((Join-Path $assetDirectory 'gexu.png'),[System.Drawing.Imaging.ImageFormat]::Png) }
            $images += [pscustomobject]@{Size=$size;Bytes=$stream.ToArray()}
        } finally { $g.Dispose(); $bitmap.Dispose(); $stream.Dispose() }
    }
    $file = [IO.File]::Create((Join-Path $assetDirectory 'Gexu.ico'))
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
Write-Output ('Icon exported: ' + (Join-Path $assetDirectory 'Gexu.ico'))
