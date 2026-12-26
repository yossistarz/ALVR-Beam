param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install Visual Studio x64 C++ build tools.' }
$out = (Resolve-Path $Output).Path
$oldPath = $env:PATH
try {
    $env:PATH = "$(Split-Path $vswhere);$oldPath"
    & $env:ComSpec /c "call `"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && cd /d `"$out`" && cl /nologo /std:c++17 /O2 /MT /EHsc /LD `"$PSScriptRoot\BeamGpu.cpp`" /link /NOIMPLIB /OUT:BeamGpu.dll"
    if ($LASTEXITCODE) { throw 'Beam GPU plugin build failed.' }
    Remove-Item -LiteralPath "$out\BeamGpu.obj","$out\BeamGpu.exp"
} finally { $env:PATH = $oldPath }
