param([string]$Output = "$PSScriptRoot\..\.deps\direct", [ValidateSet('x64','arm64')][string]$Architecture='x64')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$source = "$root\upstream\alvr"
$work = "$root\.deps\direct-alvr"
$pin = 'a9f6542fa507a841f40ab4f3fcb531427cd02550'
if ((git -C $source rev-parse HEAD) -ne $pin -or (git -C "$source\openvr" rev-parse HEAD) -ne '4c85abcb7f7f1f02adaf3812018c99fc593bc341') {
    throw 'Initialize the pinned ALVR and OpenVR submodules first.'
}
if (!(Test-Path "$work\.git")) { git -C $source worktree add --quiet --detach $work $pin }
if ((git -C $work rev-parse HEAD) -ne $pin) { throw 'Unexpected Direct checkout revision.' }
New-Item -ItemType Directory -Force "$work\openvr\headers",$Output | Out-Null
Copy-Item "$source\openvr\headers\openvr_driver.h" "$work\openvr\headers"
& "$PSScriptRoot\Unlayer.ps1" $work "$PSScriptRoot\video-sender.patch"
& "$PSScriptRoot\Unlayer.ps1" $work "$PSScriptRoot\link-server.patch"
foreach ($file in 'direct.patch','direct-bitrate.patch') {
    $patch = "$PSScriptRoot\$file"
    $PSNativeCommandUseErrorActionPreference = $false
    git -C $work apply --check --reverse --ignore-space-change --recount $patch 2>$null
    $applied = $LASTEXITCODE -eq 0
    $PSNativeCommandUseErrorActionPreference = $true
    if (!$applied) { git -C $work apply --ignore-space-change --recount $patch }
}
& "$PSScriptRoot\PrepareDepth.ps1" -Work $work
git -C $work apply --ignore-space-change --recount "$PSScriptRoot\link-server.patch"
git -C $work apply --ignore-space-change --recount "$PSScriptRoot\video-sender.patch"
if (Test-Path "$root\.deps\cargo\bin\cargo.exe") {
    $env:CARGO_HOME = "$root\.deps\cargo"
    $env:RUSTUP_HOME = "$root\.deps\rustup"
    $env:RUSTUP_TOOLCHAIN = '1.88.0'
    $env:PATH = "$env:CARGO_HOME\bin;$env:PATH"
}
Push-Location $work
try {
    New-Item -ItemType Directory -Force .\alvr\dashboard\src\bin | Out-Null
    Copy-Item "$PSScriptRoot\direct_dashboard.rs" .\alvr\dashboard\src\bin\beam_dashboard.rs
    $targetArgs = @()
    $release = '.\target\release'
    if ($Architecture -eq 'arm64') {
        $targetArgs = @('--target','aarch64-pc-windows-gnullvm')
        $release = '.\target\aarch64-pc-windows-gnullvm\release'
        $env:CARGO_TARGET_AARCH64_PC_WINDOWS_GNULLVM_LINKER = 'aarch64-w64-mingw32-clang'
        $env:CC_aarch64_pc_windows_gnullvm = 'aarch64-w64-mingw32-clang'
        $env:AR_aarch64_pc_windows_gnullvm = 'aarch64-w64-mingw32-ar'
    }
    cargo build --locked --release --quiet -p alvr_server_core --lib -j 5 @targetArgs
    cargo build --locked --release --quiet -p alvr_dashboard --bin beam_dashboard -j 5 @targetArgs
    Copy-Item "$release\alvr_server_core.dll" "$Output\beam_server_core.dll"
    Copy-Item "$release\beam_dashboard.exe" "$Output\Beam Dashboard.exe"
    if ($Architecture -eq 'arm64') {
        $llvm = Split-Path (Split-Path (Get-Command aarch64-w64-mingw32-clang.exe).Source)
        Copy-Item "$llvm\aarch64-w64-mingw32\bin\libunwind.dll" $Output
        Copy-Item "$llvm\LICENSE.TXT" "$Output\LLVM-LICENSE.txt"
        & "$llvm\bin\llvm-strip.exe" --strip-debug "$Output\beam_server_core.dll" "$Output\Beam Dashboard.exe"
    }
} finally { Pop-Location }
if ($Architecture -eq 'x64') { & "$PSScriptRoot\BuildNvenc.ps1" -Output $Output }
& "$PSScriptRoot\BuildAudio.ps1" -Output $Output -Architecture $Architecture
