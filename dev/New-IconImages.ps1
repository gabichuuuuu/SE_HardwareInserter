#Requires -Version 5.1
<#
.SYNOPSIS
    Genera el icono del add-in: PNG del botón y del panel, e .ico del instalador y de la DLL.

.DESCRIPTION
    Dibuja un tornillo de cabeza hexagonal con un distintivo naranja «+». Los archivos
    generados se versionan en src/SE_HardwareInserter.AddIn/Resources/Icons y los usa
    NativeResources.targets al compilar; si cambia el dibujo, ejecuta este script y versiona
    el resultado. Solo Windows (System.Drawing).
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src\SE_HardwareInserter.AddIn\Resources\Icons')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null

function New-Pt([double]$x, [double]$y, [double]$k) {
    New-Object System.Drawing.PointF ([float]($x * $k)), ([float]($y * $k))
}

function New-IconBitmap([int]$size) {
    # Lienzo lógico de 100 x 100. Por debajo de 28 px se simplifica: sin rosca ni aristas,
    # cabeza más alta y distintivo algo menor, para que se lea a 16 px.
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $size / 100.0
    $small = $size -lt 28
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 38, 50, 62)), ([float][Math]::Max(1.0, $size / 24.0))
    $pen.LineJoin = 'Round'

    # Vástago con degradado de acero.
    $shankRect = New-Object System.Drawing.RectangleF ([float](33 * $k)), ([float](30 * $k)), ([float](26 * $k)), ([float](58 * $k))
    $steel = New-Object System.Drawing.Drawing2D.LinearGradientBrush $shankRect, ([System.Drawing.Color]::Black), ([System.Drawing.Color]::White), 0.0
    $steelBlend = New-Object System.Drawing.Drawing2D.ColorBlend 3
    $steelBlend.Colors = @(
        [System.Drawing.Color]::FromArgb(255, 104, 120, 134),
        [System.Drawing.Color]::FromArgb(255, 214, 222, 229),
        [System.Drawing.Color]::FromArgb(255, 120, 136, 150))
    $steelBlend.Positions = @([float]0, [float]0.45, [float]1)
    $steel.InterpolationColors = $steelBlend
    $shank = New-Object System.Drawing.Drawing2D.GraphicsPath
    $shank.AddPolygon([System.Drawing.PointF[]]@(
            (New-Pt 33 30 $k), (New-Pt 59 30 $k), (New-Pt 59 84 $k),
            (New-Pt 55 90 $k), (New-Pt 37 90 $k), (New-Pt 33 84 $k)))
    $g.FillPath($steel, $shank)
    if (-not $small) {
        $thread = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(200, 60, 74, 88)), ([float][Math]::Max(1.0, $size / 40.0))
        for ($y = 38; $y -le 82; $y += 7) {
            $g.DrawLine($thread, (New-Pt 33 ($y + 3) $k), (New-Pt 59 ($y - 3) $k))
        }
        $thread.Dispose()
    }
    $g.DrawPath($pen, $shank)

    # Cabeza hexagonal vista de lado.
    $top = if ($small) { 8 } else { 12 }
    $head = New-Object System.Drawing.Drawing2D.GraphicsPath
    $head.AddPolygon([System.Drawing.PointF[]]@(
            (New-Pt 18 $top $k), (New-Pt 74 $top $k), (New-Pt 78 ($top + 4) $k),
            (New-Pt 78 30 $k), (New-Pt 14 30 $k), (New-Pt 14 ($top + 4) $k)))
    $headRect = New-Object System.Drawing.RectangleF ([float](14 * $k)), ([float]($top * $k)), ([float](64 * $k)), ([float]((30 - $top) * $k))
    $headBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $headRect, ([System.Drawing.Color]::Black), ([System.Drawing.Color]::White), 0.0
    $headBlend = New-Object System.Drawing.Drawing2D.ColorBlend 4
    $headBlend.Colors = @(
        [System.Drawing.Color]::FromArgb(255, 70, 104, 140),
        [System.Drawing.Color]::FromArgb(255, 92, 136, 180),
        [System.Drawing.Color]::FromArgb(255, 150, 190, 226),
        [System.Drawing.Color]::FromArgb(255, 78, 116, 156))
    $headBlend.Positions = @([float]0, [float]0.3, [float]0.62, [float]1)
    $headBrush.InterpolationColors = $headBlend
    $g.FillPath($headBrush, $head)
    if (-not $small) {
        $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(170, 38, 50, 62)), ([float][Math]::Max(1.0, $size / 48.0))
        $g.DrawLine($edge, (New-Pt 30 15 $k), (New-Pt 30 29 $k))
        $g.DrawLine($edge, (New-Pt 62 15 $k), (New-Pt 62 29 $k))
        $edge.Dispose()
    }
    $g.DrawPath($pen, $head)

    # Distintivo naranja «+» con un aro blanco que lo separa del tornillo.
    $cx = 76; $cy = 76; $r = if ($small) { 19 } else { 21 }
    $ring = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::White)
    $g.FillEllipse($ring, [float](($cx - $r - 4) * $k), [float](($cy - $r - 4) * $k), [float](2 * ($r + 4) * $k), [float](2 * ($r + 4) * $k))
    $orange = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 236, 122, 28))
    $g.FillEllipse($orange, [float](($cx - $r) * $k), [float](($cy - $r) * $k), [float](2 * $r * $k), [float](2 * $r * $k))
    $plus = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), ([float][Math]::Max(1.6, 8 * $k))
    $g.DrawLine($plus, (New-Pt ($cx - 12) $cy $k), (New-Pt ($cx + 12) $cy $k))
    $g.DrawLine($plus, (New-Pt $cx ($cy - 12) $k), (New-Pt $cx ($cy + 12) $k))

    foreach ($o in @($pen, $steel, $shank, $head, $headBrush, $ring, $orange, $plus)) { $o.Dispose() }
    $g.Dispose()
    return $bmp
}

