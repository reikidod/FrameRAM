param(
    [string]$Preview = ''
)

Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot '..\src\RamTune\Assets\app.ico'
$dir = Split-Path $out -Parent
if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }

function New-RoundedRectPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    if ($r -lt 0.01) { $path.AddRectangle((New-Object System.Drawing.RectangleF($x, $y, $w, $h))); return $path }
    $d = [single]($r * 2)
    if ($d -gt $w) { $d = $w }
    if ($d -gt $h) { $d = $h }
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-BoltPoints([single]$cx, [single]$cy, [single]$scale) {
    $base = @(
        @(0.585, 0.135),
        @(0.285, 0.545),
        @(0.470, 0.545),
        @(0.395, 0.875),
        @(0.715, 0.430),
        @(0.528, 0.430),
        @(0.640, 0.135)
    )
    $pts = New-Object 'System.Drawing.PointF[]' $base.Count
    for ($i = 0; $i -lt $base.Count; $i++) {
        $x = $cx + ($base[$i][0] - 0.5) * $scale
        $y = $cy + ($base[$i][1] - 0.5) * $scale
        $pts[$i] = New-Object System.Drawing.PointF([single]$x, [single]$y)
    }
    return $pts
}

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # ---- squircle background: deep blue -> electric teal
    $pad = [single]($size * 0.035)
    $w = [single]($size - 2 * $pad)
    $r = [single]($w * 0.285)
    $rect = New-Object System.Drawing.RectangleF($pad, $pad, $w, $w)
    $bgPath = New-RoundedRectPath $pad $pad $w $w $r
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, [System.Drawing.Color]::FromArgb(255, 74, 122, 255), [System.Drawing.Color]::FromArgb(255, 28, 222, 190), 48.0)
    $g.FillPath($grad, $bgPath)

    # highlight + depth inside the squircle
    $oldClip = $g.Clip
    $g.SetClip($bgPath)
    $glowPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $glowPath.AddEllipse([single](-$w * 0.28), [single](-$w * 0.34), [single]($w * 1.05), [single]($w * 1.05))
    $glow = New-Object System.Drawing.Drawing2D.PathGradientBrush($glowPath)
    $glow.CenterColor = [System.Drawing.Color]::FromArgb(78, 255, 255, 255)
    $glow.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 255, 255, 255))
    $g.FillPath($glow, $glowPath)
    $glow.Dispose(); $glowPath.Dispose()

    $shadePath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $shadePath.AddEllipse([single]($w * 0.30), [single]($w * 0.46), [single]($w * 1.05), [single]($w * 0.95))
    $shade = New-Object System.Drawing.Drawing2D.PathGradientBrush($shadePath)
    $shade.CenterColor = [System.Drawing.Color]::FromArgb(70, 6, 16, 44)
    $shade.SurroundColors = @([System.Drawing.Color]::FromArgb(0, 6, 16, 44))
    $g.FillPath($shade, $shadePath)
    $shade.Dispose(); $shadePath.Dispose()
    $g.Clip = $oldClip

    # glass edge
    $edgePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(86, 255, 255, 255), [single]([Math]::Max(1.0, $size * 0.014)))
    $g.DrawPath($edgePen, $bgPath)
    $edgePen.Dispose()

    if ($size -le 24) {
        # Small sizes: bold bolt only — stays readable in taskbar and tray.
        $bolt = New-BoltPoints ([single]($size * 0.5)) ([single]($size * 0.5)) ([single]($size * 0.72))
        $g.FillPolygon([System.Drawing.Brushes]::White, $bolt)
    }
    else {
        # Large sizes: memory chip with pins + lightning bolt inside.
        $u = [single]$size
        $cx = [single]($u * 0.5)
        $cy = [single]($u * 0.505)
        $bw = [single]($u * 0.445)
        $bh = [single]($u * 0.445)
        $br = [single]($u * 0.112)

        # pins (behind the body)
        $pinPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(242, 255, 255, 255), [single]([Math]::Max(1.15, $u * 0.046)))
        $pinPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pinPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $pinLen = [single]($u * 0.082)
        $fracs = @(0.275, 0.5, 0.725)
        foreach ($f in $fracs) {
            $px = [single]($cx + ($f - 0.5) * $bw)
            $py = [single]($cy + ($f - 0.5) * $bh)
            $g.DrawLine($pinPen, $px, [single]($cy - $bh / 2 - $pinLen), $px, [single]($cy - $bh / 2 + $u * 0.01))
            $g.DrawLine($pinPen, $px, [single]($cy + $bh / 2 - $u * 0.01), $px, [single]($cy + $bh / 2 + $pinLen))
            $g.DrawLine($pinPen, [single]($cx - $bw / 2 - $pinLen), $py, [single]($cx - $bw / 2 + $u * 0.01), $py)
            $g.DrawLine($pinPen, [single]($cx + $bw / 2 - $u * 0.01), $py, [single]($cx + $bw / 2 + $pinLen), $py)
        }
        $pinPen.Dispose()

        # chip body
        $bodyPath = New-RoundedRectPath ([single]($cx - $bw / 2)) ([single]($cy - $bh / 2)) $bw $bh $br
        $bodyFill = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(176, 7, 17, 38))
        $g.FillPath($bodyFill, $bodyPath)
        $bodyFill.Dispose()
        $bodyPen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(245, 255, 255, 255), [single]([Math]::Max(1.2, $u * 0.036)))
        $g.DrawPath($bodyPen, $bodyPath)
        $bodyPen.Dispose()
        $bodyPath.Dispose()

        # lightning bolt
        $bolt = New-BoltPoints $cx $cy ([single]($u * 0.50))
        $g.FillPolygon([System.Drawing.Brushes]::White, $bolt)
    }

    $g.Dispose(); $grad.Dispose(); $bgPath.Dispose()
    return $bmp
}

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = @()
$bitmaps = @{}
foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $bitmaps[$s] = $bmp
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $images += ,@($s, $ms.ToArray())
    $ms.Dispose()
}

