# 生成 TopLyric 应用图标 app.ico（多尺寸 PNG 帧）
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$outFile = Join-Path $PSScriptRoot '..\app.ico'
$outFile = [System.IO.Path]::GetFullPath($outFile)

function New-RoundedRectPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngFrames = @()

foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.Clear([System.Drawing.Color]::Transparent)

    $pad = [single]($s * 0.03)
    $r = [single]($s * 0.23)
    $path = New-RoundedRectPath $pad $pad ($s - 2 * $pad) ($s - 2 * $pad) $r
    $rect = New-Object System.Drawing.RectangleF(0, 0, $s, $s)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)),
        (New-Object System.Drawing.PointF($s, $s)),
        [System.Drawing.Color]::FromArgb(255, 0x22, 0xD3, 0xB0),
        [System.Drawing.Color]::FromArgb(255, 0x07, 0x7F, 0x8C))
    $g.FillPath($grad, $path)

    # 顶部“状态栏”细线，暗示歌词条贴在屏幕顶部
    if ($s -ge 32) {
        $lineBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(150, 255, 255, 255))
        $lx = [single]($s * 0.30); $ly = [single]($s * 0.155); $lw = [single]($s * 0.40); $lh = [single]($s * 0.05)
        $linePath = New-RoundedRectPath $lx $ly $lw $lh ($lh / 2)
        $g.FillPath($lineBrush, $linePath)
    }

    # 中间“词”字
    $fontSize = [single]($s * 0.50)
    if ($s -le 24) { $fontSize = [single]($s * 0.62) }
    $font = New-Object System.Drawing.Font('Microsoft YaHei UI', $fontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $sf = New-Object System.Drawing.StringFormat
    $sf.Alignment = [System.Drawing.StringAlignment]::Center
    $sf.LineAlignment = [System.Drawing.StringAlignment]::Center
    $textRect = New-Object System.Drawing.RectangleF(0, [single]($s * 0.10), $s, [single]($s * 0.95))
    $g.DrawString('词', $font, $white, $textRect, $sf)

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngFrames += ,@($s, $ms.ToArray())
    $bmp.Dispose(); $ms.Dispose()
}

$fs = [System.IO.File]::Create($outFile)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0)                 # reserved
$bw.Write([uint16]1)                 # type: icon
$bw.Write([uint16]$pngFrames.Count)  # count
$offset = 6 + 16 * $pngFrames.Count
foreach ($frame in $pngFrames) {
    $s = [int]$frame[0]; $bytes = [byte[]]$frame[1]
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0)   # palette
    $bw.Write([byte]0)   # reserved
    $bw.Write([uint16]1) # planes
    $bw.Write([uint16]32)
    $bw.Write([uint32]$bytes.Length)
    $bw.Write([uint32]$offset)
    $offset += $bytes.Length
}
foreach ($frame in $pngFrames) { $bw.Write([byte[]]$frame[1]) }
$bw.Flush(); $bw.Dispose(); $fs.Dispose()
Write-Output "icon written: $outFile ($((Get-Item $outFile).Length) bytes)"