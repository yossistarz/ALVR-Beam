param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$env:PATH = "$(Split-Path $vswhere);$env:PATH"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install Visual Studio x64 C++ build tools.' }
$include = "$PSScriptRoot\..\upstream\alvr\alvr\server_openvr\cpp\alvr_server"
$obj = "$PSScriptRoot\..\.deps\direct"
New-Item -ItemType Directory -Force $obj,$Output | Out-Null
$out = (Resolve-Path $Output).Path
& $env:ComSpec /c "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cd /d `"$obj`" && cl /nologo /std:c++17 /O2 /MT /EHsc /LD /I`"$include`" `"$PSScriptRoot\direct_nvenc.cpp`" d3d11.lib dxgi.lib /link /OUT:`"$out\beam_nvenc.dll`" /IMPLIB:beam_nvenc.lib"
if ($LASTEXITCODE) { throw 'Direct NVENC build failed.' }
Get-Content "$include\nvEncodeAPI.h" -TotalCount 26 | Set-Content "$out\NVENC-LICENSE.txt"
