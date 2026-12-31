param([string]$Editor = 'C:\Program Files\Unity\Hub\Editor\6000.3.5f2\Editor')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$deps = "$root\.deps"
$alvr = "$deps\alvr"
$plugins = "$root\Beam\Assets\Plugins\Android\arm64-v8a"
$assets = "$root\Beam\Assets\StreamingAssets"
New-Item -Force -ItemType Directory $plugins, $assets, $deps | Out-Null
& "$PSScriptRoot\BuildLink.ps1" -Editor $Editor -Output $plugins
& "$PSScriptRoot\Prepare.ps1"
if (Test-Path "$deps\cargo\bin\cargo.exe") {
    $env:RUSTUP_HOME = "$deps\rustup"
    $env:CARGO_HOME = "$deps\cargo"
    $env:RUSTUP_TOOLCHAIN = '1.88.0'
    $env:PATH = "$env:CARGO_HOME\bin;$env:PATH"
}
$tools = "$Editor\Data\PlaybackEngines\AndroidPlayer\NDK\toolchains\llvm\prebuilt\windows-x86_64\bin"
$env:PATH = "$tools;$env:PATH"
$env:CARGO_TARGET_AARCH64_LINUX_ANDROID_LINKER = "$tools\aarch64-linux-android29-clang.cmd"
$env:CC_aarch64_linux_android = $env:CARGO_TARGET_AARCH64_LINUX_ANDROID_LINKER
$env:CXX_aarch64_linux_android = "$tools\aarch64-linux-android29-clang++.cmd"
$env:AR_aarch64_linux_android = "$tools\llvm-ar.exe"
$env:CARGO_TARGET_AARCH64_LINUX_ANDROID_RUSTFLAGS = '-C link-arg=-Wl,-z,max-page-size=16384 -C link-arg=-Wl,-soname,libalvr_client_core.so -C strip=symbols'
Push-Location "$alvr\alvr\client_core"
try {
    cargo build --release --target aarch64-linux-android --locked --quiet -p alvr_client_core
    cbindgen --quiet --output "$deps\alvr.h"
    Copy-Item "$alvr\target\aarch64-linux-android\release\libalvr_client_core.so" $plugins
    Copy-Item LICENSE "$assets\ALVR-LICENSE.txt"
    & "$tools\clang++.exe" --target=aarch64-linux-android29 -std=c++17 -O2 -Wall -Wextra -Werror -fPIC -shared `
        "-I$deps" "$PSScriptRoot\bridge.cpp" "-L$plugins" -lalvr_client_core -lEGL -lGLESv3 -llog -landroid `
        -static-libstdc++ '-Wl,-z,max-page-size=16384,-z,defs' -o "$plugins\libavtl.so"
} finally { Pop-Location }
