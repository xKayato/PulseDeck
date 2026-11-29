# Génère les icônes PNG de la PWA (outil de développement, résultat commité dans web/icons/app).
# Usage : powershell -ExecutionPolicy Bypass -File scripts/dev/make-icons.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\..\web\icons\app'
New-Item -ItemType Directory -Force $out | Out-Null

function New-Icon([int]$size, [string]$file, [bool]$maskable) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(15, 17, 21))
    $k = $size / 512.0
    if ($maskable) {
        $g.FillRectangle($bg, 0, 0, $size, $size)   # plein cadre, motif dans la zone sûre (80 %)
        $scale = 0.8; $off = $size * 0.1
    } else {
        $r = 112 * $k
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $path.AddArc(0, 0, 2 * $r, 2 * $r, 180, 90)
        $path.AddArc($size - 2 * $r, 0, 2 * $r, 2 * $r, 270, 90)
        $path.AddArc($size - 2 * $r, $size - 2 * $r, 2 * $r, 2 * $r, 0, 90)
        $path.AddArc(0, $size - 2 * $r, 2 * $r, 2 * $r, 90, 90)
        $path.CloseFigure()
        $g.FillPath($bg, $path)
        $scale = 1.0; $off = 0
    }
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(79, 140, 255)), (40 * $k * $scale)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $pts = @(@(80, 272), @(176, 272), @(216, 160), @(280, 368), @(320, 272), @(432, 272)) | ForEach-Object {
        New-Object System.Drawing.PointF ([float]($off + $_[0] * $k * $scale)), ([float]($off + $_[1] * $k * $scale))
    }
    $g.DrawLines($pen, [System.Drawing.PointF[]]$pts)
    $bmp.Save((Join-Path $out $file), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

New-Icon 192 'icon-192.png' $false
New-Icon 512 'icon-512.png' $false
New-Icon 512 'icon-maskable-512.png' $true
New-Icon 180 'apple-touch-icon.png' $true
Get-ChildItem $out
