$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
if ($env:BEAM_PUNCH_SDK) {
    if (!(Test-Path "$env:BEAM_PUNCH_SDK\go.mod")) { throw 'Expected BEAM_PUNCH_SDK to point to an SDK checkout' }
    return (Resolve-Path $env:BEAM_PUNCH_SDK).Path
}
$version='v1.1.0'
$name="UdpWholePunchSdk-$version-source.zip"
$sdk="$root\.deps\UdpWholePunchSdk-$version"
$archive="$root\.deps\$name"
New-Item -Type Directory -Force "$root\.deps"|Out-Null
if (!(Test-Path $archive)) {
    Invoke-WebRequest "https://github.com/yossistarz/UdpWholePunchSdk/releases/download/$version/$name" -OutFile $archive
}
if ((Get-FileHash $archive).Hash -ne '9ace9de5c20e19eaf1f534a13b277ad0ecc1114a707286ba1e5ce3176841c029') {
    throw "SDK checksum mismatch: $archive"
}
Expand-Archive -LiteralPath $archive -DestinationPath $sdk -Force
return $sdk
