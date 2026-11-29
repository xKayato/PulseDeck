# Génère assets\pulsedeck.ico (16 à 256 px) : le même dessin « pulsation » que l'icône de la barre des tâches.
# Usage (développeurs) : powershell -ExecutionPolicy Bypass -File scripts\dev\make-appicon.ps1
Add-Type -AssemblyName System.Drawing
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$outDir = Join-Path $root 'assets'
New-Item -ItemType Directory -Force $outDir | Out-Null

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @()
foreach ($size in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 16.0
    # Fond : disque sombre avec un liseré bleu discret
    $bg = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(24, 27, 34))
    $g.FillEllipse($bg, 0, 0, $size - 1, $size - 1)
    if ($size -ge 48) {
        $ring = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(70, 79, 140, 255)), (0.5 * $s)
        $g.DrawEllipse($ring, 0.3 * $s, 0.3 * $s, $size - 1 - 0.6 * $s, $size - 1 - 0.6 * $s)
    }
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(79, 140, 255)), (1.8 * $s)
    $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $pts = @(
        (New-Object System.Drawing.PointF (2.5 * $s), (8.5 * $s)), (New-Object System.Drawing.PointF (5.5 * $s), (8.5 * $s)),
        (New-Object System.Drawing.PointF (7 * $s), (4 * $s)), (New-Object System.Drawing.PointF (9 * $s), (12.5 * $s)),
        (New-Object System.Drawing.PointF (10.5 * $s), (8.5 * $s)), (New-Object System.Drawing.PointF (13.5 * $s), (8.5 * $s))
    )
    $g.DrawLines($pen, [System.Drawing.PointF[]]$pts)
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , @($size, $ms.ToArray())
    if ($size -eq 256) { $bmp.Save((Join-Path $outDir 'pulsedeck-256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

# Fichier .ico : en-tête + répertoire + images PNG
$ico = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $ico
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $sz = $p[0]; $data = $p[1]
    $w.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz }))); $w.Write([byte]($(if ($sz -ge 256) { 0 } else { $sz })))
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$data.Length); $w.Write([uint32]$offset)
    $offset += $data.Length
}
foreach ($p in $pngs) { $w.Write([byte[]]$p[1]) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $outDir 'pulsedeck.ico'), $ico.ToArray())
Write-Host "assets\pulsedeck.ico généré ($($pngs.Count) tailles)"
