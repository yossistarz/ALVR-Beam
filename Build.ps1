# PowerShell 7.4+, Unity 6000.3.5f2 with Android Build Support.
# Native prerequisites: Rust 1.88, rustup target add aarch64-linux-android,
# cargo install cbindgen --version 0.28.0 --locked, Visual Studio C++ tools.
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\6000.3.5f2\Editor',
    [switch]$ReuseNative,
    [switch]$PreferDepth,
    [switch]$ImportOnly,
    [switch]$Replay,
    [switch]$MotionReplay,
    [switch]$DepthHD,
    [switch]$ForwardDepth
)
if (@($Replay,$MotionReplay,$DepthHD,$ForwardDepth | Where-Object { $_.IsPresent }).Count -gt 1) {
    throw 'Choose one test build.'
}
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot
& .\Tests\VerifyPanelEndpoints.ps1
$sdk = '.deps\com.xreal.xr.tar.gz'
if (!(Test-Path $sdk) -or (Get-FileHash $sdk).Hash -ne 'FD7D0FCE103712E7ACC85BFCBB8B127007E1D84F64596EFB6C11580BEA058D90') {
    throw "Accept XREAL's terms at https://developer.xreal.com/download/ and save SDK 3.1.0 as $sdk"
}
if (!$ReuseNative -and !$ImportOnly) { & .\Native\Build.ps1 -Editor $Editor }
$log = "$PSScriptRoot\.deps\unity.log"
$arguments = "-batchmode -nographics -quit -projectPath `"$PSScriptRoot\Beam`" -buildTarget Android -logFile `"$log`""
if (!$ImportOnly) { $arguments += ' -executeMethod Avtl.AndroidBuild.Build' }
if ($Replay) { $arguments += ' -avtlReplay' }
if ($MotionReplay) { $arguments += ' -avtlMotionReplay' }
if ($DepthHD) { $arguments += ' -avtlDepthHD' }
if ($ForwardDepth) { $arguments += ' -avtlForwardDepth' }
if ($PreferDepth) { $arguments += ' -avtlPreferDepth' }
$process = Start-Process "$Editor\Unity.exe" -PassThru -ArgumentList $arguments
$process.WaitForExit()
if ($process.ExitCode -ne 0 -or (Select-String -Quiet -Path $log -Pattern 'Shader error in')) {
    Select-String -Path $log -Pattern 'error CS|Exception:|error:|failed|FAILURE:|Shader error in' | Select-Object -Last 10 -ExpandProperty Line
    throw "Unity failed. See $log"
}
if (!$ImportOnly) { & .\Tests\VerifyApk.ps1 -Editor $Editor -Replay:$Replay -MotionReplay:$MotionReplay -DepthHD:$DepthHD -ForwardDepth:$ForwardDepth }
