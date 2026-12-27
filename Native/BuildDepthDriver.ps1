# Build a separate driver candidate. Never replace a registered driver or its configuration.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$source = "$root\upstream\alvr"
$work = "$root\.deps\depth-openvr"
$pin = 'a9f6542fa507a841f40ab4f3fcb531427cd02550'
if ((git -C $source rev-parse HEAD) -ne $pin -or
    (git -C "$source\openvr" rev-parse HEAD) -ne '4c85abcb7f7f1f02adaf3812018c99fc593bc341') {
    throw 'Initialize the pinned ALVR and OpenVR submodules first.'
}
if (!(Test-Path "$work\.git")) { git -C $source worktree add --quiet --detach $work $pin }
& "$PSScriptRoot\PrepareDepth.ps1" -Work $work -OpenVR
New-Item -ItemType Directory -Force "$work\openvr\headers","$work\openvr\lib\win64" | Out-Null
Copy-Item "$source\openvr\headers\*.h" "$work\openvr\headers"
Copy-Item "$source\openvr\lib\win64\openvr_api.lib" "$work\openvr\lib\win64"
Copy-Item "$PSScriptRoot\DepthCapture.h" "$work\alvr\server_openvr\cpp\platform\win32"
if (Test-Path "$root\.deps\cargo\bin\cargo.exe") {
    $env:CARGO_HOME = "$root\.deps\cargo"
    $env:RUSTUP_HOME = "$root\.deps\rustup"
    $env:PATH = "$env:CARGO_HOME\bin;$env:PATH"
}
$env:RUSTUP_TOOLCHAIN = '1.88.0'
if (!$env:LIBCLANG_PATH -and (Test-Path "$root\.deps\depth-llvm\clang\native\libclang.dll")) {
    $env:LIBCLANG_PATH = "$root\.deps\depth-llvm\clang\native"
}
Push-Location $work
try {
    cargo build --locked --release --quiet -p alvr_server_openvr -j 5
    cargo build --locked --release --quiet -p alvr_dashboard --bin alvr_dashboard -j 5
    $output = "$root\Build\DepthDriver"
    New-Item -ItemType Directory -Force $output | Out-Null
    Copy-Item .\target\release\alvr_server_openvr.dll "$output\driver_alvr_server.dll"
    Copy-Item .\target\release\alvr_dashboard.exe "$output\ALVR Dashboard.exe"
    Copy-Item .\LICENSE "$output\ALVR-LICENSE.txt"
    Copy-Item "$source\openvr\LICENSE" "$output\OpenVR-LICENSE.txt"
    Get-Item "$output\driver_alvr_server.dll"
} finally { Pop-Location }
