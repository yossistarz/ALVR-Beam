# Run with PowerShell 7.4+ and .NET 10. Does not install drivers or launch SteamVR.
param([switch]$Direct,[string]$OutputDirectory,[string]$FFmpegDirectory)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$output = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { "$root\Build\Windows" }
if (Get-Process AVTL.Streamer -ErrorAction SilentlyContinue | Where-Object Path -eq "$output\AVTL.Streamer.exe") {
    throw 'Close ALVR Beam Streamer before publishing the Windows build.'
}
dotnet publish "$PSScriptRoot\AVTL.Streamer.csproj" -c Release --nologo -o $output
if ($Direct) {
    & "$root\Native\BuildLink.ps1" -Output $output
    & "$root\Native\BuildDirect.ps1" -Output $output
    if (!$FFmpegDirectory) {
        $exe = Get-Command ffmpeg.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($exe -and (Split-Path $exe.Source -Parent | Split-Path -Leaf) -eq 'bin') {
            $dist = Split-Path (Split-Path $exe.Source)
            if ((Split-Path $dist -Leaf) -match '^ffmpeg-[\w.-]+-(full|essentials)_build$') { $FFmpegDirectory = $dist }
        }
    }
    if ($FFmpegDirectory) {
        $dist = (Resolve-Path -LiteralPath $FFmpegDirectory).Path
        if (Get-ChildItem -LiteralPath "$dist\bin" -Filter '*.dll') { throw 'Use a static FFmpeg build, not shared DLLs.' }
        New-Item -ItemType Directory -Force "$output\FFmpeg\bin" | Out-Null
        Copy-Item -LiteralPath "$dist\LICENSE","$dist\README.txt" -Destination "$output\FFmpeg"
        Copy-Item -LiteralPath "$dist\bin\ffmpeg.exe" -Destination "$output\FFmpeg\bin"
    } else {
        Write-Warning 'No static FFmpeg package found. For a portable build pass -FFmpegDirectory with the extracted Gyan build folder.'
    }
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
