# Usage: powershell -ExecutionPolicy Bypass -File build/make-icon.ps1 -OutIco launcher/M12.Bootstrapper/icon.ico -OutPng docs/img/magnos-icon-256.png
param([string]$OutIco, [string]$OutPng)
# The Magnos launcher icon, drawn from the flat mark's geometry (docs/img/magnos-mark-dark.svg:
# viewBox 128x96) on a dark rounded square: GDI+, one PNG per size, packed into one .ico.
Add-Type -AssemblyName System.Drawing

function New-IconPng([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # background: rounded square, the logo's navy
    $r = [single]($s * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $w = [single]($s - 1)
    $path.AddArc(0, 0, $d, $d, 180, 90)
    $path.AddArc($w - $d, 0, $d, $d, 270, 90)
    $path.AddArc($w - $d, $w - $d, $d, $d, 0, 90)
    $path.AddArc(0, $w - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $bg = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 11, 16, 32))
    $g.FillPath($bg, $path)

    # the mark (128 x 96 units) scaled to 84% of the width, centred
    # small sizes: the mark a little larger, the ring's back half left out (it blurs into the M)
    $fill = if ($s -le 24) { 0.94 } else { 0.84 }
    $k = [single]($s * $fill / 128.0)
    $ox = [single](($s - 128 * $k) / 2)
    $oy = [single](($s - 96 * $k) / 2 + $s * 0.02)
    $g.TranslateTransform($ox, $oy)
    $g.ScaleTransform($k, $k)

    $blue = [System.Drawing.Color]::FromArgb(255, 47, 140, 255)
    $silver = [System.Drawing.Color]::FromArgb(255, 229, 231, 235)
    # thin lines stay at least ~1.3 px at small sizes
    $ringW = [single]([Math]::Max(5.0, 1.3 / $k))
    $mW = [single]([Math]::Max(15.0, 2.0 / $k))
    $ring = New-Object System.Drawing.Pen($blue, $ringW)
    $ring.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $ring.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
    $m = New-Object System.Drawing.Pen($silver, $mW)
    $m.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
    $m.StartCap = [System.Drawing.Drawing2D.LineCap]::Square
    $m.EndCap = [System.Drawing.Drawing2D.LineCap]::Square

    $ellipse = New-Object System.Drawing.RectangleF(14, 37, 104, 30)
    $state = $g.Save()
    $g.TranslateTransform(66, 52); $g.RotateTransform(-16); $g.TranslateTransform(-66, -52)
    if ($s -gt 24) { $g.DrawArc($ring, $ellipse, 180, 180) }  # back half (above): behind the M
    $g.Restore($state)

    $state = $g.Save()
    $g.SetClip((New-Object System.Drawing.RectangleF(0, 0, 128, 78)))   # flat feet
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(16, 84)), (New-Object System.Drawing.PointF(40, 22)),
        (New-Object System.Drawing.PointF(64, 66)), (New-Object System.Drawing.PointF(88, 22)),
        (New-Object System.Drawing.PointF(112, 84)))
    $g.DrawLines($m, $pts)
    $g.Restore($state)

    $state = $g.Save()
    $g.TranslateTransform(66, 52); $g.RotateTransform(-16); $g.TranslateTransform(-66, -52)
    $g.DrawArc($ring, $ellipse, 0, 180)                   # front half (below): over the M
    $g.Restore($state)

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256 -and $OutPng) { $bmp.Save($OutPng, [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 96, 128, 256)
$images = @()
foreach ($s in $sizes) { $images += ,(New-IconPng $s) }

# ICO: header, one 16-byte entry per image, then the PNG data (Vista+ PNG entries)
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($out)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $images[$i].Length
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset)
    $offset += $len
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Flush()
[System.IO.File]::WriteAllBytes($OutIco, $out.ToArray())
"wrote $OutIco ($($out.Length) bytes, sizes $($sizes -join ','))"
