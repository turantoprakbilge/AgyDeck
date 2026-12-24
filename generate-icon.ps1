$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$pngOut = Join-Path $dir 'agydeck-256.png'
$icoOut = Join-Path $dir 'agydeck.ico'

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [float]$size / 256.0

    # Rounded ink badge with subtle warm paper border
    $pad = 14.0 * $s
    $w = 228.0 * $s
    $rad = 56.0 * $s
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $rad * 2.0
    $path.AddArc($pad, $pad, $d, $d, 180, 90)
    $path.AddArc($pad + $w - $d, $pad, $d, $d, 270, 90)
    $path.AddArc($pad + $w - $d, $pad + $w - $d, $d, $d, 0, 90)
    $path.AddArc($pad, $pad + $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $bgBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($size, $size)),
        [System.Drawing.Color]::FromArgb(255, 34, 32, 29),
        [System.Drawing.Color]::FromArgb(255, 18, 17, 15)
    )
    $g.FillPath($bgBrush, $path)

    # Subtle inner warm hairline
    $borderPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(72, 242, 238, 228), [Math]::Max(1.0, 4.0 * $s))
    $g.DrawPath($borderPen, $path)

    # Subtle warm radial sheen top-left
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse(20 * $s, 14 * $s, 170 * $s, 140 * $s)
    $pgb = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $pgb.CenterColor = [System.Drawing.Color]::FromArgb(32, 247, 244, 236)
    $pgb.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 247, 244, 236))
    $g.SetClip($path)
    $g.FillPath($pgb, $glowPath)
    $g.ResetClip()

    # Stylized symmetrical paperclip loop tilted gently (broadsheet cream wire)
    $state = $g.Save()
    $g.TranslateTransform(118 * $s, 134 * $s)
    $g.RotateTransform(-14.0)

    $clipPenShadow = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(95, 0, 0, 0), [Math]::Max(2.0, 12.5 * $s))
    $clipPenShadow.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $clipPenShadow.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $clipPenShadow.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $clipPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 245, 241, 232), [Math]::Max(1.6, 10.2 * $s))
    $clipPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $clipPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $clipPen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round

    $clipPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $clipPath.AddLine(-36 * $s, -18 * $s, -36 * $s, 42 * $s)
    $clipPath.AddArc(-36 * $s, 6 * $s, 72 * $s, 72 * $s, 180, -180)
    $clipPath.AddLine(36 * $s, 42 * $s, 36 * $s, -50 * $s)
    $clipPath.AddArc(-20 * $s, -78 * $s, 56 * $s, 56 * $s, 0, -180)
    $clipPath.AddLine(-20 * $s, -50 * $s, -20 * $s, 36 * $s)
    $clipPath.AddArc(-20 * $s, 16 * $s, 38 * $s, 38 * $s, 180, -180)
    $clipPath.AddLine(18 * $s, 35 * $s, 18 * $s, -30 * $s)

    $g.TranslateTransform(3 * $s, 5 * $s)
    $g.DrawPath($clipPenShadow, $clipPath)
    $g.TranslateTransform(-3 * $s, -5 * $s)
    $g.DrawPath($clipPen, $clipPath)

    # Expressive little eyes cleanly sitting across the middle wire!
    if ($size -ge 24) {
        $eyeOutline = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 24, 22, 19), [Math]::Max(1.0, 3.5 * $s))
        $eyeBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 21, 20, 18))
        $eyeWhite = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 255, 255, 255))
        $g.FillEllipse($eyeWhite, -28 * $s, -26 * $s, 26 * $s, 29 * $s)
        $g.DrawEllipse($eyeOutline, -28 * $s, -26 * $s, 26 * $s, 29 * $s)
        $g.FillEllipse($eyeWhite, 4 * $s, -26 * $s, 26 * $s, 29 * $s)
        $g.DrawEllipse($eyeOutline, 4 * $s, -26 * $s, 26 * $s, 29 * $s)
        $g.FillEllipse($eyeBrush, -16 * $s, -18 * $s, 12 * $s, 14 * $s)
        $g.FillEllipse($eyeBrush, 16 * $s, -18 * $s, 12 * $s, 14 * $s)
        # Eye sparkle
        $g.FillEllipse($eyeWhite, -10 * $s, -17 * $s, 4.5 * $s, 4.5 * $s)
        $g.FillEllipse($eyeWhite, 22 * $s, -17 * $s, 4.5 * $s, 4.5 * $s)
        $eyeOutline.Dispose()
        $eyeBrush.Dispose()
        $eyeWhite.Dispose()
    }

    $g.Restore($state)

    # Terracotta curved 4-point Antigravity spark top-right
    $spark = New-Object System.Drawing.Drawing2D.GraphicsPath
    $cx = 188.0 * $s
    $cy = 68.0 * $s
    $r = 35.0 * $s
    $c = 8.0 * $s
    $spark.AddBezier($cx, $cy - $r, $cx, $cy - $c, $cx + $c, $cy, $cx + $r, $cy)
    $spark.AddBezier($cx + $r, $cy, $cx + $c, $cy, $cx, $cy + $c, $cx, $cy + $r)
    $spark.AddBezier($cx, $cy + $r, $cx, $cy + $c, $cx - $c, $cy, $cx - $r, $cy)
    $spark.AddBezier($cx - $r, $cy, $cx - $c, $cy, $cx, $cy - $c, $cx, $cy - $r)
    $spark.CloseFigure()
    $sparkBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 212, 86, 52))
    $g.FillPath($sparkBrush, $spark)

    $sparkBrush.Dispose()
    $spark.Dispose()
    $clipPenShadow.Dispose()
    $clipPen.Dispose()
    $clipPath.Dispose()
    $pgb.Dispose()
    $glowPath.Dispose()
    $borderPen.Dispose()
    $bgBrush.Dispose()
    $path.Dispose()
    $g.Dispose()
    return $bmp
}

$bmp256 = New-IconBitmap 256
$bmp256.Save($pngOut, [System.Drawing.Imaging.ImageFormat]::Png)

# Build multi-size ICO using PNG-encoded frames (standard Vista+ ICO format)
$sizes = @(16, 24, 32, 48, 64, 256)
$frames = @()
foreach ($sz in $sizes) {
    $b = if ($sz -eq 256) { $bmp256 } else { New-IconBitmap $sz }
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $frames += [pscustomobject]@{ Size = $sz; Bytes = $ms.ToArray() }
    $ms.Dispose()
    if ($sz -ne 256) { $b.Dispose() }
}
$bmp256.Dispose()

$fs = New-Object System.IO.FileStream($icoOut, [System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)
# ICONDIR header
$bw.Write([uint16]0)
$bw.Write([uint16]1)
$bw.Write([uint16]$frames.Count)

$offset = 6 + (16 * $frames.Count)
foreach ($f in $frames) {
    $dim = if ($f.Size -ge 256) { [byte]0 } else { [byte]$f.Size }
    $bw.Write($dim)
    $bw.Write($dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]32)
    $bw.Write([uint32]$f.Bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $f.Bytes.Length
}
foreach ($f in $frames) {
    $bw.Write($f.Bytes)
}
$bw.Flush()
$bw.Dispose()
$fs.Dispose()

Write-Host "Generated $pngOut and $icoOut" -ForegroundColor Green