function Get-PngBytes([System.Drawing.Bitmap]$bmp) {
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return $ms.ToArray()
}

function Get-IconDibBytes([System.Drawing.Bitmap]$bmp) {
    # Entrada de .ico en formato DIB: BITMAPINFOHEADER con alto doble, píxeles BGRA de abajo
    # arriba y máscara AND (1 bpp) vacía, porque el canal alfa ya da la transparencia.
    $w = $bmp.Width; $h = $bmp.Height
    $ms = New-Object IO.MemoryStream
    $bw = New-Object IO.BinaryWriter $ms
    $maskStride = [int]([Math]::Ceiling($w / 32.0) * 4)
    $bw.Write([int]40); $bw.Write([int]$w); $bw.Write([int]($h * 2)); $bw.Write([int16]1); $bw.Write([int16]32)
    $bw.Write([int]0); $bw.Write([int]($w * $h * 4 + $maskStride * $h)); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0); $bw.Write([int]0)
    for ($y = $h - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B); $bw.Write([byte]$c.G); $bw.Write([byte]$c.R); $bw.Write([byte]$c.A)
        }
    }
    $bw.Write((New-Object byte[] ($maskStride * $h)))
    $bw.Flush()
    return $ms.ToArray()
}

# Botón de la ribbon (16 y 32 px) y pestaña del panel acoplable (20 px).
foreach ($size in 16, 20, 32) {
    $bmp = New-IconBitmap $size
    [IO.File]::WriteAllBytes((Join-Path $OutputDirectory "insert-$size.png"), (Get-PngBytes $bmp))
    $bmp.Dispose()
}

# .ico: 16-48 px en DIB y 256 px en PNG, como espera Windows.
$entries = foreach ($size in 16, 24, 32, 48, 256) {
    $bmp = New-IconBitmap $size
    $data = if ($size -eq 256) { Get-PngBytes $bmp } else { Get-IconDibBytes $bmp }
    $bmp.Dispose()
    [pscustomobject]@{ Size = $size; Data = [byte[]]$data }
}
$ico = New-Object IO.MemoryStream
$iw = New-Object IO.BinaryWriter $ico
$iw.Write([uint16]0); $iw.Write([uint16]1); $iw.Write([uint16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($e in $entries) {
    $dim = if ($e.Size -ge 256) { 0 } else { $e.Size }
    $iw.Write([byte]$dim); $iw.Write([byte]$dim); $iw.Write([byte]0); $iw.Write([byte]0)
    $iw.Write([uint16]1); $iw.Write([uint16]32); $iw.Write([int]$e.Data.Length); $iw.Write([int]$offset)
    $offset += $e.Data.Length
}
foreach ($e in $entries) { $iw.Write($e.Data) }
$iw.Flush()
[IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'SE_HardwareInserter.ico'), $ico.ToArray())

Get-ChildItem -LiteralPath $OutputDirectory | Select-Object Name, Length
