param([Parameter(Mandatory)][string]$Work,[Parameter(Mandatory)][string]$Patch)
$PSNativeCommandUseErrorActionPreference = $false
git -C $Work apply --check --reverse --ignore-space-change --recount $Patch 2>$null
if ($LASTEXITCODE -eq 0) {
    $PSNativeCommandUseErrorActionPreference = $true
    git -C $Work apply --reverse --ignore-space-change --recount $Patch
}
