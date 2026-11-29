# Draws the OpenPreview icon (original artwork: a page with an eye on a rounded square) and writes OpenPreview.ico next
# to this script, with PNG images at the sizes Windows asks for.
#   powershell -ExecutionPolicy Bypass -File windows\assets\make-icon.ps1
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function Color([int]$r, [int]$g, [int]$b, [int]$a = 255) { [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }
function Point([float]$x, [float]$y) { New-Object System.Drawing.PointF($x, $y) }

function New-IconPng([int]$size) {
    $bitmap = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform($size / 256.0, $size / 256.0)          # everything below is drawn on a 256 x 256 canvas

    $back = New-RoundedPath 8 8 240 240 54
    $gradient = New-Object System.Drawing.Drawing2D.LinearGradientBrush((Point 0 0), (Point 256 256), (Color 22 166 150), (Color 36 84 176))
    $g.FillPath($gradient, $back)

    # Page with a folded corner.
    $page = New-Object System.Drawing.Drawing2D.GraphicsPath
    $page.AddPolygon([System.Drawing.PointF[]]@((Point 56 40), (Point 160 40), (Point 200 80), (Point 200 216), (Point 56 216)))
    $g.FillPath((New-Object System.Drawing.SolidBrush(Color 255 255 255)), $page)
    $fold = [System.Drawing.PointF[]]@((Point 160 40), (Point 200 80), (Point 160 80))
    $g.FillPolygon((New-Object System.Drawing.SolidBrush(Color 190 208 232)), $fold)

    # Eye.
    $ink = Color 30 62 124
    $eye = New-Object System.Drawing.Drawing2D.GraphicsPath
    $eye.AddBezier((Point 72 142), (Point 100 100), (Point 156 100), (Point 184 142))
    $eye.AddBezier((Point 184 142), (Point 156 184), (Point 100 184), (Point 72 142))
    $eye.CloseFigure()
    $pen = New-Object System.Drawing.Pen($ink, 11)
    $pen.LineJoin = 'Round'
    $g.DrawPath($pen, $eye)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush($ink)), 106, 120, 44, 44)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush(Color 255 255 255)), 131, 127, 12, 12)

    $g.Dispose()
    $stream = New-Object System.IO.MemoryStream
    $bitmap.Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    return , $stream.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = @($sizes | ForEach-Object { , (New-IconPng $_) })

# ICONDIR, one ICONDIRENTRY per image, then the PNG data.
$file = New-Object System.IO.MemoryStream
$writer = New-Object System.IO.BinaryWriter($file)
$writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $byte = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $writer.Write([byte]$byte); $writer.Write([byte]$byte); $writer.Write([byte]0); $writer.Write([byte]0)
    $writer.Write([uint16]1); $writer.Write([uint16]32)
    $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($image in $images) { $writer.Write([byte[]]$image) }
$writer.Flush()
$target = Join-Path $PSScriptRoot 'OpenPreview.ico'
[System.IO.File]::WriteAllBytes($target, $file.ToArray())
if ($env:OPENPREVIEW_ICON_PREVIEW) { [System.IO.File]::WriteAllBytes($env:OPENPREVIEW_ICON_PREVIEW, $images[-1]) }
Write-Host "wrote $target ($($file.Length) bytes)"
