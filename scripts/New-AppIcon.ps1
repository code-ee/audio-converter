<#
.SYNOPSIS
    Regenerates assets\AppIcon.ico (multi-resolution, PNG-compressed frames) for Audio Converter.
    Run with Windows PowerShell 5.1 (uses System.Drawing): powershell -ExecutionPolicy Bypass -File scripts\New-AppIcon.ps1
#>
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$repoRoot = Split-Path -Parent $PSScriptRoot
$outPath = Join-Path $repoRoot 'assets\AppIcon.ico'
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function New-RoundedRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-IconFrame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)

    $s = [single]$size
    $m = [Math]::Max(0.5, $s * 0.04)
    $bg = New-RoundedRect $m $m ($s - 2 * $m) ($s - 2 * $m) ($s * 0.22)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)), (New-Object System.Drawing.PointF($s, $s)),
        [System.Drawing.Color]::FromArgb(255, 0x2B, 0x88, 0xD8), [System.Drawing.Color]::FromArgb(255, 0x0F, 0x4C, 0x9A))
    $g.FillPath($grad, $bg)

    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    # Waveform bars on the left.
    $heights = 0.30, 0.56, 0.40
    $barW = $s * 0.085
    $gap = $s * 0.055
    $x = $s * 0.17
    foreach ($h in $heights) {
        $bh = $s * $h
        $bar = New-RoundedRect $x (($s - $bh) / 2) $barW $bh ($barW / 2)
        $g.FillPath($white, $bar)
        $x += $barW + $gap
    }

    # Arrow on the right.
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [single][Math]::Max(1.2, $s * 0.075))
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $ax0 = $s * 0.56; $ax1 = $s * 0.82; $ay = $s * 0.5; $ah = $s * 0.12
    $g.DrawLine($pen, $ax0, $ay, $ax1, $ay)
    $g.DrawLines($pen, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($ax1 - $ah), ($ay - $ah))),
        (New-Object System.Drawing.PointF($ax1, $ay)),
        (New-Object System.Drawing.PointF(($ax1 - $ah), ($ay + $ah)))))

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    if ($size -ge 256) {
        # Large frame: PNG-compressed (supported by Windows since Vista).
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    else {
        # Small frames: classic 32-bit BGRA DIB (bottom-up) + empty AND mask, readable by every consumer.
        $rect = New-Object System.Drawing.Rectangle(0, 0, $size, $size)
        $data = $bmp.LockBits($rect, 'ReadOnly', [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $pixels = New-Object byte[] ($data.Stride * $size)
        [System.Runtime.InteropServices.Marshal]::Copy($data.Scan0, $pixels, 0, $pixels.Length)
        $bmp.UnlockBits($data)
        $bw = New-Object System.IO.BinaryWriter($ms)
        $maskStride = [int]([Math]::Ceiling($size / 32.0) * 4)
        $bw.Write([uint32]40); $bw.Write([int32]$size); $bw.Write([int32]($size * 2))
        $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]0)
        $bw.Write([uint32]($size * $size * 4 + $maskStride * $size))
        $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
        for ($row = $size - 1; $row -ge 0; $row--) { $bw.Write($pixels, $row * $data.Stride, $size * 4) }
        $bw.Write((New-Object byte[] ($maskStride * $size)))
        $bw.Flush()
    }
    $bmp.Dispose()
    return , $ms.ToArray()
}

$frames = foreach ($size in $sizes) { , (New-IconFrame $size) }

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter($out)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$frames[$i].Length); $w.Write([uint32]$offset)
    $offset += $frames[$i].Length
}
foreach ($f in $frames) { $w.Write($f) }
$w.Flush()
New-Item -ItemType Directory -Force -Path (Split-Path $outPath) | Out-Null
[System.IO.File]::WriteAllBytes($outPath, $out.ToArray())
Write-Host "Wrote $outPath ($($out.Length) bytes, sizes: $($sizes -join ', '))"
