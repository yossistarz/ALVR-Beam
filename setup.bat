@echo off
setlocal
cd /d "%~dp0" || exit /b 1
pwsh -NoProfile -File ".\Setup.ps1" %*
exit /b %errorlevel%
