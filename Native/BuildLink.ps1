param([string]$Output, [string]$Editor, [switch]$Test, [ValidateSet('x64','arm64')][string]$Architecture='x64')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$sdk = & "$PSScriptRoot\ResolveLink.ps1"
if (!(Get-Command go -ErrorAction SilentlyContinue) -and !(Test-Path "$sdk\.tools\go\bin\go.exe")) {
    if ($Test -or $env:BEAM_PUNCH_SDK -or $Architecture -eq 'arm64') { throw 'Install Go 1.27.5 to build Direct networking.' }
    Write-Warning 'Go is not installed. Only legacy networking is available.'
    return
}
$sdk = (Resolve-Path $sdk).Path
$src = @("$PSScriptRoot\Link\bridge.go","$PSScriptRoot\Link\main.go")
$saved = @{}
foreach ($key in 'PATH','GOPATH','GOOS','GOARCH','CGO_ENABLED','CC') {
    $saved[$key] = [Environment]::GetEnvironmentVariable($key)
}
Push-Location $sdk
try {
    if (Test-Path '.\.tools\go\bin\go.exe') {
        $env:PATH = "$sdk\.tools\go\bin;$env:PATH"
        $env:GOPATH = "$sdk\.tools\gopath"
    }
    $env:CGO_ENABLED = '1'
    if ($Editor) {
        $env:GOOS = 'android'
        $env:GOARCH = 'arm64'
        $env:CC = "`"$Editor\Data\PlaybackEngines\AndroidPlayer\NDK\toolchains\llvm\prebuilt\windows-x86_64\bin\aarch64-linux-android29-clang.cmd`""
        $name = 'libbeam_link.so'
    } else {
        $env:GOOS = 'windows'
        $env:GOARCH = 'amd64'
        if (Test-Path '.\.tools\llvm\bin\clang.exe') { $env:PATH = "$sdk\.tools\llvm\bin;$env:PATH" }
        if ($Architecture -eq 'arm64') {
            $env:GOARCH = 'arm64'
            $env:CC = 'aarch64-w64-mingw32-clang'
        } elseif (Test-Path '.\.tools\llvm\bin\clang.exe') { $env:CC = 'clang' }
        elseif (!$env:CC -and (Get-Command x86_64-w64-mingw32-clang.exe -ErrorAction SilentlyContinue)) {
            $env:CC = 'x86_64-w64-mingw32-clang'
        }
        $name = 'beam_link.dll'
    }
    if ($Test) {
        go test -timeout 45s @src "$PSScriptRoot\Link\bridge_test.go"
        go vet @src "$PSScriptRoot\Link\bridge_test.go"
        return
    }
    New-Item -ItemType Directory -Force "$root\.deps\link-bin",$Output | Out-Null
    go build -trimpath -buildmode=c-shared -o "$root\.deps\link-bin\$name" @src
    $notices = if ($Editor) { "$root\Beam\Assets\StreamingAssets" } else { $Output }
    $modules = go list -deps -f '{{with .Module}}{{if and (not .Main) (not .Replace)}}{{.Path}} {{.Version}}|{{.Dir}}{{end}}{{end}}' @src
    $licenses = @('UdpWholePunchSdk', (Get-Content -Raw .\LICENSE), "Go $(go env GOVERSION)", (Get-Content -Raw -LiteralPath "$(go env GOROOT)\LICENSE"))
    foreach ($module in ($modules | Where-Object { $_ } | Sort-Object -Unique)) {
        $label,$folder = $module -split '\|',2
        $files = Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(LICENSE|COPYING|NOTICE)(\..+)?$'
        if (!$files) { throw "No license notice for $label" }
        $licenses += $label
        foreach ($file in $files) { $licenses += Get-Content -Raw -LiteralPath $file.FullName }
    }
    $licenses -join "`n`n" | Set-Content -Encoding utf8NoBOM "$notices\DirectLink-NOTICES.txt"
    Copy-Item "$root\.deps\link-bin\$name" $Output
} finally {
    Pop-Location
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key,$saved[$key]) }
}
