@echo off
setlocal
cd /d "%~dp0" || exit /b 1
if not exist "Build\Windows\AVTL.Streamer.exe" (
    echo Run setup.bat and build.bat before starting ALVR Beam Streamer.
    exit /b 1
)
pwsh -NoProfile -Command "$ErrorActionPreference='Stop'; $app=(Resolve-Path '.\Build\Windows\AVTL.Streamer.exe').Path; if (Get-Process AVTL.Streamer -ErrorAction SilentlyContinue | Where-Object Path -eq $app) { Write-Host 'ALVR Beam Streamer is already running.' } else { Start-Process -FilePath $app -WorkingDirectory (Split-Path $app) }"
exit /b %errorlevel%
