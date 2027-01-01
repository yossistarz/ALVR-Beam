# Keep the upstream checkout pristine. Only the ignored worktree receives our patches.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$source = "$root\upstream\alvr"
$work = "$root\.deps\alvr"
$pin = 'a9f6542fa507a841f40ab4f3fcb531427cd02550'
if (!(Test-Path "$source\.git") -or (git -C $source rev-parse HEAD) -ne $pin) {
    throw 'Expected the ALVR 20.14.1 submodule. Run setup.bat.'
}
if (!(Test-Path "$work\.git")) {
    git -C $source worktree add --detach $work $pin
}
if ((git -C $work rev-parse HEAD) -ne $pin) {
    throw 'Unexpected native build checkout under .deps\alvr. Preserve any local changes before replacing it.'
}
# The final adapter changes lines introduced by client.patch.
& "$PSScriptRoot\Unlayer.ps1" $work "$PSScriptRoot\waiting.patch"
& "$PSScriptRoot\Unlayer.ps1" $work "$PSScriptRoot\link-client.patch"
foreach ($file in 'client.patch','frames.patch','depth-codec.patch','depth-client.patch','link-client.patch','video-recovery.patch') {
    $patch = "$PSScriptRoot\$file"
    $PSNativeCommandUseErrorActionPreference = $false
    git -C $work apply --check --reverse --ignore-space-change --recount $patch 2>$null
    $applied = $LASTEXITCODE -eq 0
    $PSNativeCommandUseErrorActionPreference = $true
    if (!$applied) {
        git -C $work apply --ignore-space-change --recount $patch
    }
}
Copy-Item "$PSScriptRoot\beam_depth.rs" "$work\alvr\client_core\src\beam_depth.rs"
Copy-Item "$PSScriptRoot\video_recovery.rs" "$work\alvr\client_core\src\video_recovery.rs"
git -C $work apply --ignore-space-change --recount "$PSScriptRoot\waiting.patch"
Copy-Item "$PSScriptRoot\waiting.rs" "$work\alvr\client_core\src\waiting.rs"
