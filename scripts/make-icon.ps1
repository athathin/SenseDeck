# Draws SenseDeck's icon (an orange-to-red rounded square with a white pulse line over a faint gauge arc) as icon-256.png
# + a multi-size icon.ico.
param([string]$Out = (Join-Path $PSScriptRoot '..\SenseDeck\Assets'))
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-Frame([int]$s) {
  $bmp = New-Object System.Drawing.Bitmap $s, $s
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $f = $s / 256.0
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $x = 10 * $f; $y = 10 * $f; $w = 236 * $f; $r = 48 * $f
  $p.AddArc([float]$x, [float]$y, [float]($r * 2), [float]($r * 2), 180, 90)
  $p.AddArc([float]($x + $w - $r * 2), [float]$y, [float]($r * 2), [float]($r * 2), 270, 90)
  $p.AddArc([float]($x + $w - $r * 2), [float]($y + $w - $r * 2), [float]($r * 2), [float]($r * 2), 0, 90)
  $p.AddArc([float]$x, [float]($y + $w - $r * 2), [float]($r * 2), [float]($r * 2), 90, 90)
  $p.CloseFigure()
  $p0 = New-Object System.Drawing.PointF 0, 0
  $p1 = New-Object System.Drawing.PointF ([float](256 * $f)), ([float](256 * $f))
  $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush $p0, $p1, ([System.Drawing.Color]::FromArgb(255, 0xFF, 0xB0, 0x3B)), ([System.Drawing.Color]::FromArgb(255, 0xE5, 0x3E, 0x4D))
  $g.FillPath($grad, $p)
  if ($s -ge 32) {
    # a faint gauge arc behind the line
    $arc = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 255, 255, 255)), ([float](16 * $f))
    $arc.StartCap = 'Round'; $arc.EndCap = 'Round'
    $g.DrawArc($arc, [float](52 * $f), [float](52 * $f), [float](152 * $f), [float](152 * $f), 150, 240)
  }
  $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 0xFF, 0xFF, 0xFF)), ([float]([Math]::Max(1.6, 20 * $f)))
  $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
  $pts = @((40, 140), (86, 140), (108, 92), (138, 186), (162, 122), (178, 140), (216, 140))
  $g.DrawLines($pen, [System.Drawing.PointF[]]($pts | ForEach-Object { New-Object System.Drawing.PointF ([float]($_[0] * $f)), ([float]($_[1] * $f)) }))
  $g.Dispose(); $bmp
}

$big = New-Frame 256; $big.Save((Join-Path $Out 'icon-256.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) { $ms = New-Object IO.MemoryStream; (New-Frame $s).Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); ,$ms.ToArray() }
$fs = [IO.File]::Create((Join-Path $Out 'icon.ico')); $w = New-Object IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $d = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
  $w.Write([byte]$d); $w.Write([byte]$d); $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
  $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset); $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"icon written to $Out"
