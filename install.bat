@echo off
rem PulseDeck - installation en un clic (aucun droit administrateur requis)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
echo.
pause
