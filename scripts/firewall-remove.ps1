<#
.SYNOPSIS
  Supprime les règles de Pare-feu Windows de PulseDeck (droits administrateur demandés).
#>
param([string] $ExePath)
$ErrorActionPreference = 'Stop'

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $a = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if ($ExePath) { $a += " -ExePath `"$ExePath`"" }
    $p = Start-Process powershell.exe -Verb RunAs -ArgumentList $a -Wait -PassThru
    exit $p.ExitCode
}

Get-NetFirewallRule -Group 'PulseDeck' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
if ($ExePath -and (Test-Path $ExePath)) {
    Get-NetFirewallApplicationFilter -Program (Resolve-Path $ExePath).Path -ErrorAction SilentlyContinue |
        Get-NetFirewallRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
}
Write-Host "Règles de pare-feu PulseDeck supprimées." -ForegroundColor Green
