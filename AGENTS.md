# Working on ALVR Beam

## Bootstrap

- Use Windows x64, PowerShell 7.4+, and a short local checkout path. See README for Visual Studio, .NET and Unity versions. Use the same editor with Android Build Support for imports, tests and builds. Do not upgrade the editor, XR packages or ALVR implicitly.
- Run `.\setup.bat` from a Git clone, not a source ZIP. It initializes `upstream/alvr` (v20.14.1, `a9f6542fa507a841f40ab4f3fcb531427cd02550`) and its pinned `openvr` submodule. Check `git submodule status --recursive`. A leading `-` means uninitialized, `+` means a different revision.
- XREAL terms must be accepted by the user, not an agent. Prefer a user-supplied `.deps\com.xreal.xr.tar.gz`. `-AcceptXreal` is for noninteractive setup only after explicit acceptance. Never commit SDK archives, generated vendor AARs, licenses tied to a user, signing keys, certificates, pairing files, logs, captures or device IDs.
- `Native\Prepare.ps1` applies both tracked patches to the ignored `.deps\alvr` worktree. Never patch the submodule or commit `.deps`. For upstream changes, regenerate patches against the pin and verify application in a fresh worktree. Preserve local work; do not forcibly reset checkouts. `.deps\cargo` and `.deps\rustup` contain project tools. The native build uses Rust 1.88.0, cbindgen 0.28.0 and `aarch64-linux-android`.

## Build, launch and test

```powershell
.\build.bat                                  # Native, Android APK and Windows companion
pwsh -File .\Build.ps1 -ReuseNative          # Managed/Java/shader-only APK rebuild after a native build
pwsh -File .\Streamer\Build.ps1              # Windows only
.\run.bat                                    # Start companion, not SteamVR or the Android activity
dotnet test .\Tests\AVTL.Tests.csproj
pwsh -File .\Tests\Run.ps1                  # .NET, Python, Java and Unity D3D11 replay
pwsh -File .\Tests\Run.ps1 -OpenVR          # Also check installed SteamVR controller geometry
node --test .\mock\tests\session.test.js
python .\mock\tests\browser.py
```

- First builds need internet access. Close Unity and ALVR Beam Streamer before publishing; ask before interrupting a live stream. Do not terminate SteamVR, MyGlasses or ALVR. The bundled Dashboard and an existing user installation are distinct. Do not overwrite user profiles, firewall settings, ALVR trust or driver registrations.
- `Build.ps1` checks signatures, ARM64 libraries, the XREAL launcher, accessibility metadata and package identity via `Tests\VerifyApk.ps1`. Inspect `.deps\unity.log` or `.deps\regression.log` on failure. Keep the legacy Android ID `com.avtl.beam`, `AVTL.Streamer.exe`, storage names and wire identifiers for upgrade compatibility. Bump both Android version fields for releases.
- For tests use Python 3.12 with NumPy, a real D3D11 GPU (no `-nographics` on regression), and the Unity JDK. Mock tests require Node 22 and Python Playwright with Chromium (`python -m playwright install chromium`). `-OpenVR` requires running SteamVR, the installed Quest 2 controller model and MSVC.
- The device suite also needs FFmpeg, a paired, unlocked Beam Pro with stationary Air 2 Ultra, a trusted PC and an idle SteamVR session. Build `pwsh -File .\Build.ps1 -Replay -ReuseNative` then the production APK of the same version. Only with explicit approval run `pwsh -File .\Tests\Run.ps1 -Device -Serial HOST:PORT -DeviceId SERIAL -HostAddress PC_IP`. The suite replaces the app temporarily, checks a controlled scene, then restores production. It is not proof of optical accuracy or of the production phone UI.
- For manual installation rediscover the paired endpoint with `adb devices -l` / `adb mdns services`. Verify `getprop ro.serialno` and `getprop ro.product.model` before `adb -s DEVICE install -r Build\ALVR-Beam.apk`. Do not uninstall to bypass a signature error. Open via MyGlasses; direct launches may conflict with XREAL's USB ownership. Never grant permissions or approve a pairing for the user.

## Boundaries and invariants

- `Beam/Assets/BeamClient.cs` owns the Unity XR and ALVR lifecycle. XREAL handles final timewarp. Keep rotation as the default and preserve 3DoF fallback. Focus mode is a 2 m approximation, not per-pixel depth. Do not overwrite valid stereo metadata on empty frame polls or recycle an image still in GPU use.
- `BeamInput.cs` translates tracking bases. Hand mode sends skeletons without simultaneous controller poses. Beam grip, hand offsets and pointing tests assume the pinned ALVR defaults. Maintain the short-tap hold, release on loss, and the temporary left controller for the SteamVR system button.
- `PhonePanel.cs` owns discovery and the Unity bridge. `RemotePanel.java` is the production phone UI. Keep Android views on the UI thread and Unity calls on the Unity thread. `AVTL_REPLAY` must not appear in production. Preserve pointer height, overlay and warp across restarts; never persist entered text.
- `PcControls.java`, `InputServer.cs` and `PcInput.cs` share TLS input framing. Only a trusted active stream may pair. Require code verification on both sides and certificate pinning on resume. Never log text, credentials or pairing material. Never accept PC-control packets via UDP. Pause input on focus loss, background, unpair or disconnect and release held controls. Do not request Accessibility window content.
- Test new behavior with the narrowest relevant command above. For phone changes also check pairing decline/retry, reconnect, permission round-trip, touchpad clicks/drag/scroll, IME composition and shortcuts, physical devices, and loss of focus. Report hardware checks that could not be run. Keep screenshots and test data local.
