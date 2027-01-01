# Run with PowerShell 7.4+ and .NET 10. Does not install drivers or launch SteamVR.
param([switch]$Direct,[string]$OutputDirectory,[string]$FFmpegDirectory,
    [ValidateSet('x64','arm64')][string]$Architecture='x64',[switch]$SelfContained)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
& "$root\Tests\VerifyPanelEndpoints.ps1"
$Architecture = $Architecture.ToLowerInvariant()
$arm = $Architecture -eq 'arm64'
$output = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) }
          elseif ($arm) { "$root\Build\Windows-arm64" } else { "$root\Build\Windows" }
function Assert-Architecture([string]$file) {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($file))
    try {
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadUInt32()
        $expected = if ($arm) { 0xaa64 } else { 0x8664 }
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne $expected) {
            throw "Expected a Windows $Architecture binary: $file. Use a separate output folder per architecture."
        }
    } finally { $reader.Dispose() }
}
if (Test-Path "$output\AVTL.Streamer.exe") { Assert-Architecture "$output\AVTL.Streamer.exe" }
if (Get-Process AVTL.Streamer -ErrorAction SilentlyContinue | Where-Object Path -eq "$output\AVTL.Streamer.exe") {
    throw 'Close ALVR Beam Streamer before publishing the Windows build.'
}
if ($arm -and !$FFmpegDirectory) { throw 'Pass -FFmpegDirectory with an extracted static winarm64 GPL FFmpeg build.' }
if ($FFmpegDirectory) { Assert-Architecture "$FFmpegDirectory\bin\ffmpeg.exe" }
$bundleRuntime = ($arm -or $SelfContained).ToString().ToLowerInvariant()
dotnet publish "$PSScriptRoot\AVTL.Streamer.csproj" -c Release --nologo -r "win-$Architecture" --self-contained $bundleRuntime -o $output
Assert-Architecture "$output\AVTL.Streamer.exe"
Assert-Architecture "$output\WebView2Loader.dll"
if ($arm -or $SelfContained) {
    Assert-Architecture "$output\coreclr.dll"
    $runtime = Get-Content "$output\AVTL.Streamer.runtimeconfig.json" -Raw | ConvertFrom-Json
    $packages = (Get-Content "$PSScriptRoot\obj\project.assets.json" -Raw | ConvertFrom-Json -AsHashtable).packageFolders.Keys
    foreach ($framework in $runtime.runtimeOptions.includedFrameworks) {
        $name = $framework.name.ToLowerInvariant()
        $folder = $packages | ForEach-Object { Join-Path $_ "$name.runtime.win-$Architecture\$($framework.version)" } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (!$folder) { throw "Missing runtime notices for $name" }
        Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(LICENSE|THIRD-PARTY-NOTICES)(\.txt)?$' |
            ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination "$output\$name-$($_.Name)" }
    }
}
if ($Direct -or $arm) {
    & "$root\Native\BuildLink.ps1" -Output $output -Architecture $Architecture
    & "$root\Native\BuildDirect.ps1" -Output $output -Architecture $Architecture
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
        Assert-Architecture "$dist\bin\ffmpeg.exe"
        if ($arm) { Copy-Item -LiteralPath "$dist\LICENSE.txt" -Destination "$output\FFmpeg" }
        else { Copy-Item -LiteralPath "$dist\LICENSE","$dist\README.txt" -Destination "$output\FFmpeg" }
        Copy-Item -LiteralPath "$dist\bin\ffmpeg.exe" -Destination "$output\FFmpeg\bin"
    } else {
        Write-Warning 'No static FFmpeg package found. For a portable build pass -FFmpegDirectory with the extracted Gyan build folder.'
    }
    foreach ($file in 'beam_server_core.dll','Beam Dashboard.exe','BeamAudio.exe') { Assert-Architecture "$output\$file" }
    if ($arm) { Assert-Architecture "$output\libunwind.dll" }
    if ($arm -or (Test-Path "$output\beam_link.dll")) { Assert-Architecture "$output\beam_link.dll" }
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
