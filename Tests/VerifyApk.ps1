param([string]$Editor = 'C:\Program Files\Unity\Hub\Editor\6000.3.5f2\Editor', [switch]$Replay, [switch]$MotionReplay, [switch]$DepthHD, [switch]$ForwardDepth)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot
$apk = "$root\Build\ALVR-Beam.apk"
if ($Replay) { $apk = "$root\Build\DeviceTests\AVTL-Replay.apk" }
if ($MotionReplay) { $apk = "$root\Build\DeviceTests\AVTL-Motion.apk" }
if ($DepthHD) { $apk = "$root\Build\DeviceTests\AVTL-DepthHD.apk" }
if ($ForwardDepth) { $apk = "$root\Build\DeviceTests\AVTL-Forward.apk" }
$android = "$Editor\Data\PlaybackEngines\AndroidPlayer"
$tools = "$android\SDK\build-tools\36.0.0"
$env:JAVA_HOME = "$android\OpenJDK"
& "$tools\apksigner.bat" verify $apk
$app = & "$tools\aapt.exe" dump badging $apk | Out-String
foreach ($tag in "package: name='com.avtl.beam'", "application-label:'ALVR Beam'", "native-code: 'arm64-v8a'",
                 "launchable-activity: name='ai.nreal.activitylife.NRXRActivity'",
                 'android.permission.SYSTEM_ALERT_WINDOW',
                 'android.permission.INTERNET', 'android.permission.WAKE_LOCK', 'android.permission.ACCESS_WIFI_STATE') {
    if (!$app.Contains($tag)) { throw "Missing $tag" }
}
if (!$app.Contains('android.permission.RECORD_AUDIO')) { throw 'Missing optional headset microphone permission' }
$manifest = & "$tools\aapt.exe" dump xmltree $apk AndroidManifest.xml | Out-String
if ($manifest -notmatch 'unityplayer\.SkipPermissionsDialog[^\r\n]*\r?\n[^\r\n]*0xffffffff') {
    throw 'Microphone permission must be requested only from the remote'
}
if (!$manifest.Contains('nreal_sdk') -or !$manifest.Contains('1|XrealLight|2|XrealAir')) {
    throw 'XREAL runtime metadata missing'
}
$hostActivity = ($manifest -split 'E: activity \(' | Where-Object { $_.Contains('ai.nreal.activitylife.UnityPlayerActivity') })
if (!$hostActivity -or $hostActivity -notmatch 'android:supportsPictureInPicture[^\r\n]*0xffffffff') {
    throw 'Picture-in-picture must be enabled on the XREAL Unity activity'
}
foreach ($tag in 'nr_features','multiResume','ai.nreal.activitylife.UnityPlayerActivity',
                 'com.avtl.beam.WinKeyService','android.permission.BIND_ACCESSIBILITY_SERVICE',
                 'android.accessibilityservice.AccessibilityService') {
    if (!$manifest.Contains($tag)) { throw "Missing $tag in Android manifest" }
}
$resources = & "$tools\aapt2.exe" dump resources $apk | Out-String
if ($resources -notmatch 'xml/avtl_win_key\s+\(\)\s+\(file\)\s+(\S+\.xml)') {
    throw 'Missing Windows key service resource'
}
$service = & "$tools\aapt.exe" dump xmltree $apk $Matches[1] | Out-String
if ($service -notmatch 'canRequestFilterKeyEvents.*0xffffffff' -or
    $service -notmatch 'canRetrieveWindowContent.*0x0\b' -or $service.Contains('accessibilityFlags')) {
    throw 'Win key filter must be opt-in at runtime without screen access'
}
$zip = [IO.Compression.ZipFile]::OpenRead($apk)
try {
    if (Test-Path "$root\Beam\Assets\Plugins\Android\arm64-v8a\libbeam_link.so") {
        if (!$zip.GetEntry('lib/arm64-v8a/libbeam_link.so').Length) { throw 'Missing Direct networking SDK' }
        if (!$zip.GetEntry('assets/DirectLink-NOTICES.txt').Length) { throw 'Missing Direct networking notices' }
    }
    foreach ($asset in 'index.html','computers.css','manage.css','coordinator.css','suggestions.css','native.css','computers.js','views.js','coordinator.js','native.js') {
        $entry = $zip.GetEntry("assets/Panels/$asset")
        if (!$entry.Length) { throw "Missing device panel asset: $asset" }
        $stream = $entry.Open()
        try {
            $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
            if ($actual -ne (Get-FileHash "$root\Beam\Assets\StreamingAssets\Panels\$asset").Hash) {
                throw "Stale device panel asset: $asset"
            }
        } finally { $stream.Dispose() }
    }
    foreach ($path in 'assets/ALVR-LICENSE.txt','assets/bin/Data/UnitySubsystems/XREALXRPlugin/UnitySubsystemsManifest.json',
             'lib/arm64-v8a/libil2cpp.so','lib/arm64-v8a/libXREALXRPlugin.so','lib/arm64-v8a/libavtl.so','lib/arm64-v8a/libalvr_client_core.so') {
        if (!$zip.GetEntry($path).Length) { throw "Missing $path" }
    }
} finally { $zip.Dispose() }
Get-Item $apk | Select-Object FullName,Length,LastWriteTime
