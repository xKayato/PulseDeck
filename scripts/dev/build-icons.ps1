# Construit web/icons/lucide/icons.json à partir du paquet npm « lucide-static » (licence ISC).
# Outil de développement : le résultat est commité, PulseDeck ne télécharge rien à l'exécution.
#
# Usage :
#   1. Télécharger et extraire https://registry.npmjs.org/lucide-static/-/lucide-static-<version>.tgz
#      (vérifier l'empreinte « integrity » publiée par npm)
#   2. powershell -File scripts/dev/build-icons.ps1 -Package <dossier>\package -Version <version>
param(
    [Parameter(Mandatory)] [string] $Package,
    [Parameter(Mandatory)] [string] $Version
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$out = Join-Path $root 'web\icons\lucide'
New-Item -ItemType Directory -Force $out | Out-Null

$nodes = Get-Content (Join-Path $Package 'icon-nodes.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$tags = Get-Content (Join-Path $Package 'tags.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$wanted = Get-Content (Join-Path $PSScriptRoot 'icons-selection.txt') -Encoding UTF8 |
    ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') } | Select-Object -Unique

$allowedTags = 'path', 'circle', 'rect', 'line', 'polyline', 'polygon', 'ellipse'
$allowedAttrs = 'd', 'cx', 'cy', 'r', 'rx', 'ry', 'x', 'y', 'x1', 'y1', 'x2', 'y2', 'width', 'height', 'points'
$icons = [ordered]@{}
$missing = @()
foreach ($name in $wanted) {
    $n = $nodes.$name
    if (-not $n) { $missing += $name; continue }
    $elements = @()
    foreach ($el in $n) {
        $tag = $el[0]
        if ($allowedTags -notcontains $tag) { throw "Élément SVG inattendu dans $name : $tag" }
        $attrs = [ordered]@{}
        foreach ($p in $el[1].PSObject.Properties) {
            if ($p.Name -eq 'key') { continue }
            if ($p.Name -eq 'fill') {
                if ($p.Value -notin 'none', 'currentColor') { throw "Remplissage inattendu dans $name : $($p.Value)" }
                $attrs['fill'] = [string]$p.Value; continue
            }
            if ($allowedAttrs -notcontains $p.Name) { throw "Attribut inattendu dans $name : $($p.Name)" }
            $attrs[$p.Name] = [string]$p.Value
        }
        $elements += , @($tag, $attrs)
    }
    $t = @($tags.$name) | Where-Object { $_ } | Select-Object -First 8
    $icons[$name] = [ordered]@{ n = $elements; t = $t }
}
if ($missing) { Write-Warning ("Icônes absentes de la version ${Version} : " + ($missing -join ', ')) }

$bundle = [ordered]@{
    source = "lucide-static@$Version"
    license = 'ISC'
    count = $icons.Count
    icons = $icons
}
$json = $bundle | ConvertTo-Json -Depth 8 -Compress
[IO.File]::WriteAllText((Join-Path $out 'icons.json'), $json, (New-Object Text.UTF8Encoding $false))
Copy-Item (Join-Path $Package 'LICENSE') (Join-Path $out 'LICENSE') -Force
$sha = (Get-FileHash (Join-Path $out 'icons.json') -Algorithm SHA256).Hash.ToLowerInvariant()
"{0}  icons.json" -f $sha | Set-Content -Encoding ascii (Join-Path $out 'SHA256SUMS')
"{0} icônes -> {1} ({2:N0} octets)" -f $icons.Count, (Join-Path $out 'icons.json'), (Get-Item (Join-Path $out 'icons.json')).Length
