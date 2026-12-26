@echo off
setlocal
cd /d "%~dp0" || exit /b 1
if not exist "Build\Direct\beam_server_core.dll" (
    echo Build Direct first: pwsh -File .\Streamer\Build.ps1 -Direct -OutputDirectory .\Build\Direct
    exit /b 1
)
start "" "Build\Direct\AVTL.Streamer.exe" --direct
