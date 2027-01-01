$ErrorActionPreference = 'Stop'
$panels = Join-Path (Split-Path $PSScriptRoot) 'Beam\Assets\StreamingAssets\Panels'
foreach ($file in Get-ChildItem $panels -File | Where-Object Extension -In '.js','.html','.css') {
    if (Select-String -LiteralPath $file.FullName -Pattern '(?:https?|wss?):[\\/]{2}' -Quiet) {
        throw "Embedded network address in $($file.Name). Production panels must use user-provided endpoints only."
    }
}
