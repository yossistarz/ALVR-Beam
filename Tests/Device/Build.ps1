$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"
$vs = & vswhere.exe -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Visual Studio C++ build tools required' }
$out = "$root\Build\DeviceTests"
New-Item -ItemType Directory -Force $out | Out-Null
$sdk = "$root\upstream\alvr\openvr"
if (!(Test-Path "$sdk\headers\openvr.h")) { throw 'Run setup.bat to fetch the pinned OpenVR SDK' }
& $env:ComSpec /c "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cd /d `"$out`" && cl /nologo /O2 /std:c++17 /EHsc /W4 /I`"$sdk\headers`" `"$PSScriptRoot\Scene.cpp`" `"$sdk\lib\win64\openvr_api.lib`" d3d11.lib dxgi.lib"
if ($LASTEXITCODE) { throw 'OpenVR test scene build failed' }
Copy-Item "$sdk\bin\win64\openvr_api.dll" $out
