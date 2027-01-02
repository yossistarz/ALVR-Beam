<#
.SYNOPSIS
Runs the ALVR Beam regression suite without a wearer. Requires .NET 10, Unity Android, Python and numpy.
.DESCRIPTION
-WindowsArProject runs the companion checkout's isolated walking, pointing and 6DoF scenarios after the phone replays.
-OpenVR also tests actual installed SteamVR tip geometry. Requires SteamVR, native build deps and MSVC.
-Device runs a controlled scene on an idle SteamVR host. Leave the paired Beam Pro unlocked,
Air 2 Ultra connected and stationary, ALVR Beam Streamer and SteamVR running with the PC already trusted.
Requires ffmpeg, adb, and both current APKs (Build.ps1 -Replay, then Build.ps1).
Installs the replay APK in place and restores the normal build even after a failed test.
Only the test build replays hand joints; it does not measure the accuracy of the optical sensors.
.EXAMPLE
pwsh -File .\Tests\Run.ps1 -WindowsArProject 'C:\repos\Personal\WindowsARSpace\Shell\AR-Beam'
.EXAMPLE
pwsh -File .\Tests\Run.ps1 -OpenVR
.EXAMPLE
pwsh -File .\Tests\Run.ps1 -Device -Serial IP:PORT -DeviceId HARDWARE_SERIAL -HostAddress PC_IP
#>
param(
    [string]$Editor = 'C:\Program Files\Unity\Hub\Editor\6000.3.5f2\Editor',
    [string]$WindowsArProject,
    [switch]$OpenVR, [switch]$Device,
    [string]$Serial, [string]$DeviceId, [string]$HostAddress
)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
python .\Tests\Device\test_display.py
if ($LASTEXITCODE) { throw 'Display detector tests failed' }
$android = "$Editor\Data\PlaybackEngines\AndroidPlayer"
$jar = "$android\SDK\platforms\android-36\android.jar"
$classes = "$pwd\Build\DeviceTests\java"
$sources = Get-ChildItem .\Beam\Assets\Plugins\Android -File -Filter '*.java'
& "$android\OpenJDK\bin\javac.exe" -encoding UTF-8 -classpath $jar -d $classes $sources.FullName .\Tests\Device\PointerSources.java
if ($LASTEXITCODE) { throw 'Android input compilation failed' }
$previousMenuJava = $env:AVTL_MENU_JAVA
$previousMenuClasses = $env:AVTL_MENU_CLASSES
try {
    $env:AVTL_MENU_JAVA = "$android\OpenJDK\bin\java.exe"
    $env:AVTL_MENU_CLASSES = "$classes;$jar"
    dotnet test .\Tests\AVTL.Tests.csproj --nologo --verbosity minimal
    if ($LASTEXITCODE) { throw 'Session tests failed' }
} finally {
    $env:AVTL_MENU_JAVA = $previousMenuJava
    $env:AVTL_MENU_CLASSES = $previousMenuClasses
}
& "$android\OpenJDK\bin\java.exe" -classpath "$classes;$jar" com.avtl.beam.PointerSources
if ($LASTEXITCODE) { throw 'Android pointer capture tests failed' }
$log = "$pwd\.deps\regression.log"
$argsUnity = "-batchmode -quit -force-d3d11 -projectPath `"$pwd\Beam`" -buildTarget Android -executeMethod Avtl.Regression.Run -logFile `"$log`""
$process = Start-Process "$Editor\Unity.exe" -ArgumentList $argsUnity -PassThru
$process.WaitForExit()
Select-String -Path $log -Pattern 'AVTL TEST:|AVTL regression:|error CS|Shader error|Exception:' | Select-Object -Last 12 -ExpandProperty Line
if ($process.ExitCode -or (Select-String -Path $log -Pattern 'AVTL TEST:' | Measure-Object).Count -ne 3) {
    throw "Unity regression failed; see $log"
}
if ($WindowsArProject) {
    $ar = (Resolve-Path -LiteralPath $WindowsArProject).Path
    $suite = @('WALK01_','WALK02_','WALK03_','WALK04_','WALK05_','WALK06_','WALK07_',
        'RegionChromeScenarios.BAR38_','RegionChromeScenarios.BAR39_',
        'RegionChromeScenarios.BAR40_','RegionChromeScenarios.BAR41_','BAR48_','BAR49_','BAR50_',
        'BAR51_','BAR52_','BAR53_','BAR54_','BAR55_','BAR56_','BAR57_','BAR58_','BAR59_',
        'VD11_','VD12_','VD13_','WHEEL06_','RES16_','RES17_','RES18_','RES19_','FOC07_','FOC08_','FOC09_','FOC10_','TaskbarScenarios.BAR01_',
        'TaskbarScenarios.BAR05_','TaskbarScenarios.BAR06_')
    $results = Join-Path $ar ('TestResults\E2E\Walking-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    & "$ar\Tools\Run-E2E.ps1" -Scenario $suite -OutputDirectory $results
    $run = [xml](Get-Content -Raw -LiteralPath "$results\results.xml")
    foreach ($selector in $suite) {
        if (!$run.SelectSingleNode("//test-case[contains(@fullname,'$selector') and @result='Passed']")) {
            throw "Missing Windows AR replay: $selector"
        }
    }
}
if ($OpenVR -or $Device) {
    & "$PSScriptRoot\Device\Build.ps1"
    & .\Build\DeviceTests\Scene.exe --check-rays .\Build\DeviceTests\rays.txt
    if ($LASTEXITCODE) { throw 'OpenVR controller replay failed' }
}
if ($Device) {
    if (!$DeviceId) { throw 'Provide the authorized hardware serial in -DeviceId' }
    $adb = "$Editor\Data\PlaybackEngines\AndroidPlayer\SDK\platform-tools\adb.exe"
    $options = @('--adb', $adb, '--device-id', $DeviceId)
    if ($Serial) { $options += @('--serial', $Serial) }
    if ($HostAddress) { $options += @('--host', $HostAddress) }
    python .\Tests\Device\run.py @options
    if ($LASTEXITCODE) { throw 'Device run did not pass. Check Build\DeviceTests\result.json' }
}
