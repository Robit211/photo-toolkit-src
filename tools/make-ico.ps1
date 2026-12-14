param(
    [string]$ImagePath,
    [string]$OutIco,
    [string]$OutPng
)

Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$img = [System.Drawing.Image]::FromFile($ImagePath)
try {
    $side = [Math]::Min($img.Width, $img.Height)
    $sx = [int](($img.Width - $side) / 2)
    $sy = [int](($img.Height - $side) / 2)

    $sizes = @(16, 24, 32, 48, 64, 128, 256)
    $pngs = New-Object System.Collections.ArrayList
    $dims = New-Object System.Collections.ArrayList

    foreach ($px in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap($px, $px)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = 'HighQuality'
        $g.InterpolationMode = 'HighQualityBicubic'
        $g.PixelOffsetMode = 'HighQuality'
        $g.Clear([System.Drawing.Color]::Transparent)

        $r = [int]($px * 0.22)
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = $r * 2
        $path.AddArc(0, 0, $d, $d, 180, 90)
        $path.AddArc($px - $d, 0, $d, $d, 270, 90)
        $path.AddArc($px - $d, $px - $d, $d, $d, 0, 90)
        $path.AddArc(0, $px - $d, $d, $d, 90, 90)
        $path.CloseFigure()

        $g.SetClip($path)
        $g.DrawImage($img, (New-Object System.Drawing.Rectangle(0, 0, $px, $px)), $sx, $sy, $side, $side,
                     [System.Drawing.GraphicsUnit]::Pixel)
        $g.ResetClip()
        $g.Dispose()
        $path.Dispose()

        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        [void]$pngs.Add($ms.ToArray())
        [void]$dims.Add($px)
        $ms.Dispose()

        if ($px -eq 256) { $bmp.Save($OutPng, [System.Drawing.Imaging.ImageFormat]::Png) }
        if ($px -eq 32) { $bmp.Save(($OutPng -replace '\.png$', '-32.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
        $bmp.Dispose()
    }

    $fs = [System.IO.File]::Create($OutIco)
    $w = New-Object System.IO.BinaryWriter($fs)
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$dims.Count)
    $offset = 6 + 16 * $dims.Count
    for ($i = 0; $i -lt $dims.Count; $i++) {
        $s = $dims[$i]
        $b = if ($s -ge 256) { 0 } else { $s }
        $w.Write([byte]$b); $w.Write([byte]$b)
        $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32)
        $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
        $offset += $pngs[$i].Length
    }
    foreach ($p in $pngs) { $w.Write($p) }
    $w.Flush(); $w.Close(); $fs.Close()

    Write-Host ("OK {0} ({1:N0} KB)" -f (Split-Path $OutIco -Leaf), ((Get-Item $OutIco).Length / 1KB))
}
finally {
    $img.Dispose()
}
