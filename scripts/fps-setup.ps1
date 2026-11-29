<#
.SYNOPSIS
  Installe le module FPS optionnel de PulseDeck : Intel PresentMon (console, licence MIT).

.DESCRIPTION
  1. Télécharge PresentMon depuis les releases officielles GitHub d'Intel (version figée).
  2. Vérifie l'empreinte SHA-256 publiée ET la signature numérique « Intel Corporation ».
  3. Ajoute votre compte au groupe Windows « Utilisateurs du journal de performances »
     (S-1-5-32-559), nécessaire pour lire les événements ETW sans être administrateur.
     Une seule confirmation administrateur (UAC). Effectif après reconnexion à Windows.
  PresentMon lit les événements de présentation de Windows (ETW) : aucune injection dans les jeux.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\fps-setup.ps1
#>
param(
    [string] $TargetDir = (Join-Path $env:LOCALAPPDATA 'Programs\PulseDeck\vendor\presentmon'),
    [switch] $SkipGroup
)
$ErrorActionPreference = 'Stop'

$Version = '2.6.0'
$Url = "https://github.com/GameTechDev/PresentMon/releases/download/v$Version/PresentMon-$Version-x64.exe"
$Sha256 = 'b2a706bc6ad475749e3b7e3409263aa1e6906d45bdcf993f6dbc0f660188f1af'
$LicenseUrl = "https://raw.githubusercontent.com/GameTechDev/PresentMon/v$Version/LICENSE.txt"
$PerfLogUsers = 'S-1-5-32-559'

Write-Host "Module FPS — Intel PresentMon $Version" -ForegroundColor White
New-Item -ItemType Directory -Force $TargetDir | Out-Null
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("pulsedeck-presentmon-" + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    Write-Host "  Téléchargement depuis github.com/GameTechDev/PresentMon…"
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest $Url -OutFile $tmp -UseBasicParsing
    $hash = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $Sha256) { throw "Empreinte SHA-256 inattendue ($hash) : fichier refusé." }
    $sig = Get-AuthenticodeSignature $tmp
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Intel Corporation') {
        throw "Signature numérique Intel invalide ($($sig.Status)) : fichier refusé."
    }
    Move-Item $tmp (Join-Path $TargetDir 'PresentMon.exe') -Force
    Invoke-WebRequest $LicenseUrl -OutFile (Join-Path $TargetDir 'LICENSE.txt') -UseBasicParsing
    Write-Host "  ✔ PresentMon vérifié (SHA-256 + signature Intel) et installé" -ForegroundColor Green
} finally {
    if (Test-Path $tmp) { Remove-Item $tmp -Force }
}

if (-not $SkipGroup) {
    $me = [Security.Principal.WindowsIdentity]::GetCurrent()
    $already = $me.Groups | Where-Object { $_.Value -eq $PerfLogUsers }
    if ($already) {
        Write-Host "  ✔ Votre compte a déjà les droits ETW" -ForegroundColor Green
    } else {
        Write-Host "  Ajout de votre compte au groupe « Utilisateurs du journal de performances » (UAC)…" -ForegroundColor Yellow
        $cmd = "Add-LocalGroupMember -SID '$PerfLogUsers' -Member '$($me.User.Value)'"
        $p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList "-NoProfile -Command $cmd"
        if ($p.ExitCode -ne 0) { throw "Impossible d'ajouter le compte au groupe (code $($p.ExitCode))." }
        Write-Host "  ✔ Droits accordés. Déconnectez-vous puis reconnectez-vous à Windows pour qu'ils s'appliquent." -ForegroundColor Green
    }
}

# Active le module dans la configuration (PulseDeck doit être arrêté pour ne pas l'écraser)
$cfgPath = Join-Path $env:APPDATA 'PulseDeck\config.local.json'
if (Test-Path $cfgPath) {
    $running = Get-Process PulseDeck -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host "  Activez le module « PresentMon (FPS) » dans le widget Auto-monitoring (profil Diagnostic)." -ForegroundColor Yellow
    } else {
        $cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $cfg.modules | Add-Member -NotePropertyName presentmon -NotePropertyValue $true -Force
        [IO.File]::WriteAllText($cfgPath, ($cfg | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding $false))
        Write-Host "  ✔ Module FPS activé" -ForegroundColor Green
    }
}
