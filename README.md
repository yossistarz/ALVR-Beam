# ALVR Beam

Stream SteamVR or a compatible Windows app directly to an XREAL Beam Pro and compatible glasses. Point with the Beam, pinch with tracked hands, or use the phone as a touchpad and keyboard. **ALVR Beam Streamer** is the Windows companion. This is an independent project, not an official ALVR or XREAL release.

See the [Direct architecture and roadmap](docs/direct-architecture.md) for the PC menu, the networking SDK and future producers and clients. The [transport and memory experiments](docs/direct-transport-experiment.md) record what was measured on hardware.

## Install a release

Download the Windows ZIP and Android ARM64 APK from [Releases](https://github.com/yossistarz/ALVR-Beam/releases/latest). Choose **win-x64** for Intel/AMD PCs or **win-arm64** for Windows 11 on Snapdragon when available. Extract the entire ZIP to a new folder and run `AVTL.Streamer.exe`. Never combine files from the two builds. Self-contained builds include .NET; framework-dependent x64 builds require the [x64 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). Install the APK on the Beam Pro and open it through MyGlasses. Keep the devices on a trusted LAN.

The combined x64 ZIP includes both modes. **Windows ARM64 is experimental and Direct-only**; the pinned SteamVR driver is x64. For **Direct**, exit SteamVR and other ALVR servers. In Windows AR Space, set `"hmdProviderType": 5` (Auto) or `6` (Beam Direct) in `settings.json` and restart the app. No SteamVR installation is required for Direct. Releases through V0.14.3 select the mode on Windows; the PC menu below requires both updated applications.

If the Streamer window stays blank or exits, check `%LOCALAPPDATA%\AVTL\startup-arm64.txt` on ARM64 before restarting. It contains only the last startup stage. Run `.\AVTL.Streamer.exe --basic-ui --auto` from the extracted folder to bypass WebView2 and start without a saved backend. The Streamer does not probe video hardware until a client connects.

## Build on Windows

Install Git, PowerShell 7.4+, .NET 10 SDK, Visual Studio 2022 with **Desktop development with C++** and a Windows SDK, and a licensed Unity **6000.3.5f2** with Android Build Support, OpenJDK, NDK, SDK platform 36 and build-tools 36.0.0. The redesigned Streamer uses the [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/); keep the `runtimes` directory and WebView2 DLLs with the executable.

```bat
git clone --recurse-submodules https://github.com/yossistarz/ALVR-Beam.git
cd ALVR-Beam
setup.bat
build.bat
run.bat
```

`setup.bat` initializes ALVR and OpenVR, prepares a patched working copy, installs local Rust tools under `.deps`, and prompts before downloading [XREAL SDK 3.1.0](https://developer.xreal.com/download/). You can supply your licensed archive as `.deps\com.xreal.xr.tar.gz` instead. Close the Unity project and companion before building. The first build downloads dependencies and takes longer. For a nonstandard Unity installation, pass `-Editor "D:\path\to\Editor"` to setup and build.

For changes to pointing or 6DoF, run `pwsh -File .\Tests\Run.ps1 -WindowsArProject 'C:\path\to\AR-Beam'` with the matching Windows AR Space checkout. This runs phone orientation, hand-filter, Air mouse and repeated-pinch replays, then the isolated Windows scene tests including WALK01–07. It needs no live headset, pairing or device installation. Without `-WindowsArProject`, the phone-side replays still run.

## Direct mode (experimental, Windows x64 and ARM64)

To cross-build the ARM64 Streamer on the x64 development PC, install the Windows 11 SDK, Go 1.27.5 and LLVM-MinGW (UCRT, with `aarch64-w64-mingw32-clang` on PATH). After setup, extract a static [FFmpeg winarm64 GPL build](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases) and run:

```powershell
$env:CARGO_HOME = "$PWD\.deps\cargo"
$env:RUSTUP_HOME = "$PWD\.deps\rustup"
& "$env:CARGO_HOME\bin\rustup.exe" target add aarch64-pc-windows-gnullvm --toolchain 1.88.0
.\Streamer\Build.ps1 -Architecture arm64 -FFmpegDirectory 'C:\path\to\extracted-ffmpeg'
```

Output: `Build\Windows-arm64`. The Streamer, ALVR Direct core, networking, audio, Direct Dashboard and FFmpeg all run natively. On Snapdragon, **Auto** checks Media Foundation hardware H.264 at the requested stereo size and refresh rate. If the probe fails it uses x264 on the CPU, which may need a lower resolution or frame rate. Explicit `h264_mf` and `libx264` choices skip this probe. The separate Windows AR Space Unity player is not part of this ZIP.

**Encrypted Direct (experimental):** The native adapter build downloads the
checksum-pinned [SDK v1.1.0 source archive](https://github.com/yossistarz/UdpWholePunchSdk/releases/tag/v1.1.0).
Install Go 1.27.5 and a cgo-compatible compiler such as LLVM-MinGW for Windows.
Set `BEAM_PUNCH_SDK` only to override the pin with a local SDK checkout. Rebuild
Android without `-ReuseNative` and build the Windows companion with `-Direct`.

First-time Direct pairing requires the Beam and PC to be on the same local
network, even if Tailscale already shows the PC. Open the matching Streamer
and launch the Beam app through MyGlasses. On **Computers**, tap the refresh
arrow, expand your PC, select **Direct** and tap
**Pair for Direct**. Compare and confirm the code on both
screens. This saves network trust only. Confirm a separate menu code if
requested, then approve the matching ALVR client on the PC.
Keyboard and mouse access still requires its own pairing during a trusted
stream. An encrypted connection never silently falls back to legacy Direct.
Next time, tap **Start Direct Connection** or **Resume Direct Connection**.
Select **SteamVR** on the same card for the standard ALVR path. Tap the
connection details line for the explicit unencrypted legacy Direct option.

Encrypted Direct defaults to LAN and optional Tailscale discovery. **Remote
coordinator service** is optional. Save an HTTPS base URL in the Streamer's
Settings. On the Beam open **Manage PCs → Remote coordinator service** and
enable it. Choose the PC under **Service URL** while on the same LAN, or enter
the URL manually. After **Compatible · API v1** appears, tap **Save**.
Refresh the dropdown for changes made after pairing. Neither initial pairing
nor LAN discovery transmits the URL. An existing Direct pairing is required to
request it. A successful service check does not guarantee a direct media path.

For provider order or a self-hosted coordinator, see [network settings](docs/direct-architecture.md#encrypted-direct-network-settings).
The adapter test is `pwsh -File .\Native\BuildLink.ps1 -Test`. For a paired
Beam on Wi-Fi, `pwsh -File .\Tests\DirectLink.ps1` runs synthetic traffic
without replacing the app or changing its trust settings.

Direct streams a compatible application's stereo frames without Steam, SteamVR or a virtual headset driver. It is **not** an OpenXR runtime or a way to launch arbitrary VR games. To build a combined companion, run `pwsh -File .\Streamer\Build.ps1` and then `pwsh -File .\Streamer\Build.ps1 -Direct -OutputDirectory .\Build\Windows` into the same folder.

1. After setup, run `pwsh -File .\Streamer\Build.ps1 -Direct -OutputDirectory .\Build\Direct`. The pinned OpenVR property header is used at compile time only. Direct builds the pinned ALVR server core separately and applies `Native\direct.patch` in `.deps\direct-alvr`.
2. For a portable build, add `-FFmpegDirectory` pointing to an extracted static Gyan FFmpeg folder containing `bin\ffmpeg.exe`, `LICENSE` and `README.txt`. The build also detects standard Gyan full/essentials build folders on PATH. Keep the resulting `FFmpeg` folder with the Streamer. Native NVIDIA NVENC can run without FFmpeg. Other encoders require `h264_metadata` and the appropriate encoder. Direct checks `ALVR_BEAM_FFMPEG` (explicit full path), then `ffmpeg.exe` beside the Streamer, `FFmpeg\bin\ffmpeg.exe`, then PATH. To force an FFmpeg encoder with automatic GPU selection, set `ALVR_BEAM_ENCODER` to `h264_mf`, `h264_nvenc` or `libx264`.
3. Exit SteamVR and any other ALVR server, then select Direct on the Beam or Windows, or start `run-direct.bat`. A combined companion switches in place. Direct uses its own `%LOCALAPPDATA%\AVTL\Direct` profile and loopback control port 18082. Match and trust the Beam ID separately on the first connection.
4. Connect from MyGlasses. A waiting card appears until a [compatible Unity producer](SDK/BeamSession.cs) submits frames. Use **Choose app** to select a local `.exe` or `.bat`, then **Start app** to launch it in its own folder. **Auto-start if no app is streaming** is opt-in and resets when selecting a new file. While a trusted Beam is connected, Direct allows 2.5 seconds on the waiting card for any producer to resume. It tries the selected app once per continuous gap, including if a producer stops midstream. Launch failure never blocks streaming. An already-running executable or active batch is skipped. A batch that starts another process and exits should handle its own duplicate prevention. The choice is stored locally in `%LOCALAPPDATA%\AVTL\direct-app.json`; the headset never supplies a launch path.
5. End video on the Beam before choosing another mode. A local Windows switch asks before disconnecting a live stream. Separate `Build\Windows` and `Build\Direct` development outputs can still use the local switch to restart the other executable; use the combined build for switching from the Beam.

Encrypted Direct reserves a fresh Windows loopback media port for each stream. The local adapter drops packets from older sessions, so a stale port no longer blocks reconnection. Legacy Direct reserves its configured UDP port before advertising it to the Beam, negotiating a free port if needed. Neither path changes firewall rules or the saved port. A reconnecting Beam cannot take over another headset's stream.

**Direct settings:** Select **Open ALVR** in Direct mode. The Direct Dashboard uses ALVR 20.14.1's settings controls and statistics, not its SteamVR launcher or driver management. The Beam client manages its own hardware decoder. Reconnect to apply GPU, resolution, refresh or PC audio changes.

- **Video > Smooth frame pacing** uses the Direct profile's server pacing preference. It spaces out early application frames before encoding, with a 6 ms wait budget (at most half a refresh). Late frames, waiting cards and the first frame after a gap do not wait. Toggle it live to compare. It does not change SteamVR's profile.
- **Beam Quick settings > Video frame timing** is an independent, saved choice for both streaming modes. **Original** (default) polls early and retries before rendering. **Paced** polls once just before XR rendering and keeps a fresh second decoded frame for the next refresh. Both retain the previous stereo pair when no new image is available. Fast response still requests the newest frame at the start of pointer movement. Neither option changes head prediction.
- **Audio:** Enable **Headset speaker** to stream PC playback. Normally only the selected Windows output is captured. If muting the PC also silences the glasses, enable **Capture all PC apps before speaker mute** and **Mute desktop audio when streaming**, then reconnect. This opt-in Direct mode requires Windows build 20348 or newer and `BeamAudio.exe` beside the companion. It captures playback across all outputs before endpoint mute; the selected device is the only one muted locally. Application-level mute still applies. Closing the stream stops capture and restores the selected output if Direct muted it. No virtual audio driver is needed for playback.
- **Microphone:** In Direct, select **Open ALVR → Audio → Download VB-CABLE** to open the [official driver page](https://vb-audio.com/Cable/). Install the Windows driver and restart the PC. Keep your normal speakers as the playback default. Enable **Audio → Headset microphone via VB-CABLE** in Direct (in SteamVR ALVR select **Headset microphone → VB Cable**), then reconnect. Select **CABLE Output** as the recording device in the Windows app. Direct sends microphone audio to **CABLE Input**. If the cable is missing, Direct leaves the mic unavailable rather than routing it to speakers. With the microphone enabled, all-app playback excludes the companion and its child apps to prevent echo. Start the app separately if you need its audio.
- **On the Beam:** Tap **Mic off**, grant Android microphone access, then tap again to start. **Mic on** indicates the client is sending audio. This uses the glasses' USB headset microphone, not the built-in phone mic. Capture is opt-in per stream and stops on focus loss, backgrounding, reported removal or disconnect. **Speaker on/off** controls playback separately. Microphone audio travels on the ALVR stream, not the paired keyboard/mouse link; use only a trusted network and PC.

- **Encoding GPU:** Auto tries physical adapters in Windows high-performance order, skipping unavailable encoders. NVIDIA uses native NVENC, AMD uses FFmpeg `h264_amf` and Intel uses FFmpeg `h264_qsv` (Quick Sync). Auto can fall back to hardware Media Foundation. A named GPU pins that DXGI adapter instead; check the selection again if you change GPUs. This selects the encoder, not the Unity renderer. Cross-adapter transfer uses CPU readback.
- **H.264 encoder:** With Encoding GPU set to Auto, choose Auto, native NVIDIA NVENC, FFmpeg NVIDIA NVENC, FFmpeg Media Foundation or FFmpeg x264 (CPU). An explicit GPU or `ALVR_BEAM_ENCODER` takes priority. FFmpeg requires the selected encoder in your FFmpeg build. Direct keeps H.264 for depth compatibility. Reconnect to apply.
- **Native NVENC:** P1 prioritizes speed and P7 quality. Spatial AQ redistributes bits within a frame. In builds after V0.14.0, turning it on also gives H.264 more precision for colour, especially blue, to reduce tint on black. This can trade some fine brightness detail for colour accuracy at the same bitrate. Start with P1 and AQ 8, then reconnect and check latency. Defaults are P1 and AQ 0 (off). These controls do not affect FFmpeg. Preferences are stored in `%LOCALAPPDATA%\AVTL\Direct\encoder.json`, separate from SteamVR.
- **Video > Bitrate & depth > Image mode:** Select **Constant** for a fixed target or **Adaptive** to let native NVENC follow ALVR's live network and latency estimates (5–200 Mbps). Expand **Adaptive limits and latency** to set minimum and maximum targets. The live panel shows measured payload rates, not the target. FFmpeg encoders use the constant setting at connection time and do not adapt. All paths currently stream H.264.
- **Use device resolution** sets Scale to 1.0. Absolute fixes the width and uses the suggested aspect ratio unless you set a height. ALVR aligns the result to 32 pixels and Beam caps the width at 1920 per eye. Preferred FPS is not a display override: ALVR uses the closest rate the glasses advertise in stereo. A 60 Hz display has a 16.7 ms frame budget even when 72 Hz is preferred.

**Application SDK:** Include `SDK\BeamSession.cs` and the MIT notice in a Windows x64 Unity project. Use one `AlvrBeam.BeamSession` per consumer on the main thread. `Poll()` checks the local companion heartbeat; `Streaming`, `Direct` and nullable `Worn` describe the active Beam. Wear reporting uses paired PC input on updated clients; unsupported sensors or unavailable input report unknown, not a guessed physical state. A removed headset is distinct from a disconnected stream.

In Direct mode call `ReadFrame(out frame)` before rendering. Poses use Unity coordinates in metres, the eyes are head-local, and the FOV vectors are signed frustum tangents (left, right, up, down). Hand arrays are reused; joint 0 is the corrected pointing pose. Render the two eyes left first to a side-by-side `RenderTexture` of `2 * frame.Width` by `frame.Height`, then call `Submit(stereo, frame.TimestampNs)` using the original sample timestamp. Only one producer should submit. Dispose the session on shutdown. Shared memory is local to the Windows session; pixels are not saved to disk.

For D3D11, run `pwsh -File .\SDK\BuildGpu.ps1 -Output PLAYER_DIRECTORY` with the x64 C++ build tools to put `BeamGpu.dll` beside the Unity player. On the same GPU as native NVENC, the producer transfers a shared texture using a keyed mutex instead of reading pixels back to the CPU. Other configurations use asynchronous readback. The renderer can call `WaitForPose(previousTimestampNs, refreshRate)` before `ReadFrame` in place of a separate frame limiter. It waits at most 25 ms and returns false when the companion does not support pacing. Observers must not consume the rendering signal.

## Depth-aware stabilization (experimental, V0.14.0)

Choose **Settings > Stabilization > Depth** on the Beam. This choice is saved across restarts. In 6DoF, Quick settings reports whether the current frame has stereo depth or uses the 2 m fallback. Standard builds start with Rotation. `pwsh -File .\Build.ps1 -PreferDepth` starts with Depth when no choice has been saved. Depth does not provide position tracking on 3DoF glasses. With no measured or simulated translation the client corrects rotation only. Prediction and frame pacing are independent.

- **Direct:** Use the matching APK and Streamer with a depth-enabled producer. Windows AR Space reads both eye depth attachments before reusing the render target. Older producers still send ordinary stereo colour. No SteamVR installation is required.
- **Direct SDK:** After `ReadFrame`, check `BeamSession.DepthSupported` for the current request. Pack `round(64 / z)` into the linear alpha byte (positive eye-space Z in metres, 0.25 to 32 m, clamped to 1 through 254, 0 for unknown/clear pixels). Call `Submit(stereo, frame.TimestampNs, inverseDepthAlpha: true)` only for those textures. Normal two-argument submissions never interpret alpha as depth.
- **SteamVR on Windows:** The stock ALVR driver does not forward depth. After setup, run `pwsh -File .\Native\BuildDepthDriver.ps1`. Bindgen requires x64 libclang on PATH or `LIBCLANG_PATH`; a project-local option is `python -m pip install --no-deps --target .\.deps\depth-llvm libclang==18.1.1`. The output is `Build\DepthDriver\driver_alvr_server.dll` and a matching `ALVR Dashboard.exe`. The script does **not** install or register either file. With SteamVR and ALVR closed, use a separate clean copy of the ALVR 20.14.1 Windows distribution for testing. Substitute the candidate driver in that copy's `bin\win64` and the Dashboard in its root. Use the matching Dashboard to manage the test driver. Do not run multiple ALVR drivers. Select H.264 with foveation and HDR off. The driver needs a single layer with both depth handles, sampleable single-sample D3D11 depth textures, valid bounds and standard or reversed-Z perspective projections. Missing depth, mixed layers, unsupported formats and other codecs use ordinary colour streaming.

**Video settings:** Colour resolution is independent of the depth grid. In Direct, open **Open ALVR > Video**. Drag either slider and release to apply during the stream:

- **Max depth resolution** (5–100%, default 100%) is a ceiling on each dimension of the encoded eye. A 1920 x 1088 eye at 50% sends up to 960 x 544 depth samples. At 100% each video pixel can carry its own depth. Reducing to half keeps the closest valid sample in each 2 x 2 block. Beam Quick settings shows the actual received dimensions.
- **Image bitrate** sets the H.264 target independently of depth. **Depth bitrate** (0.1–100 Mbps, default 5) sets a separate compressed depth target. For example, 30 Mbps image plus 5 Mbps depth targets 35 Mbps of video payload when depth is active. Old profiles retain their image slider value; the former percentage is not reused. Depth resolution drops when the depth budget is exceeded and gradually recovers toward the ceiling. These are targets, not hard caps. Adaptive image bitrate still responds to network conditions.
- **Sent** shows the actual image and depth payload rates, their sum, and the last transmitted depth grid size per eye. Rates count successful server sends including depth framing, not audio, input or network headers. They do not measure reception. **Beam GPU** shows sampled depth texture upload, forward-buffer clear, projection and camera draw times. App time comes from the XR provider or Unity frame timing, not a sum of the other readings. Unsupported or inactive stages show `n/a`. GPU timestamps are asynchronous and disjoint measurements are discarded. Samples include submission overhead, not optical scanout.

**XREAL plane** in Stabilization is an experimental alternative to **Depth**. In 6DoF it uses the median nonzero depth near the centre of both eyes to request a single camera-relative focus plane every frame via `XRDisplaySubsystem.SetFocusPlane`. With insufficient samples it targets XREAL's documented 1.4 m default. The client still compensates for rotation since the PC rendered the frame but does not warp position locally. The runtime is not given the PC render pose or a per-pixel depth texture. Quick settings reports the requested plane, not a guarantee that the device applied it. Compare a stationary window at the centre and another at a different distance while leaning sideways. Rotation remains the default and the fallback without position tracking.

The Beam opts in over ALVR's reliable control channel. The V02 H.264 SEI message contains the per-eye dimensions and top-first, side-by-side **8-bit inverse depth**, compressed losslessly with optional run-length packing and DEFLATE. Values are quantized before compression. Maps larger than 512 KiB compressed are omitted. Use matching client and server builds. The client strips the message before MediaCodec and matches the grid to the decoded timestamp. A skipped poll keeps the previous pair.

**Live preview:** With Direct streaming, run `python .\Tests\depth_preview.py` on the PC (Python with Tk, NumPy, PyAV `av` and `websocket-client`). This reads the local H.264 mirror before the Beam's repair and warp, not the final view through the glasses. Rows show the left and right eyes. The left column shows brightened video; pink marks non-dark cells without measured depth. The right column shows distance, with warmer colours closer. The preview fits the received grid to the window. Hover for metres, press Space to pause or Esc to close. No frames are saved. Close the viewer before measuring streaming performance.

This cannot reconstruct newly exposed pixels, update animation, recover every transparent surface or eliminate tracking error. XREAL still performs final timewarp. `pwsh -File .\Tests\Depth.ps1` checks the transport and D3D11 sampling without a headset. Add `-Nvenc` on an NVIDIA PC to exercise shared texture capture and verify 60 distinct depth grids against the real encoder. `pwsh -File .\Tests\Run.ps1` includes stereo shader checks.

**DepthHD comparison:** `pwsh -File .\Build.ps1 -DepthHD -ReuseNative` builds `Build\DeviceTests\AVTL-DepthHD.apk` using the current native libraries and normal live controls. In Depth mode it skips unknown samples during the depth search and disables surface smoothing. An entire frame without a map still uses the 2 m fallback. In this build only, switching from **Depth** to **2 m** keeps depth capture, compression, decoding and upload active, but uses a fixed plane for the final warp. Quick settings shows the received dimensions. **Rotation** stops depth delivery. Reinstall `Build\ALVR-Beam.apk` in place to return to the standard behavior.

**Forward projection:** The release APK uses forward projection in **Depth** mode. At every XR render the GPU projects the frame's measured depth samples from their original eye poses into the current eyes. A per-eye depth test keeps the closest surface; empty cells may use an immediate neighbour, never a repaired cell. The winning surface determines where to sample the full-resolution video. This path skips the CPU depth reduction and neighbour pass, and does not search along the viewing ray. At lower depth resolutions each sample covers a larger patch. Newly exposed areas can remain black. Missing maps or unsupported compute use the 2 m fallback, and the existing rotation-only fallback still applies without translation. Try 30–50% depth resolution if full resolution is slow.

**Off-head motion replay:** Build `pwsh -File .\Build.ps1 -MotionReplay -ReuseNative` after a matching native build. This produces `Build\DeviceTests\AVTL-Motion.apk`, not the normal APK or the controller test. Use only on a stationary Beam with a trusted, depth-enabled Direct scene. Install in place, open via MyGlasses and connect. Keep the glasses off: the app simulates head turns and lateral motion for 360 ticks each in Rotation, Depth and 2 m modes. The stream carries depth throughout to isolate the local warp.

Wait for `[Motion] finished samples=1080 errors=0 pending=0` in Unity logcat. Pull `/sdcard/Android/data/com.avtl.beam/files/motion.bin` into `Build\DeviceTests` with `adb -s DEVICE pull -z zstd`, then run `python .\Tests\Device\motion.py .\Build\DeviceTests\motion.bin`. Add `--export` for six full stereo PNGs (FFmpeg). The file also contains three horizontal bands per eye per tick, video tickets, depth availability and pose data. It can include desktop content; keep it local. Remove the device copy after verifying the transfer and restore `Build\ALVR-Beam.apk` in place. Allow about 1 GB per capture.

The capture reads Unity's stereo texture array before XREAL timewarp. The motion report fits the dominant displacement of high-contrast content, not every object. Readback affects frame timing, particularly on full-image ticks. Neither this test nor Android display recording measures optical scanout.

**Future work only: stereo disparity fallback.** For apps without reliable depth, investigate matching the calibrated left/right images on the PC GPU before encoding. Derive metric depth from eye separation, projection and disparity; reject low-confidence matches at text, reflections, occlusions and low-texture areas. Compare against known scene depth, stop error, frame time and bandwidth before enabling it. No stereo estimation is implemented.

## Connect

**Current source build:** [Preview both screens](mock/manage.html) locally. The preview uses simulated devices; the apps render the same local CSS and SVGs with real state. **Overview** on Windows and **Computers** on the Beam show currently reachable devices. Refresh with the circular arrow or wait for the next 10-second scan. **Open ALVR** opens or refocuses the dashboard for the current mode. In **Settings**, choose a producer with **Choose app**, or click the selected producer to start it.

**Devices** on Windows and **Manage** on the Beam retain offline devices and local pairing history. Select a record to rename it, revoke one permission, or forget it locally. Forgetting does not erase the record on the other endpoint. The PC controls ALVR trust; if a backend is stopped, its removal is queued until that backend is available. Older records without a shared verified identity can appear separately until the next authenticated connection. Imported records do not have historical pairing dates.

1. `run.bat` opens the Windows companion. **On startup > Choose on Beam** waits without launching a video backend. You can also start in Direct or SteamVR mode. Windows mode buttons update the saved preference. `--auto`, `--direct` and `--steamvr` override it for one launch. For SteamVR, set up the **ALVR Dashboard 20.14.1** driver on the PC first. Use only one Dashboard installation at a time.
2. Install `Build\ALVR-Beam.apk` on the Beam Pro. With a previously authorized Android device, use `adb -s DEVICE install -r Build\ALVR-Beam.apk`. An update requires the same signing key.
3. Launch **ALVR Beam** from **MyGlasses**. Select a computer under **Available PCs**, choose **Direct** or **SteamVR**, and use the highlighted action. The list refreshes automatically while visible; the circular arrow rescans immediately. Use **Manage** to review or forget saved devices even when they're offline. Install both V0.16.1 apps for authenticated coordinator suggestions. [Preview the start screen](mock/start.html) by opening it locally.
4. A saved input pairing authenticates the menu over TLS. Otherwise compare the menu code on both devices for this connection only. This does not pair input or authorize ALVR. The chosen mode starts after approval if available. Match the ALVR client ID on Windows before granting trust. A Direct producer can be configured with **Choose app** and optional auto-start on Windows; its executable is never selected by the Beam. With an older companion use **Use current PC mode** to keep its existing video workflow.
5. **Remember choice** saves the mode for this certificate-derived server ID after the first decoded frame. **End stream** returns to the connected menu; turn remembering off there to choose again next time. **Disconnect PC** leaves the menu and resumes discovery.
6. For PC input, compare the separate code and confirm on **both** devices while streaming. Use the phone keyboard or touchpad without accessories, or pair peripherals in Android Bluetooth settings. The gear opens permissions, pointer height, overlay and stabilization. [Try the offline UI mock](mock/remote.html) by opening it locally in a browser.

**Multiple PCs and VPNs:** Scan looks for Streamers on local Wi-Fi, including unpaired PCs, when Android and the VPN allow LAN access. With V0.14.3 on both ends, the Windows Streamer also uses the installed Tailscale client (`%ProgramFiles%\Tailscale\tailscale.exe status --json`) to send small discovery announcements to online Android peers. An announcement contains a route hint, not the PC name, server ID or pairing material. While scanning, the Beam listens on the active VPN's Tailscale IPv4 address, asks responding PCs for their identity, and prefers Wi-Fi if the same server answers both ways. The PC name and server ID are public to peers allowed to query discovery. No API key, embedded SDK or cloud coordinator is required.

Allow discovery on UDP 9946 between the devices in both directions. If the CLI is unavailable, announcements are blocked or a PC is running an older version, use **Enter IP address** with its Tailscale IPv4. The Streamer shows the active path as Local, Tailscale Direct or Tailscale Relay when known. Tailscale Direct means a peer-to-peer network path, not the Direct rendering mode.

**Auto packet size** in the Windows Streamer tests each new Direct UDP connection after approval. It uses short non-fragmenting IPv4 echo probes, selects the largest tested size with at least two of three replies, and never exceeds the saved ALVR size. If probes are blocked or unreliable, it falls back to at most 1200 bytes. Uncheck it to use the saved size on the next connection. The test does not change the profile, discovery packets, streaming resolution or bitrate target. Both ends negotiate the same size. A 1248-byte ALVR setting fits a 1280-byte IPv4 tunnel after ALVR and UDP/IP headers.

For Tailscale peers identified by the Windows client, native Direct Adaptive starts at a 10 Mbps image target before configured limits and adjusts to sustained changes in latency. It does not estimate capacity by dividing one frame by the entire remote round trip. **Image sent** is the measured payload, which can be below the encoder target for static scenes. Depth remains a separate budget.

**Identity and approval:** The server ID comes from the PC's locally generated input certificate. The short ID on the PC card is a discovery hint, not proof of identity. ALVR's **Trust & connect** approves the Beam client ID separately on each PC and mode. Keyboard and mouse pairing only runs during an approved stream. Each PC and Beam can remember multiple pairings, one active connection at a time. On reconnect the Beam checks the pinned certificate before sending the saved credential over TLS. Address changes do not require re-pairing; replacing the PC certificate does. **Unpair all input** revokes all input pairings on that PC without changing ALVR trust or other PCs.

**Privacy:** Head and hand poses go to the selected PC. Keyboard and mouse input use a separate paired TLS link while the app is focused. Optional Accessibility filtering forwards physical Win and Alt shortcuts (including Alt+Tab, Alt+Shift+Tab and Alt+Esc); it does not request screen content. Optional display-over-other-apps permission lets XREAL keep the glasses active when the phone switches apps. Discovery uses UDP 9946 and input uses TCP 9946, in addition to ALVR's own network requirements. Do not expose these services to the internet.

Hardware support depends on the XREAL runtime. Positional tracking and hands require compatible hardware; rotation-only tracking is the fallback. Phone text uses Windows Unicode input, which some raw-input games may ignore.

### Automatic compatibility

Update **both** apps for this feature. By default the Windows companion checks the active ALVR 20.14.1 profile on startup and on settings changes. When ALVR is idle it caps oversized **transcoding** widths at 1920 pixels per eye (automatic height), turns off foveated encoding and HDR, and checks the result. It does not edit the SteamVR render settings, bitrate, preferred refresh rate, prediction or client trust. In **Scale** mode the Beam limits its suggested eye size only when needed; this also affects the effective render size if the render setting itself uses Scale.

ALVR settings are shared across headsets and persist after closing the companion. Uncheck **Automatic compatibility** on Windows to manage the profile yourself; the Beam will still check it. No settings are written during an active connection. If ALVR requests a restart, the Beam waits for the companion to verify the new session and retries once. Keep just one ALVR Dashboard open.

If the companion does not reply, **Connect anyway** explicitly skips the check for that attempt. Use this with a legacy or standalone server only after checking its video settings. A busy or incompatible PC does not offer this bypass. The Beam still rejects unsupported streams, including widths over 4096 pixels across both eyes.

### Glasses quick settings

On glasses that forward the XREAL multi-function key, tap once to cycle supported electrochromic levels or hold to recenter. The increase/decrease keys adjust Android media volume when forwarded by XREAL. Some firmware handles these controls itself instead of forwarding key events.

While streaming, tap the **sliders** beside the settings gear on the Beam. **3DoF** tracks rotation only. **6DoF** also tracks position and is available when XREAL reports positional tracking support. The app remembers successful choices separately for each glasses model. The view may briefly blank as XREAL changes modes.

In **3DoF**, **Neck compensation** estimates how your eyes move when you turn or tilt your head. At **100%** (the default) the estimated pivot is 8 cm behind and 7.5 cm below the eye center. It cannot detect leaning or walking. **Recenter View** resets the neutral pose. SteamVR receives the estimated movement; choose **Settings → Stabilization → 2 m** to also correct translation locally at an approximate two-metre depth. The estimate is never added to 6DoF or used during temporary 6DoF position loss.

**Head prediction** switches live in Quick settings. **Off** removes the extra ALVR lead, **Original** passes sensor velocities through, and **Adaptive** reduces the lead as you slow down, stop or reverse. Choose Gentle, Balanced (default) or Strong braking. **Maximum lead** independently limits steady motion to 15, 30 or 45 ms. **Auto** uses ALVR's horizon for sensor velocities and caps estimates from consecutive poses at 30 ms. The readout shows ALVR's horizon, the requested lead for turns and (in 6DoF) movement, and the source of each active lead. These settings do not change local XREAL tracking, add position sensing to 3DoF, or change pointer prediction.

**Glasses brightness** adjusts the displays; **Electrochromic dimming** adjusts how much of the real world shows through the lenses. These are experimental XREAL hardware controls, not video filters. The panel reads device levels when opened and checks changes after you release a slider or tap +/−. Availability depends on the glasses, firmware and XREAL runtime. If a control is unavailable, use the glasses' own controls where supported.

### Remote modes

- **Beam:** Tap to select. Slide immediately to move only the SteamVR right thumbstick. Hold still for 250 ms until **Trigger held** appears, then slide to move the stick with the trigger pressed. Returning to the starting point centers the stick without releasing the trigger. Lift to release both.
- **Center Beam** aligns the pointer to the center of your current view without moving the world. **Recenter View** resets the view and the pointer together.
- **Hands:** Pinch to select or drag. On supported glasses the client initializes controller and hand tracking together before connecting, but sends only the selected input. Open your hand after switching before making the first pinch. Other runtimes use XREAL's normal source switch.
- **Keep glasses on:** In the streaming remote's settings, allow **Display over other apps**, then use **Keep streaming in glasses**. This requests XREAL Multi Resume on compatible phones and pauses PC input and microphone access. Android Home alone may suspend the XR display on some phones. If the runtime stops the display, return to the app and reconnect.
- **Start on:** The phone opens on Touchpad after setup. Choose **Settings → Start on** to select Beam, Hands, Touchpad or Keyboard for the next connection. A saved Hands preference falls back to Beam if unsupported. Pairing or resuming PC input is still required to use the desktop tabs.
- **Touchpad and Keyboard:** Both suspend the Beam controller and both hands, including their SteamVR buttons and local indicators. Head tracking, video and paired PC input continue. Switching between these tabs or losing the PC input connection does not re-enable VR controls. Select **Beam** or **Hands** to resume.
- **Touchpad clicks:** Tap with one finger for left-click or two fingers for right-click. Slide to move, or hold still for 200 ms until **Left button held** appears and then slide to drag. The separate **Left click** and **Right click** buttons press immediately and stay down while held. Quick clicks last about 80 ms so apps that poll once per frame can detect them.
- **Touchpad scrolling:** Slide two fingers horizontally or vertically. The first clear motion chooses the axis until you lift.
- **Air mouse:** Tap the arrow on Touchpad and choose **Air mouse**. Tap the pad to left-click, hold still for 600 ms to right-click, or keep your finger down and move the **Beam** to drag. Lift to drop. One finger scrolls horizontally or vertically; two fingers pinch to zoom. The arrow switches back to **Trackpad**. The phone remembers the selection. Update both the APK and Streamer for Air mouse; it uses the same paired PC input connection as Touchpad, not SteamVR triggers.
- **Settings → Air mouse:** **Windows AR Space** (default) aims like Beam on matching Direct builds of the APK, Streamer and Windows AR Space. **Center Air Mouse** aligns your current grip with your view. A glow grows wider and warmer as you point farther outside the focused window. Older Streamers use relative movement. **Desktop** maps aim to the primary Windows display with adjustable sensitivity.
- **Settings → Haptic feedback:** Toggle gentle feedback on centering and mouse clicks. The bottom row controls view recentering, speaker and microphone. Choose the streaming backend from the PC menu.
- **Pinch zoom:** Spread two fingers to zoom in or pinch to zoom out. **Settings → Pinch zoom** changes the mode and sensitivity (0.5×–3×) globally. **Native** (default, 2×) uses Windows Precision Touchpad gestures with the updated companion, falling back to Ctrl + wheel on unsupported Windows builds. **Fine Ctrl + wheel** sends small zoom increments with Ctrl. Some apps round those increments to full steps. In Air mouse, scrolling uses one finger only.
- **Touchpad modifiers:** Tap Ctrl, Shift, Alt or Win for one gesture, hold for multiple gestures, or swipe down on a key to lock it. Temporary modifiers are orange. Locked keys are green with a padlock. Tap the same key to unlock it without changing the others. Leaving Touchpad, losing focus or disconnecting releases all locks.
- **Keyboard arrows:** Tap ← ↑ ↓ → beside **Done** to navigate on the PC. Select a modifier first for shortcuts such as Ctrl+Left or Shift+Right.

### Hand aiming

With supported glasses, open **Settings → Left hand aim** or **Right hand aim**. Choose **XREAL native** (default, with ergonomic fallback), **Ergonomic** (estimated shoulder and wrist), or **Head assisted** (includes head direction, not eye tracking). Pinching uses recent aiming history to reduce selection drift, then allows deliberate dragging.

Choose **Calibrate** for each hand. Face forward, point naturally at each of nine rings in the glasses, pause briefly, pinch and release. The stream stays connected, but the local targets replace the video and hand input is withheld from SteamVR. The phone compares all three methods at three depths. Review the estimated error, steadiness and pinch shift; save the recommendation or cancel without changing your profile. Only the selected method and angular correction are saved, not raw samples. Use **Reset this hand** to clear that side.

**Settings → Target visibility → Hide** hides both Beam and hand dots while keeping hand outlines, pointing, clicking and dragging active. This preserves the previous **Outline only** choice. **Local overlay** still controls the overall overlay, and calibration rings remain visible. **Hand dot depth** sets the approximate screen distance when dots are shown. SteamVR and other apps can still draw their own indicators.

### Mouse responsiveness (experimental)

Open the remote's gear after connecting. **Mouse prediction: Strong** and **Fast response: On** are the defaults for anyone who hasn't chosen settings yet. Each can be changed independently. Upgrades keep your saved choices, including Off.

- **Fast response** requests unbatched input. After at least 200 ms without motion, the first real movement starts a 150 ms window where the Beam selects the newest available decoded image just before rendering, rather than locking in an older image during Update. Outside that window, including when Fast response is off, an empty frame poll gets one nonblocking retry before rendering. The counter shows successful pre-render reads, not measured latency savings. This does not change refresh rate, bitrate, resolution or mouse prediction strength.
- **Frame pacing:** The decoder can keep one extra waiting image when frames arrive together. It never waits to fill the queue. With a newer frame available, the Beam skips an image that has waited at least 1.5 display intervals. On supported devices the GPU passes a release fence to Android so the decoder can safely reuse the image after the copy completes. The fallback waits for completion. ALVR's client FPS measures new video submissions, not the glasses' refresh rate or optical latency.
- **Mouse prediction** works with a physical mouse or the phone touchpad. Choose **Measure only** to compare forecasts without moving the pointer ahead. The Windows companion compares four motion models against later timestamped movement and reports rolling median/95th-percentile errors in relative counts at 8, 16, 24, 32 and 48 ms. Update both ends for prediction; older peers use ordinary input.
- **Light / Balanced / Strong** allow up to 8 / 16 / 24 ms of prediction for steady strokes. Recent ALVR frame rate and latency limit the horizon; they do not measure mouse-to-photon latency. The companion subtracts earlier predictions from subsequent movement and settles the remaining lead before clicks or on idle. It never predicts clicks or drags. Windows acceleration and spatial focus changes can still cause overshoot; use Off for precision work. No motion traces are saved.

For PCs without the Steam client, see [Valve's official offline deployment and licensing guide](https://partner.steamgames.com/doc/features/steamvr/enterprise). This is not a separate SteamVR download. The current **Start SteamVR** button uses Steam.

See [build and test instructions](AGENTS.md), [credits and third-party terms](CREDITS.md), and the [MIT license](LICENSE) for our original work.
