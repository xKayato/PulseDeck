<#
.SYNOPSIS
  Désinstalle PulseDeck (fichiers, raccourcis, démarrage automatique, règles de pare-feu).
  La configuration (%APPDATA%\PulseDeck : PIN, token, profils) est conservée, sauf avec -RemoveData.
#>
param(
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\PulseDeck'),
    [switch] $RemoveData,
    [switch] $KeepFirewall
)
$ErrorActionPreference = 'Stop'
Write-Host "PulseDeck — désinstallation" -ForegroundColor White

Get-Process PulseDeck -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

foreach ($lnk in (Join-Path ([Environment]::GetFolderPath('Startup')) 'PulseDeck.lnk'),
                 (Join-Path ([Environment]::GetFolderPath('Programs')) 'PulseDeck.lnk')) {
    if (Test-Path $lnk) { Remove-Item $lnk; Write-Host "  ✔ Raccourci supprimé : $lnk" -ForegroundColor Green }
}

# Raccourci du Bureau et entrée « Applications installées » (créés par PulseDeck-Setup.exe)
$desk = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'PulseDeck.lnk'
if (Test-Path $desk) { Remove-Item $desk }
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PulseDeck' -ErrorAction SilentlyContinue

$exe = Join-Path $InstallDir 'PulseDeck.exe'
# Garde-fou : on ne supprime qu'un dossier d'installation PulseDeck (exe présent, pas un lecteur ni un dossier système)
$full = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
if ((Test-Path $InstallDir) -and (-not (Test-Path $exe) -or $full.Length -le 3)) {
    Write-Host "Dossier refusé : $InstallDir n'est pas une installation PulseDeck." -ForegroundColor Red
    exit 1
}
if (-not $KeepFirewall -and (Get-NetFirewallRule -Group 'PulseDeck' -ErrorAction SilentlyContinue)) {
    $fw = Join-Path $InstallDir 'scripts\firewall-remove.ps1'
    if (-not (Test-Path $fw)) { $fw = Join-Path $PSScriptRoot 'scripts\firewall-remove.ps1' }
    if (Test-Path $fw) { & $fw -ExePath $exe }
}

if (Test-Path $InstallDir) {
    # Le script peut s'exécuter depuis le dossier d'installation : suppression différée si nécessaire
    try {
        Remove-Item $InstallDir -Recurse -Force
        Write-Host "  ✔ Dossier supprimé : $InstallDir" -ForegroundColor Green
    } catch {
        Start-Process cmd.exe -WindowStyle Hidden -ArgumentList "/c timeout /t 2 >nul & rmdir /s /q `"$InstallDir`""
        Write-Host "  ✔ Dossier supprimé dans quelques secondes : $InstallDir" -ForegroundColor Green
    }
}

$data = Join-Path $env:APPDATA 'PulseDeck'
if ($RemoveData -and (Test-Path $data)) {
    Remove-Item $data -Recurse -Force
    Write-Host "  ✔ Configuration, PIN, token et profils supprimés" -ForegroundColor Green
} elseif (Test-Path $data) {
    Write-Host "  Configuration conservée dans $data (relancez avec -RemoveData pour l'effacer)." -ForegroundColor Yellow
}
Write-Host "PulseDeck est désinstallé." -ForegroundColor Green
