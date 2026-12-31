# Two synthetic peers; no APK, listening LAN control port, or production pairing.
param([string]$Editor = 'C:\Program Files\Unity\Hub\Editor\6000.3.5f2\Editor')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$sdk = $env:BEAM_PUNCH_SDK
if (!$sdk) { $sdk = Join-Path (Split-Path $root) 'UdpWholePunchSdk' }
$src = "$root\Native\Link"
$bin = "$root\.deps\link-bin"
New-Item -ItemType Directory -Force $bin | Out-Null
$binary = Join-Path $bin ("fixture-" + [guid]::NewGuid().ToString('N'))
$remote = '/data/local/tmp/' + (Split-Path $binary -Leaf)
Push-Location $sdk
try {
    if (Test-Path '.\.tools\go\bin\go.exe') {
        $env:PATH = "$sdk\.tools\go\bin;$env:PATH"
        $env:GOPATH = "$sdk\.tools\gopath"
    }
    $env:CGO_ENABLED = '1'
    if (Test-Path '.\.tools\llvm\bin\clang.exe') {
        $env:PATH = "$sdk\.tools\llvm\bin;$env:PATH"
        $env:CC = 'clang'
    }
    $files = @("$src\bridge.go","$src\main.go","$src\bridge_test.go")
    go test -c -trimpath -o "$binary.exe" @files
    $env:GOOS = 'android'
    $env:GOARCH = 'arm64'
    $env:CC = "`"$Editor\Data\PlaybackEngines\AndroidPlayer\NDK\toolchains\llvm\prebuilt\windows-x86_64\bin\aarch64-linux-android29-clang.cmd`""
    go test -c -trimpath -o $binary @files
    adb start-server
    $records = @()
    for ($i = 0; $i -lt 6 -and !$records.Count; $i++) {
        Start-Sleep -Milliseconds 500
        $records = @(adb mdns services | Where-Object { $_ -match '_adb-tls-connect' })
    }
    if (@($records | ForEach-Object { ($_ -split '\s+')[0] } | Sort-Object -Unique).Count -eq 1) {
        foreach ($record in $records) {
            if ($record -match '\s+(\d+\.\d+\.\d+\.\d+:\d+)\s*$') { $null = adb connect $Matches[1] }
        }
    }
    $transport = $null
    foreach ($row in (adb devices -l)) {
        if ($row -notmatch 'model:X4000\b.*transport_id:(\d+)') { continue }
        $n = $Matches[1]
        $serial = adb -t $n shell getprop ro.serialno
        if ((adb -t $n shell getprop ro.product.model) -eq 'X4000' -and $serial -and
            ($records | Where-Object { $_.StartsWith("adb-$serial-") })) {
            if ($transport -and $serial -ne $verified) { throw 'Multiple Beam Pros connected.' }
            $verified = $serial
            $transport = $n
        }
    }
    if (!$transport) { throw 'No verified paired Beam Pro on Wi-Fi.' }
    $port = Get-Random -Minimum 42000 -Maximum 47000
    $env:BEAM_LINK_TEST_PORT = "$port"
    adb -t $transport push $binary $remote
    $pushed = $true
    adb -t $transport shell chmod 700 $remote
    $pc = Start-Process "$binary.exe" -ArgumentList '-test.run=TestDeviceBridge','-test.v','-test.timeout=45s' `
        -NoNewWindow -PassThru -RedirectStandardOutput "$binary.log"
    for ($i = 0; $i -lt 50 -and !$pc.HasExited; $i++) {
        if (Select-String -Quiet -Path "$binary.log" -Pattern 'Ready for paired') { break }
        Start-Sleep -Milliseconds 100
    }
    if ($pc.HasExited) { throw 'Test listener not available' }
    adb -t $transport reverse --no-rebind "tcp:$port" "tcp:$port"
    $mapped = $true
    adb -t $transport shell "BEAM_LINK_TEST_PORT=$port $remote -test.run=TestDeviceBridge -test.v -test.timeout=40s"
    if (!$pc.WaitForExit(46000) -or $pc.ExitCode -ne 0) { throw 'PC fixture failed' }
} finally {
    $PSNativeCommandUseErrorActionPreference = $false
    if ($mapped) { adb -t $transport reverse --remove "tcp:$port" }
    if ($pushed) { adb -t $transport shell rm -f $remote }
    if ($pc -and !$pc.HasExited) { $pc.WaitForExit(46000) | Out-Null }
    if (Test-Path "$binary.log") { Get-Content "$binary.log" }
    Remove-Item -LiteralPath $binary,"$binary.exe","$binary.log" -ErrorAction SilentlyContinue
    Pop-Location
}
