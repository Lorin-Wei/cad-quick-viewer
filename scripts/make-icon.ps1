# 生成程序图标 app.ico（多尺寸 PNG 封装）和预览图。图案：蓝色圆角方块上的白色平面图（外墙、内墙、门弧）+ 一条尺寸线。
# 小尺寸（≤24）单独简化，避免细节糊成一团。
param(
    [string]$Ico = (Join-Path (Split-Path $PSScriptRoot -Parent) 'src\CadViewer.App\app.ico'),
    [string]$Preview = (Join-Path (Split-Path $PSScriptRoot -Parent) 'out\icon-preview.png')
)
Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function New-IconBitmap([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $s / 256.0
    function P([double]$v) { [single]($v * $k) }

    # 底板：圆角方块，竖向渐变蓝
    $m = P 8; $r = P 52
    $rect = New-Object System.Drawing.RectangleF $m, $m, ([single]($s - 2 * $m)), ([single]($s - 2 * $m))
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $path.AddArc($rect.X, $rect.Y, $d, $d, 180, 90)
    $path.AddArc($rect.Right - $d, $rect.Y, $d, $d, 270, 90)
    $path.AddArc($rect.Right - $d, $rect.Bottom - $d, $d, $d, 0, 90)
    $path.AddArc($rect.X, $rect.Bottom - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 58, 150, 245)), ([System.Drawing.Color]::FromArgb(255, 24, 92, 196)), 90
    $g.FillPath($br, $path)

    $white = [System.Drawing.Color]::FromArgb(255, 255, 255, 255)
    $small = $s -le 24
    $wall = New-Object System.Drawing.Pen $white, ([single]([Math]::Max(1.6, $(if ($small) { 26 } else { 15 }) * $k)))
    $wall.LineJoin = 'Miter'
    $thin = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(235, 255, 255, 255)), ([single]([Math]::Max(1.0, 7 * $k)))
    $thin.StartCap = 'Round'; $thin.EndCap = 'Round'

    if ($small) {
        # 简化：外墙 + 一道内墙
        $g.DrawRectangle($wall, (P 62), (P 62), (P 132), (P 132))
        $g.DrawLine($wall, (P 128), (P 62), (P 128), (P 150))
    } else {
        # 外墙（右上角缺口做成 L 形）
        [System.Drawing.PointF[]]$pts = @(
            (New-Object System.Drawing.PointF (P 58), (P 58)),
            (New-Object System.Drawing.PointF (P 150), (P 58)),
            (New-Object System.Drawing.PointF (P 150), (P 96)),
            (New-Object System.Drawing.PointF (P 198), (P 96)),
            (New-Object System.Drawing.PointF (P 198), (P 176)),
            (New-Object System.Drawing.PointF (P 58), (P 176))
        )
        $g.DrawPolygon($wall, $pts)
        # 内墙，留出门洞
        $g.DrawLine($wall, (P 112), (P 58), (P 112), (P 112))
        $g.DrawLine($wall, (P 112), (P 150), (P 112), (P 176))
        # 门扇和开启弧线
        $g.DrawLine($thin, (P 112), (P 150), (P 150), (P 150))
        $g.DrawArc($thin, (P 74), (P 112), (P 76), (P 76), 270, 90)
        # 尺寸线（底部）
        $dim = 206
        $g.DrawLine($thin, (P 58), (P $dim), (P 198), (P $dim))
        $g.DrawLine($thin, (P 58), (P ($dim - 10)), (P 58), (P ($dim + 10)))
        $g.DrawLine($thin, (P 198), (P ($dim - 10)), (P 198), (P ($dim + 10)))
        $g.DrawLine($thin, (P 52), (P ($dim + 6)), (P 64), (P ($dim - 6)))
        $g.DrawLine($thin, (P 192), (P ($dim + 6)), (P 204), (P ($dim - 6)))
    }
    $g.Dispose()
    return $bmp
}

$pngs = @()
foreach ($s in $sizes) {
    $b = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , @($s, $ms.ToArray())
    $b.Dispose()
}

# ICO：6 字节头 + 每项 16 字节目录 + PNG 数据
$fs = [System.IO.File]::Create($Ico)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($e in $pngs) {
    $s = $e[0]; $data = $e[1]
    $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $w.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$data.Length); $w.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($e in $pngs) { $w.Write($e[1]) }
$w.Dispose()

# 预览：深色和浅色底上各排一遍
$pv = New-Object System.Drawing.Bitmap 760, 560
$g = [System.Drawing.Graphics]::FromImage($pv)
$g.Clear([System.Drawing.Color]::FromArgb(255, 35, 39, 46))
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 240, 240, 240))), 0, 280, 760, 280)
foreach ($row in 0, 1) {
    $x = 10
    foreach ($e in $pngs) {
        $img = [System.Drawing.Image]::FromStream((New-Object System.IO.MemoryStream (, $e[1])))
        $g.DrawImageUnscaled($img, $x, 10 + 280 * $row)
        $x += $e[0] + 8
        if ($x -gt 740) { break }
        $img.Dispose()
    }
}
$g.Dispose()
$pv.Save($Preview, [System.Drawing.Imaging.ImageFormat]::Png)
"图标 -> $Ico ($((Get-Item $Ico).Length) 字节)，预览 -> $Preview"

