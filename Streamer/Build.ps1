# Run with PowerShell 7.4+ and .NET 10. Does not install drivers or launch SteamVR.
param([switch]$Direct,[string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$output = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { "$root\Build\Windows" }
if (Get-Process AVTL.Streamer -ErrorAction SilentlyContinue | Where-Object Path -eq "$output\AVTL.Streamer.exe") {
    throw 'Close ALVR Beam Streamer before publishing the Windows build.'
}
dotnet publish "$PSScriptRoot\AVTL.Streamer.csproj" -c Release --nologo -o $output
if ($Direct) {
    & "$root\Native\BuildDirect.ps1" -Output $output
    Get-Item "$output\AVTL.Streamer.exe", "$output\beam_server_core.dll"
    return
}
if (!(Test-Path "$output\ALVR\ALVR Dashboard.exe")) {
    New-Item -ItemType Directory -Force "$root\.deps" | Out-Null
    $archive = "$root\.deps\alvr.zip"
    if (!(Test-Path $archive)) {
        Invoke-WebRequest 'https://github.com/alvr-org/ALVR/releases/download/v20.14.1/alvr_streamer_windows.zip' -OutFile $archive
    }
    if ((Get-FileHash $archive).Hash -ne '6FBB85432822E9E3162D29B2919CD843BD9805262AEF0C4797FFEC7C57654A83') {
        throw 'Windows ALVR 20.14.1 checksum mismatch'
    }
    Expand-Archive $archive -DestinationPath "$output\ALVR"
}
Get-Item "$output\AVTL.Streamer.exe", "$output\ALVR\ALVR Dashboard.exe"
