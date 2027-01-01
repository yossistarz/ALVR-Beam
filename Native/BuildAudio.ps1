param([Parameter(Mandatory)][string]$Output, [ValidateSet('x64','arm64')][string]$Architecture='x64')
$ErrorActionPreference = 'Stop'
if ($Architecture -eq 'arm64') {
    $sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\Include" -Directory |
        Where-Object { Test-Path "$_\um\audioclientactivationparams.h" } |
        Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
    if (!$sdk) { throw 'Install the Windows 11 SDK for process loopback audio.' }
    New-Item -ItemType Directory -Force $Output | Out-Null
    & aarch64-w64-mingw32-clang++ -std=c++17 -O2 -static -DNTDDI_VERSION=0x0A00000B -idirafter "$sdk\um" `
        "$PSScriptRoot\direct_audio.cpp" -lole32 -lmmdevapi -o "$Output\BeamAudio.exe"
    if ($LASTEXITCODE) { throw 'ARM64 Direct game audio build failed.' }
    return
}
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install Visual Studio x64 C++ build tools.' }
$env:PATH = "$(Split-Path $vswhere);$env:PATH"
$obj = "$PSScriptRoot\..\.deps\direct"
New-Item -ItemType Directory -Force $obj,$Output | Out-Null
$out = (Resolve-Path $Output).Path
& $env:ComSpec /c "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cd /d `"$obj`" && cl /nologo /std:c++17 /O2 /MT /EHsc `"$PSScriptRoot\direct_audio.cpp`" ole32.lib mmdevapi.lib /link /OUT:`"$out\BeamAudio.exe`""
if ($LASTEXITCODE) { throw 'Direct game audio build failed. Use Windows SDK 10.0.22000 or later.' }
