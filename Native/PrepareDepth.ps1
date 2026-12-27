param([Parameter(Mandatory)][string]$Work,[switch]$OpenVR)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ((git -C $Work rev-parse HEAD) -ne 'a9f6542fa507a841f40ab4f3fcb531427cd02550') {
    throw 'Depth patches require ALVR 20.14.1.'
}
$files = @('depth-codec.patch','depth-server.patch')
if ($OpenVR) { $files += 'depth-openvr.patch' }
foreach ($file in $files) {
    $patch = "$PSScriptRoot\$file"
    $PSNativeCommandUseErrorActionPreference = $false
    git -C $Work apply --check --reverse --ignore-space-change --recount $patch 2>$null
    $applied = $LASTEXITCODE -eq 0
    $PSNativeCommandUseErrorActionPreference = $true
    if (!$applied) { git -C $Work apply --ignore-space-change --recount $patch }
}
$module = "$Work\alvr\server_core\src\beam_depth.rs"
if (!(Test-Path $module) -or (Get-FileHash $module).Hash -ne (Get-FileHash "$PSScriptRoot\beam_depth.rs").Hash) {
    Copy-Item "$PSScriptRoot\beam_depth.rs" $module
}
