param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install Visual Studio x64 C++ build tools.' }
$env:PATH = "$(Split-Path $vswhere);$env:PATH"
$obj = "$PSScriptRoot\..\.deps\direct"
New-Item -ItemType Directory -Force $obj,$Output | Out-Null
$out = (Resolve-Path $Output).Path
& $env:ComSpec /c "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cd /d `"$obj`" && cl /nologo /std:c++17 /O2 /MT /EHsc `"$PSScriptRoot\direct_audio.cpp`" ole32.lib mmdevapi.lib /link /OUT:`"$out\BeamAudio.exe`""
if ($LASTEXITCODE) { throw 'Direct game audio build failed. Use Windows SDK 10.0.22000 or later.' }
