<#
.SYNOPSIS
  Installe PulseDeck pour l'utilisateur courant (aucun droit administrateur requis, sauf pour
  l'option pare-feu).

.DESCRIPTION
  1. Vérifie Windows 10/11 et le .NET Framework 4.8 (inclus dans Windows).
  2. Utilise PulseDeck.exe à côté de ce script (archive de release) ; depuis le dépôt Git, le compile
     avec le SDK .NET s'il est installé.
  3. Vérifie l'intégrité du pack d'icônes (SHA-256).
  4. Copie l'application dans %LOCALAPPDATA%\Programs\PulseDeck et crée un raccourci dans le menu Démarrer.
  5. Propose le démarrage automatique et la règle de pare-feu « réseaux privés uniquement ».

.EXAMPLE
  .\install.bat
  powershell -ExecutionPolicy Bypass -File install.ps1 -Startup -Firewall
#>
param(
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\PulseDeck'),
    [switch] $Startup,
    [switch] $NoStartup,
    [switch] $Firewall,
    [switch] $NoFirewall,
    [switch] $NoShortcut,
    [switch] $NoLaunch,
    [switch] $Fps,
    [switch] $NoFps
)
$ErrorActionPreference = 'Stop'
function Step($msg) { Write-Host "`n▸ $msg" -ForegroundColor Cyan }
function Ok($msg) { Write-Host "  ✔ $msg" -ForegroundColor Green }
function Ask($question) {
    $r = Read-Host "  $question [O/n]"
    return ($r -eq '' -or $r -match '^(o|oui|y|yes)$')
}
function New-Shortcut($path, $target, $description) {
    $shell = New-Object -ComObject WScript.Shell
    $lnk = $shell.CreateShortcut($path)
    $lnk.TargetPath = $target
    $lnk.WorkingDirectory = Split-Path $target
    $lnk.Description = $description
    $lnk.IconLocation = "$target,0"
    $lnk.Save()
}

Write-Host "PulseDeck — installation" -ForegroundColor White

# --------------------------------------------------------------- prérequis
Step "Vérification du système"
$os = [Environment]::OSVersion.Version
if ($os.Major -lt 10) { throw "Windows 10 ou 11 requis." }
$release = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
if (-not $release -or $release -lt 528040) {
    throw ".NET Framework 4.8 introuvable. Mettez Windows à jour (Windows Update) puis relancez l'installation."
}
Ok "Windows $($os.Major).$($os.Build), .NET Framework 4.8 présent"

# ---------------------------------------------------------------- binaire
Step "Préparation de PulseDeck"
$source = $null
if (Test-Path (Join-Path $PSScriptRoot 'PulseDeck.exe')) {
    $source = $PSScriptRoot
    Ok "Archive de release détectée"
} elseif (Test-Path (Join-Path $PSScriptRoot 'src\PulseDeck\PulseDeck.csproj')) {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        throw "Dépôt source détecté mais le SDK .NET est absent. Téléchargez plutôt l'archive PulseDeck.zip depuis les Releases GitHub."
    }
    Write-Host "  Compilation (dotnet build -c Release)…"
    & dotnet build (Join-Path $PSScriptRoot 'src\PulseDeck\PulseDeck.csproj') -c Release -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "La compilation a échoué." }
    $source = Join-Path $PSScriptRoot 'src\PulseDeck\bin\Release'
    Ok "Compilation terminée"
} else {
    throw "PulseDeck.exe introuvable à côté de ce script."
}

# ---------------------------------------------------------------- intégrité
Step "Vérification du pack d'icônes"
$sums = Join-Path $source 'web\icons\lucide\SHA256SUMS'
if (-not (Test-Path $sums)) { $sums = Join-Path $PSScriptRoot 'web\icons\lucide\SHA256SUMS' }
if (Test-Path $sums) {
    foreach ($line in Get-Content $sums) {
        $parts = $line -split '\s+', 2
        $file = Join-Path (Split-Path $sums) $parts[1].Trim()
        $actual = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $parts[0]) { throw "Fichier altéré : $file" }
    }
    Ok "Icônes intègres (SHA-256)"
} else {
    Write-Host "  (empreintes absentes, vérification ignorée)" -ForegroundColor Yellow
}

