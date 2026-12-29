# Draws the Majlis mark: a flat front view of a Bedouin tent (bait al-sha'r) at dusk,
# with the doorway lit, and writes app.ico (all sizes) and wwwroot\mark.png (256 px).
param(
    [string]$Out = "$PSScriptRoot\..\src\Majlis\app.ico",
    [string]$PngOut = "$PSScriptRoot\..\src\Majlis\wwwroot\mark.png",
    [string]$Preview = ''
)
Add-Type -AssemblyName System.Drawing

function New-Mark([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = [double]$size
    $hex = { param($h) [System.Drawing.ColorTranslator]::FromHtml($h) }
    $coffee = & $hex '#241A14'
    $saffron = & $hex '#E9A23B'
    $dusk = & $hex '#C9782E'
    $madder = & $hex '#B4412F'
    $wool = & $hex '#EDE3D3'
    $P = { param($x, $y) New-Object System.Drawing.PointF ([float]($x * $s)), ([float]($y * $s)) }

    # sky tile: saffron at the top, deeper toward the ground
    $r = $s * 0.22
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tile.AddArc(0, 0, $r, $r, 180, 90); $tile.AddArc($s - $r - 1, 0, $r, $r, 270, 90)
    $tile.AddArc($s - $r - 1, $s - $r - 1, $r, $r, 0, 90); $tile.AddArc(0, $s - $r - 1, $r, $r, 90, 90)
    $tile.CloseFigure()
    $sky = New-Object System.Drawing.Drawing2D.LinearGradientBrush ((& $P 0 0), (& $P 0 1), $saffron, $dusk)
    $g.FillPath($sky, $tile)
    $g.SetClip($tile)

    # ground
    $g.FillRectangle((New-Object System.Drawing.SolidBrush $coffee), 0, [float]($s * 0.80), [float]$s, [float]($s * 0.2))

    # guy ropes from the outer poles to the ground
    if ($size -ge 48) {
        $rope = New-Object System.Drawing.Pen $coffee, ([float][Math]::Max(1, $s * 0.016))
        $g.DrawLine($rope, (& $P 0.27 0.43), (& $P 0.05 0.80))
        $g.DrawLine($rope, (& $P 0.73 0.43), (& $P 0.95 0.80))
    }

    # the tent: a long low roof held up by three poles, sagging between them
    $tent = New-Object System.Drawing.Drawing2D.GraphicsPath
    $tent.AddLine((& $P 0.10 0.81), (& $P 0.27 0.42))
    $tent.AddBezier((& $P 0.27 0.42), (& $P 0.33 0.47), (& $P 0.42 0.47), (& $P 0.50 0.31))
    $tent.AddBezier((& $P 0.50 0.31), (& $P 0.58 0.47), (& $P 0.67 0.47), (& $P 0.73 0.42))
    $tent.AddLine((& $P 0.73 0.42), (& $P 0.90 0.81))
    $tent.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush $coffee), $tent)

    # a Sadu band woven along the front of the roof
    if ($size -ge 64) {
        $g.SetClip($tent, [System.Drawing.Drawing2D.CombineMode]::Intersect)
        $y0 = 0.555; $h = 0.065
        $g.FillRectangle((New-Object System.Drawing.SolidBrush $madder), 0, [float]($s * $y0), [float]$s, [float]($s * $h))
        $teeth = 14
        for ($i = 0; $i -lt $teeth; $i++) {
            $x = 0.08 + $i * (0.84 / $teeth); $w = 0.84 / $teeth
            $tri = [System.Drawing.PointF[]]@((& $P $x ($y0 + $h)), (& $P ($x + $w / 2) ($y0 + 0.012)), (& $P ($x + $w) ($y0 + $h)))
            $g.FillPolygon((New-Object System.Drawing.SolidBrush $wool), $tri)
        }
        $g.SetClip($tile)
    }

    # the open doorway, lit from inside
    $door = [System.Drawing.PointF[]]@((& $P 0.40 0.81), (& $P 0.43 0.62), (& $P 0.57 0.62), (& $P 0.60 0.81))
    $g.FillPolygon((New-Object System.Drawing.SolidBrush $saffron), $door)
    if ($size -ge 32) {
        # the fire in the majlis
        $flame = New-Object System.Drawing.Drawing2D.GraphicsPath
        $flame.AddBezier((& $P 0.50 0.67), (& $P 0.53 0.72), (& $P 0.54 0.76), (& $P 0.50 0.795))
        $flame.AddBezier((& $P 0.50 0.795), (& $P 0.46 0.76), (& $P 0.47 0.72), (& $P 0.50 0.67))
        $g.FillPath((New-Object System.Drawing.SolidBrush $madder), $flame)
    }

    # wool rim along the ground line
    $g.FillRectangle((New-Object System.Drawing.SolidBrush $wool), 0, [float]($s * 0.80), [float]$s, [float][Math]::Max(1, $s * 0.025))

    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($sz in $sizes) {
    $b = New-Mark $sz
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($sz -eq 256) { $b.Save($PngOut, [System.Drawing.Imaging.ImageFormat]::Png) }
    $b.Dispose()
    ,($ms.ToArray())
}

$fs = [System.IO.File]::Create($Out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $data = $pngs[$i]
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$data.Length); $w.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($d in $pngs) { $w.Write($d) }
$w.Close()
"icon written: $Out"

# optional preview sheet: every size side by side on a dark and a light strip
if ($Preview) {
    $sheet = New-Object System.Drawing.Bitmap 720, 360
    $g = [System.Drawing.Graphics]::FromImage($sheet)
    $g.Clear([System.Drawing.ColorTranslator]::FromHtml('#1a1411'))
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(240, 240, 240))), 0, 300, 720, 60)
    $x = 10
    foreach ($sz in $sizes) {
        $b = New-Mark $sz
        $g.DrawImage($b, $x, 280 - $sz)
        if ($sz -le 48) { $g.DrawImage($b, $x, 306) }
        $x += $sz + 14
        $b.Dispose()
    }
    $g.Dispose()
    $sheet.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
    "preview: $Preview"
}
