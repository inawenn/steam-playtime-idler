# Draws src\app.ico: a play button inside a clock ring that is filling up.
# Only needed when the icon itself changes; build.ps1 uses the finished file.
param([string]$Out = "$PSScriptRoot\..\src\app.ico", [string]$Preview)
Add-Type -AssemblyName System.Drawing

$night = [Drawing.Color]::FromArgb(27, 26, 43)
$dusk = [Drawing.Color]::FromArgb(62, 58, 98)
$lamp = [Drawing.Color]::FromArgb(255, 195, 92)
$track = [Drawing.Color]::FromArgb(92, 88, 132)

function New-Frame([int]$n) {
    $bmp = New-Object Drawing.Bitmap $n, $n, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $small = $n -le 24

    # rounded tile
    $r = $n * 0.46
    $tile = New-Object Drawing.Drawing2D.GraphicsPath
    $tile.AddArc(0, 0, $r, $r, 180, 90)
    $tile.AddArc($n - $r, 0, $r, $r, 270, 90)
    $tile.AddArc($n - $r, $n - $r, $r, $r, 0, 90)
    $tile.AddArc(0, $n - $r, $r, $r, 90, 90)
    $tile.CloseFigure()
    $fill = New-Object Drawing.Drawing2D.LinearGradientBrush (New-Object Drawing.RectangleF 0, 0, $n, $n), $dusk, $night, 90
    $g.FillPath($fill, $tile)

    # ring: the full track, then three quarters of it lit
    if ($small) { $w = $n * 0.125; $m = $n * 0.19 } else { $w = $n * 0.09; $m = $n * 0.2 }
    $d = $n - 2 * $m
    $g.DrawEllipse((New-Object Drawing.Pen $track, $w), [single]$m, [single]$m, [single]$d, [single]$d)
    $pen = New-Object Drawing.Pen $lamp, $w
    $pen.StartCap = $pen.EndCap = 'Round'
    $g.DrawArc($pen, [single]$m, [single]$m, [single]$d, [single]$d, -90, 265)

    # play triangle, nudged right so it looks centred
    $c = $n / 2; $s = $n * $(if ($small) { 0.17 } else { 0.145 })
    $x = $c + $s * 0.12
    $pts = [Drawing.PointF[]]@(
        (New-Object Drawing.PointF ($x - $s * 0.75), ($c - $s)),
        (New-Object Drawing.PointF ($x + $s), $c),
        (New-Object Drawing.PointF ($x - $s * 0.75), ($c + $s)))
    $white = [Drawing.Color]::FromArgb(245, 243, 252)
    $g.FillPolygon((New-Object Drawing.SolidBrush $white), $pts)
    if (-not $small) {
        $join = New-Object Drawing.Pen $white, ($n * 0.05)
        $join.LineJoin = 'Round'
        $g.DrawPolygon($join, $pts)
    }
    $g.Dispose()
    $bmp
}

function Get-FrameBytes($bmp) {
    $n = $bmp.Width
    $ms = New-Object IO.MemoryStream
    if ($n -ge 256) { $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); return , $ms.ToArray() }
    # older readers only understand bitmaps at the small sizes
    $bw = New-Object IO.BinaryWriter $ms
    $maskRow = [int][Math]::Ceiling($n / 32) * 4
    $bw.Write([int]40); $bw.Write([int]$n); $bw.Write([int]($n * 2)); $bw.Write([int16]1); $bw.Write([int16]32)
    $bw.Write([int]0); $bw.Write([int]($n * $n * 4 + $maskRow * $n)); 1..4 | ForEach-Object { $bw.Write([int]0) }
    $data = $bmp.LockBits((New-Object Drawing.Rectangle 0, 0, $n, $n), 'ReadOnly', 'Format32bppArgb')
    $px = New-Object byte[] ($n * $n * 4)
    [Runtime.InteropServices.Marshal]::Copy($data.Scan0, $px, 0, $px.Length)
    $bmp.UnlockBits($data)
    for ($y = $n - 1; $y -ge 0; $y--) { $bw.Write($px, $y * $n * 4, $n * 4) }
    $bw.Write((New-Object byte[] ($maskRow * $n)))
    , $ms.ToArray()
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = @($sizes | ForEach-Object { New-Frame $_ })
$blobs = @($frames | ForEach-Object { , (Get-FrameBytes $_) })

$ms = New-Object IO.MemoryStream
$bw = New-Object IO.BinaryWriter $ms
$bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $b = [byte]($sizes[$i] % 256)
    $bw.Write($b); $bw.Write($b); $bw.Write([int16]0); $bw.Write([int16]1); $bw.Write([int16]32)
    $bw.Write([int]$blobs[$i].Length); $bw.Write([int]$offset)
    $offset += $blobs[$i].Length
}
foreach ($blob in $blobs) { $bw.Write([byte[]]$blob) }
[IO.File]::WriteAllBytes([IO.Path]::GetFullPath($Out), $ms.ToArray())

if ($Preview) {
    $sheet = New-Object Drawing.Bitmap 760, 300
    $g = [Drawing.Graphics]::FromImage($sheet)
    $g.Clear([Drawing.Color]::White)
    $g.FillRectangle((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(32, 32, 32))), 380, 0, 380, 300)
    $g.InterpolationMode = 'NearestNeighbor'; $g.PixelOffsetMode = 'Half'
    foreach ($x0 in 0, 380) {
        $g.DrawImage($frames[7], $x0 + 10, 10, 128, 128)
        $x = $x0 + 150
        foreach ($i in 0, 2, 3, 5) { $g.DrawImage($frames[$i], $x, 10, $sizes[$i], $sizes[$i]); $x += $sizes[$i] + 10 }
        $g.DrawImage($frames[0], $x0 + 10, 160, 128, 128)
        $g.DrawImage($frames[3], $x0 + 150, 160, 128, 128)
    }
    $sheet.Save($Preview)
}
