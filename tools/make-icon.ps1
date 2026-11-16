# Draws the Light Feather icon and writes assets\feather.ico (PNG-compressed entries).
Add-Type -AssemblyName System.Drawing

$out = Join-Path $PSScriptRoot '..\assets\feather.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-FeatherPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $size / 256.0
    $g.ScaleTransform($k, $k)

    $bg = [System.Drawing.Color]::FromArgb(18, 21, 27)
    $accent = [System.Drawing.Color]::FromArgb(52, 211, 153)

    # dark rounded tile
    $tile = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 56; $d = $r * 2
    $tile.AddArc(8, 8, $d, $d, 180, 90)
    $tile.AddArc(248 - $d, 8, $d, $d, 270, 90)
    $tile.AddArc(248 - $d, 248 - $d, $d, $d, 0, 90)
    $tile.AddArc(8, 248 - $d, $d, $d, 90, 90)
    $tile.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush $bg), $tile)

    # feather vane
    $vane = New-Object System.Drawing.Drawing2D.GraphicsPath
    $vane.AddBezier(78, 190, 62, 120, 120, 58, 202, 50)
    $vane.AddBezier(202, 50, 204, 124, 150, 190, 78, 190)
    $vane.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush $accent), $vane)

    # quill
    $quill = New-Object System.Drawing.Pen $accent, 11
    $quill.StartCap = 'Round'; $quill.EndCap = 'Round'
    $g.DrawLine($quill, 54, 214, 84, 184)

    # spine and barbs, cut out in the tile colour
    $cut = New-Object System.Drawing.Pen $bg, 7
    $cut.StartCap = 'Round'; $cut.EndCap = 'Round'
    $g.DrawLine($cut, 88, 180, 176, 78)
    $g.DrawLine($cut, 112, 152, 152, 158)
    $g.DrawLine($cut, 138, 122, 178, 124)

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 256, 64, 48, 32, 24, 16
$images = $sizes | ForEach-Object { ,(New-FeatherPng $_) }

$fs = [System.IO.File]::Create($out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $dim = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Dispose(); $fs.Dispose()
Write-Output "Wrote $out"
