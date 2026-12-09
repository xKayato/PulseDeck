<#
.SYNOPSIS
  Autorise PulseDeck dans le Pare-feu Windows sur les réseaux PRIVÉS uniquement.

.DESCRIPTION
  - Règle entrante TCP, limitée à PulseDeck.exe, au port choisi, au profil « Privé »
    et au sous-réseau local (LocalSubnet).
  - Règle de blocage explicite sur le profil « Public » (prioritaire sur toute autorisation).
  - Avec -PublicInterfaces : à la place du blocage, autorisation sur le profil « Public » LIMITÉE aux
    cartes réseau indiquées (ex. « Ethernet ») et au sous-réseau local. Utilisé quand l'utilisateur
    autorise une carte en profil Public depuis l'icône PulseDeck.
  - Supprime d'abord les anciennes règles de PulseDeck, y compris celles créées par la fenêtre
    « Autoriser l'accès » de Windows.
  Nécessite les droits administrateur (demandés automatiquement).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\firewall-private.ps1
  powershell -ExecutionPolicy Bypass -File scripts\firewall-private.ps1 -Port 8787 -DryRun
  powershell -ExecutionPolicy Bypass -File scripts\firewall-private.ps1 -PublicInterfaces "Ethernet"
#>
param(
    [string] $ExePath,
    [int] $Port = 8787,
    # Cartes en profil Public autorisées, séparées par « ; » (noms Windows, ex. "Ethernet;Ethernet 2")
    [string] $PublicInterfaces = "",
    [switch] $DryRun
)
$ErrorActionPreference = 'Stop'

if (-not $ExePath) {
    $candidates = @(
        (Join-Path $PSScriptRoot '..\PulseDeck.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\PulseDeck\PulseDeck.exe'),
        (Join-Path $PSScriptRoot '..\src\PulseDeck\bin\Release\PulseDeck.exe')
    )
    $ExePath = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $ExePath -or -not (Test-Path $ExePath)) { throw "PulseDeck.exe introuvable. Précisez -ExePath." }
$ExePath = (Resolve-Path $ExePath).Path
if ($Port -lt 1024 -or $Port -gt 65535) { throw "Port invalide : $Port" }
$publicList = @($PublicInterfaces -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($alias in $publicList) {
    if (-not (Get-NetAdapter -Name $alias -ErrorAction SilentlyContinue)) { throw "Carte réseau inconnue : $alias" }
}

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)

if ($DryRun) {
    Write-Host "[Simulation] Règles qui seraient créées :" -ForegroundColor Cyan
    Write-Host "  AUTORISER  TCP $Port entrant  programme=$ExePath  profil=Private  distant=LocalSubnet"
    if ($publicList.Count) {
        Write-Host "  AUTORISER  TCP $Port entrant  programme=$ExePath  profil=Public  cartes=$($publicList -join ', ')  distant=LocalSubnet"
    } else {
        Write-Host "  BLOQUER    tout entrant       programme=$ExePath  profil=Public"
    }
    Write-Host "  (anciennes règles PulseDeck et règles automatiques de Windows pour ce programme supprimées)"
    return
}

if (-not $isAdmin) {
    Write-Host "Droits administrateur nécessaires : confirmation Windows (UAC)…" -ForegroundColor Yellow
    $argList = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -ExePath `"$ExePath`" -Port $Port"
    if ($publicList.Count) { $argList += " -PublicInterfaces `"$($publicList -join ';')`"" }
    $p = Start-Process powershell.exe -Verb RunAs -ArgumentList $argList -Wait -PassThru
    exit $p.ExitCode
}

# Nettoyage : nos règles + celles créées par la fenêtre « Autoriser l'accès » pour ce programme
Get-NetFirewallRule -Group 'PulseDeck' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
Get-NetFirewallApplicationFilter -Program $ExePath -ErrorAction SilentlyContinue |
    Get-NetFirewallRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule

New-NetFirewallRule -DisplayName 'PulseDeck (réseaux privés)' -Group 'PulseDeck' `
    -Description 'Dashboard PulseDeck sur le réseau local privé uniquement.' `
    -Direction Inbound -Action Allow -Program $ExePath -Protocol TCP -LocalPort $Port `
    -Profile Private -RemoteAddress LocalSubnet | Out-Null

if ($publicList.Count) {
    # Pas de règle de blocage (elle l'emporterait) : le profil Public reste fermé par défaut,
    # sauf pour PulseDeck sur ces cartes précises et depuis leur sous-réseau local.
    New-NetFirewallRule -DisplayName 'PulseDeck (réseau public autorisé)' -Group 'PulseDeck' `
        -Description "Autorisé par l'utilisateur sur : $($publicList -join ', ') (sous-réseau local uniquement)." `
        -Direction Inbound -Action Allow -Program $ExePath -Protocol TCP -LocalPort $Port `
        -Profile Public -InterfaceAlias $publicList -RemoteAddress LocalSubnet | Out-Null
    Write-Host "Pare-feu configuré : PulseDeck autorisé sur les réseaux privés et, en profil Public, uniquement sur : $($publicList -join ', ') (port $Port, sous-réseau local)." -ForegroundColor Green
    return
}

New-NetFirewallRule -DisplayName 'PulseDeck (bloqué sur réseaux publics)' -Group 'PulseDeck' `
    -Description 'PulseDeck ne doit jamais être joignable sur un réseau public.' `
    -Direction Inbound -Action Block -Program $ExePath -Profile Public | Out-Null

Write-Host "Pare-feu configuré : PulseDeck autorisé sur les réseaux privés (port $Port), bloqué sur les réseaux publics." -ForegroundColor Green

$public = Get-NetConnectionProfile -ErrorAction SilentlyContinue | Where-Object { $_.NetworkCategory -eq 'Public' }
foreach ($n in $public) {
    Write-Host ""
    Write-Host "Attention : le réseau « $($n.Name) » ($($n.InterfaceAlias)) est en profil PUBLIC." -ForegroundColor Yellow
    Write-Host "Si c'est votre réseau domestique, passez-le en « Privé » :"
    Write-Host "  Paramètres → Réseau et Internet → $($n.InterfaceAlias) → Type de profil réseau : Privé"
}