# ------------------------------------------------------------------ copie
Step "Installation dans $InstallDir"
$running = Get-Process PulseDeck -ErrorAction SilentlyContinue
if ($running) {
    Write-Host "  PulseDeck est en cours d'exécution : arrêt pour la mise à jour…"
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 800
}
New-Item -ItemType Directory -Force $InstallDir | Out-Null
$items = 'PulseDeck.exe', 'PulseDeck.exe.config', 'web', 'templates'
foreach ($i in $items) {
    $p = Join-Path $source $i
    if (Test-Path $p) { Copy-Item $p $InstallDir -Recurse -Force }
}
foreach ($doc in 'README.md', 'LICENSE', 'CREDITS.md', 'THIRD_PARTY_NOTICES.md', 'SECURITY.md', 'uninstall.ps1') {
    $p = Join-Path $PSScriptRoot $doc
    if (Test-Path $p) { Copy-Item $p $InstallDir -Force }
}
$scripts = Join-Path $PSScriptRoot 'scripts'
if (Test-Path $scripts) {
    New-Item -ItemType Directory -Force (Join-Path $InstallDir 'scripts') | Out-Null
    Copy-Item (Join-Path $scripts 'firewall-*.ps1') (Join-Path $InstallDir 'scripts') -Force
    Copy-Item (Join-Path $scripts 'fps-setup.ps1') (Join-Path $InstallDir 'scripts') -Force
}
# Fichiers téléchargés : retire la marque « provenant d'Internet » (SmartScreen)
Get-ChildItem $InstallDir -Recurse -File | Unblock-File -ErrorAction SilentlyContinue
$exe = Join-Path $InstallDir 'PulseDeck.exe'
Ok "Fichiers copiés"

if (-not $NoShortcut) {
    $menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'PulseDeck.lnk'
    New-Shortcut $menu $exe 'PulseDeck — monitoring PC et Stream Deck'
    Ok "Raccourci ajouté au menu Démarrer"
}

# ---------------------------------------------------------- démarrage auto
$startupLnk = Join-Path ([Environment]::GetFolderPath('Startup')) 'PulseDeck.lnk'
$wantStartup = $Startup -or (-not $NoStartup -and (Ask "Lancer PulseDeck au démarrage de Windows ?"))
if ($wantStartup) {
    New-Shortcut $startupLnk $exe 'PulseDeck — monitoring PC et Stream Deck'
    Ok "Démarrage automatique activé (modifiable depuis l'icône de la barre des tâches)"
} elseif (Test-Path $startupLnk) {
    Remove-Item $startupLnk
}

# ----------------------------------------------------------------- pare-feu
$wantFirewall = $Firewall -or (-not $NoFirewall -and (Ask "Autoriser PulseDeck sur les réseaux PRIVÉS uniquement (pare-feu, droits administrateur) ?"))
if ($wantFirewall) {
    $port = 8787
    $cfg = Join-Path $env:APPDATA 'PulseDeck\config.local.json'
    if (Test-Path $cfg) {
        try { $port = [int]((Get-Content $cfg -Raw | ConvertFrom-Json).server.port) } catch { }
    }
    & (Join-Path $InstallDir 'scripts\firewall-private.ps1') -ExePath $exe -Port $port
} else {
    Write-Host "  Pare-feu non configuré : au premier lancement, Windows vous proposera d'autoriser PulseDeck." -ForegroundColor Yellow
    Write-Host "  Cochez UNIQUEMENT « Réseaux privés »." -ForegroundColor Yellow
}

# ------------------------------------------------------------- module FPS
$pmExe = Join-Path $InstallDir 'vendor\presentmon\PresentMon.exe'
if (Test-Path $pmExe) {
    Ok "Module FPS (PresentMon) déjà installé"
} else {
    $wantFps = $Fps -or (-not $NoFps -and (Ask "Installer le module FPS optionnel (Intel PresentMon, sans injection, ~1 Mo) ?"))
    if ($wantFps) {
        & (Join-Path $InstallDir 'scripts\fps-setup.ps1') -TargetDir (Split-Path $pmExe)
    }
}

# ---------------------------------------------------------------- lancement
Write-Host ""
Write-Host "PulseDeck est installé." -ForegroundColor Green
Write-Host "  • Icône dans la barre des tâches → « Connecter un téléphone (QR Code) »"
Write-Host "  • Clic droit → « Personnaliser le dashboard… » pour l'éditeur"
Write-Host "  • Désinstaller : $InstallDir\uninstall.ps1"
if (-not $NoLaunch) { Start-Process $exe }
