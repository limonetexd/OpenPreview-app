@echo off
rem Installs OpenPreview for the current user. Options go to install.ps1 (-NoStartup, -NoDependencies, -InstallDir).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
echo.
pause
