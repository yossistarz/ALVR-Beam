@echo off
setlocal
cd /d "%~dp0" || exit /b 1
pwsh -NoProfile -File ".\Build.ps1" %*
if errorlevel 1 exit /b 1
pwsh -NoProfile -File ".\Streamer\Build.ps1"
exit /b %errorlevel%
