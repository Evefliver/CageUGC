[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot '../src/CageUGC/Assets')
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
[IO.Directory]::CreateDirectory($Destination) | Out-Null
$Destination = [IO.Path]::GetFullPath($Destination)

function New-IconFrame([int]$size) {
    $scale = 4
    $bitmap = [Drawing.Bitmap]::new($size * $scale, $size * $scale, 'Format32bppArgb')
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $tile = [Drawing.Drawing2D.GraphicsPath]::new()
    $glyph = [Drawing.Drawing2D.GraphicsPath]::new()
    $gradient = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.RectangleF]::new(10, 10, 236, 236),
        [Drawing.Color]::FromArgb(51, 131, 223),
        [Drawing.Color]::FromArgb(20, 69, 148),
        [Drawing.Drawing2D.LinearGradientMode]::ForwardDiagonal
    )
    $rim = [Drawing.Pen]::new([Drawing.Color]::FromArgb(120, 145, 190, 244), 3)
    $white = [Drawing.Pen]::new([Drawing.Color]::FromArgb(250, 253, 255), 22)
    $bar = [Drawing.Pen]::new([Drawing.Color]::FromArgb(194, 222, 255), 20)
    $frame = [Drawing.Bitmap]::new($size, $size, 'Format32bppArgb')
    $resampler = [Drawing.Graphics]::FromImage($frame)
    $bytes = [IO.MemoryStream]::new()
    try {
        $graphics.SmoothingMode = 'AntiAlias'
        $graphics.PixelOffsetMode = 'HighQuality'
        $graphics.CompositingQuality = 'HighQuality'
        $factor = [single]($bitmap.Width / 256)
        $graphics.ScaleTransform($factor, $factor)

        $tile.AddArc(10, 10, 116, 116, 180, 90)
        $tile.AddArc(130, 10, 116, 116, 270, 90)
        $tile.AddArc(130, 130, 116, 116, 0, 90)
        $tile.AddArc(10, 130, 116, 116, 90, 90)
        $tile.CloseFigure()
        $graphics.FillPath($gradient, $tile)
        $graphics.DrawPath($rim, $tile)

        # Open C and a separate rail share the geometry of the in-app mark.
        $glyph.AddLine(181, 75, 101, 75)
        $glyph.AddArc(68, 75, 66, 64, 270, -90)
        $glyph.AddLine(68, 107, 68, 149)
        $glyph.AddArc(68, 117, 66, 64, 180, -90)
        $glyph.AddLine(101, 181, 181, 181)
        $white.StartCap = $white.EndCap = 'Round'
        $bar.StartCap = $bar.EndCap = 'Round'
        $graphics.DrawPath($white, $glyph)
        $graphics.DrawLine($bar, 135, 128, 182, 128)

        $resampler.InterpolationMode = 'HighQualityBicubic'
        $resampler.PixelOffsetMode = 'Half'
        $resampler.DrawImage($bitmap, 0, 0, $size, $size)
        $frame.Save($bytes, [Drawing.Imaging.ImageFormat]::Png)
        return ,$bytes.ToArray()
    }
    finally {
        foreach ($resource in @($bytes, $resampler, $frame, $bar, $white, $rim, $gradient, $glyph, $tile, $graphics, $bitmap)) {
            $resource.Dispose()
        }
    }
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$frames = [System.Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $frames.Add((New-IconFrame $size))
}
[IO.File]::WriteAllBytes((Join-Path $Destination 'CageUGC.png'), $frames[$frames.Count - 1])

$icon = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($icon)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $dimension = if ($sizes[$i] -eq 256) { 0 } else { $sizes[$i] }
        $writer.Write([byte]$dimension)
        $writer.Write([byte]$dimension)
        $writer.Write([byte]0)
        $writer.Write([byte]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length)
        $writer.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame) }
    $writer.Flush()
    [IO.File]::WriteAllBytes((Join-Path $Destination 'CageUGC.ico'), $icon.ToArray())
}
finally { $writer.Dispose() }
