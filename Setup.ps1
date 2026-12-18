#Requires -Version 7.4
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\6000.3.5f2\Editor',
    [switch]$AcceptXreal
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot
if (!$IsWindows -or ![Environment]::Is64BitOperatingSystem) { throw 'Use 64-bit Windows.' }
Get-Command git,dotnet | Out-Null
if (!(dotnet --list-sdks | Where-Object { $_ -match '^10\.' })) { throw 'Install the .NET 10 SDK.' }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (!(Test-Path $vswhere) -or !(& $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath)) {
    throw 'Install Visual Studio 2022 with Desktop development with C++ and a Windows SDK.'
}
$android = "$Editor\Data\PlaybackEngines\AndroidPlayer"
foreach ($path in "$Editor\Unity.exe","$android\OpenJDK\bin\javac.exe","$android\NDK\toolchains\llvm",
         "$android\SDK\platforms\android-36\android.jar","$android\SDK\build-tools\36.0.0\aapt2.exe") {
    if (!(Test-Path $path)) { throw "Missing $path. Install Unity Android Build Support, SDK, NDK and OpenJDK." }
}
git submodule update --init --recursive --depth 1 -- upstream/alvr
$deps = "$PSScriptRoot\.deps"
New-Item -ItemType Directory -Force $deps | Out-Null
& .\Native\Prepare.ps1

function Download([string]$url, [string]$path, [string]$sha) {
    if (!(Test-Path $path)) {
        Invoke-WebRequest $url -OutFile "$path.download"
        if ((Get-FileHash "$path.download").Hash -ne $sha) { throw "Checksum failed for $url" }
        Move-Item -LiteralPath "$path.download" -Destination $path
    }
    if ((Get-FileHash $path).Hash -ne $sha) { throw "Unexpected checksum: $path" }
}

$sdk = "$deps\com.xreal.xr.tar.gz"
if (!(Test-Path $sdk) -and !$AcceptXreal) {
    Write-Host 'Review the XREAL SDK terms and privacy requirements at https://developer.xreal.com/download/'
    $reply = Read-Host 'Do you accept these terms and want to download SDK 3.1.0? Type YES to proceed'
    if ($reply -ne 'YES') { throw "Setup stopped. Supply the licensed SDK at $sdk to continue." }
}
Download 'https://public-resource.xreal.com/download/XREALSDK_Release_3.1.0.20251125/com.xreal.xr.tar.gz' $sdk `
    'FD7D0FCE103712E7ACC85BFCBB8B127007E1D84F64596EFB6C11580BEA058D90'

$env:RUSTUP_HOME = "$deps\rustup"
$env:CARGO_HOME = "$deps\cargo"
$env:PATH = "$env:CARGO_HOME\bin;$env:PATH"
if (!(Test-Path "$env:CARGO_HOME\bin\rustup.exe")) {
    Download 'https://static.rust-lang.org/rustup/archive/1.28.2/x86_64-pc-windows-msvc/rustup-init.exe' `
        "$deps\rustup-init.exe" '88d8258dcf6ae4f7a80c7d1088e1f36fa7025a1cfd1343731b4ee6f385121fc0'
    & "$deps\rustup-init.exe" -y --profile minimal --no-modify-path --default-toolchain none
}
$env:RUSTUP_TOOLCHAIN = '1.88.0'
if (!(rustup toolchain list | Where-Object { $_ -match '^1\.88\.0-x86_64-pc-windows-msvc' })) {
    rustup toolchain install 1.88.0 --profile minimal --no-self-update
}
if ('aarch64-linux-android' -notin (rustup target list --installed)) {
    rustup target add aarch64-linux-android
}
if (!(Test-Path "$env:CARGO_HOME\bin\cbindgen.exe") -or (cbindgen --version) -ne 'cbindgen 0.28.0') {
    cargo install cbindgen --version 0.28.0 --locked
}
dotnet restore .\Streamer\AVTL.Streamer.csproj --nologo
dotnet restore .\Tests\AVTL.Tests.csproj --nologo
Write-Host 'Ready. Close the Unity project and ALVR Beam Streamer, then run build.bat.'
