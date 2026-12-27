param([switch]$Nvenc)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$out = "$root\Build\DeviceTests"
New-Item -ItemType Directory -Force $out | Out-Null
$env:CARGO_HOME = "$root\.deps\cargo"
$env:RUSTUP_HOME = "$root\.deps\rustup"
$env:RUSTUP_TOOLCHAIN = '1.88.0'
$env:PATH = "$env:CARGO_HOME\bin;$env:PATH"
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$env:PATH = "$(Split-Path $vswhere);$env:PATH"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install Visual Studio x64 C++ build tools.' }
$extra = ''
if ($Nvenc) {
    & "$root\Native\BuildNvenc.ps1" -Output $out
    $extra = "/DBEAM_NVENC `"$root\.deps\direct\beam_nvenc.lib`" dxgi.lib"
}
& $env:ComSpec /c "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cd /d `"$out`" && cl /nologo /std:c++17 /O2 /EHsc /W4 `"$PSScriptRoot\DepthCapture.cpp`" d3d11.lib $extra"
& "$out\DepthCapture.exe"
$work = "$root\.deps\direct-alvr"
if (!(Test-Path "$work\.git")) { throw 'Build the Direct Streamer first.' }
& "$root\Native\PrepareDepth.ps1" -Work $work
Push-Location $work
try { cargo test --locked --release --quiet -p alvr_server_core --lib beam_depth::tests -j 4 }
finally { Pop-Location }