$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0)
$bw.Write([UInt16]1)
$bw.Write([UInt16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($img in $images) {
    $s = $img[0]; $bytes = $img[1]
    $dim = 0
    if ($s -lt 256) { $dim = $s }
    $bw.Write([byte]$dim)
    $bw.Write([byte]$dim)
    $bw.Write([byte]0)
    $bw.Write([byte]0)
    $bw.Write([UInt16]1)
    $bw.Write([UInt16]32)
    $bw.Write([UInt32]$bytes.Length)
    $bw.Write([UInt32]$offset)
    $offset += $bytes.Length
}
foreach ($img in $images) { $bw.Write($img[1]) }
$bw.Dispose(); $fs.Dispose()
Write-Output "Icon written: $out ($((Get-Item $out).Length) bytes)"

if ($Preview) {
    Add-Type -AssemblyName System.Drawing
    $sheet = New-Object System.Drawing.Bitmap(760, 430, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $sg = [System.Drawing.Graphics]::FromImage($sheet)
    $sg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $sg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $sg.Clear([System.Drawing.Color]::FromArgb(255, 10, 15, 24))
    $font = New-Object System.Drawing.Font('Segoe UI', 9)

    # dark panel: enlarged 256, then 64/48/32/24/16 at actual size
    $sg.DrawImage($bitmaps[256], 24, 20, 180, 180)
    $x = 232
    foreach ($s in @(64, 48, 32, 24, 16)) {
        $sg.DrawImage($bitmaps[$s], $x, 20 + (180 - $s) / 2, $s, $s)
        $sg.DrawString("$s", $font, [System.Drawing.Brushes]::Silver, $x, 208)
        $x += $s + 22
    }
    $sg.DrawString('dark background · 256 (increased), 64, 48, 32, 24, 16 px', $font, [System.Drawing.Brushes]::Gray, 24, 224)

    # light panel
    $lightBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 236, 240, 246))
    $sg.FillRectangle($lightBrush, 0, 252, 760, 178)
    $sg.DrawImage($bitmaps[256], 24, 270, 128, 128)
    $x = 190
    foreach ($s in @(64, 48, 32, 24, 16)) {
        $sg.DrawImage($bitmaps[$s], $x, 270 + (128 - $s) / 2, $s, $s)
        $sg.DrawString("$s", $font, [System.Drawing.Brushes]::DimGray, $x, 404)
        $x += $s + 26
    }
    $sg.DrawString('light background · 256, 64, 48, 32, 24, 16 px', $font, [System.Drawing.Brushes]::DimGray, 580, 400)
    $sg.Dispose(); $font.Dispose(); $lightBrush.Dispose()
    $sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
    $sheet.Dispose()
    Write-Output "Preview written: $Preview"
}

foreach ($b in $bitmaps.Values) { $b.Dispose() }
