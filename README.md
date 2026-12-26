# ALVR Beam

Stream SteamVR or a compatible Windows app directly to an XREAL Beam Pro and compatible glasses. Point with the Beam, pinch with tracked hands, or use the phone as a touchpad and keyboard. **ALVR Beam Streamer** is the Windows companion. This is an independent project, not an official ALVR or XREAL release.

## Install a release

Download the Windows ZIP and ARM64 APK from [Releases](https://github.com/yossistarz/ALVR-Beam/releases/latest). Extract the entire ZIP to a new folder, install the [x64 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), and run `AVTL.Streamer.exe`. Install the APK on the Beam Pro and open it through MyGlasses. Keep the devices on a trusted LAN.

Starting with V0.13.0 the ZIP includes both modes. For **Direct**, install FFmpeg on PATH, exit SteamVR and other ALVR servers, then choose **Switch to Direct** or run `AVTL.Streamer.exe --direct`. In Windows AR Space, set `"hmdProviderType": 5` (Auto) or `6` (Beam Direct) in `settings.json` and restart the app. Follow steps 3 and 4 under Direct mode below to connect. No SteamVR installation is required for Direct.

## Build on Windows

Install Git, PowerShell 7.4+, .NET 10 SDK, Visual Studio 2022 with **Desktop development with C++** and a Windows SDK, and a licensed Unity **6000.3.5f2** with Android Build Support, OpenJDK, NDK, SDK platform 36 and build-tools 36.0.0.

```bat
git clone --recurse-submodules https://github.com/yossistarz/ALVR-Beam.git
cd ALVR-Beam
setup.bat
build.bat
run.bat
```

`setup.bat` initializes ALVR and OpenVR, prepares a patched working copy, installs local Rust tools under `.deps`, and prompts before downloading [XREAL SDK 3.1.0](https://developer.xreal.com/download/). You can supply your licensed archive as `.deps\com.xreal.xr.tar.gz` instead. Close the Unity project and companion before building. The first build downloads dependencies and takes longer. For a nonstandard Unity installation, pass `-Editor "D:\path\to\Editor"` to setup and build.

## Direct mode (experimental, Windows x64)

Direct streams a compatible application's stereo frames without Steam, SteamVR or a virtual headset driver. It is **not** an OpenXR runtime or a way to launch arbitrary VR games. The ordinary SteamVR path remains the default.

1. After setup, run `pwsh -File .\Streamer\Build.ps1 -Direct -OutputDirectory .\Build\Direct`. The pinned OpenVR property header is used at compile time only. Direct builds the pinned ALVR server core separately and applies `Native\direct.patch` in `.deps\direct-alvr`.
2. Put `ffmpeg.exe` with `h264_metadata` and the hardware encoders for your GPU on PATH or set `ALVR_BEAM_FFMPEG` to its full path. For troubleshooting with automatic GPU selection, set `ALVR_BEAM_ENCODER` to `h264_mf`, `h264_nvenc` or `libx264` to force an FFmpeg encoder.
3. Exit SteamVR and any other ALVR server, then select **Switch to Direct** in the companion or start `run-direct.bat`. The switch restarts the companion, not SteamVR. The modes share streaming and input ports. Direct uses its own `%LOCALAPPDATA%\AVTL\Direct` profile and loopback control port 18082. Match and trust the Beam ID separately on the first connection.
4. Connect from MyGlasses. A waiting card appears until a [compatible Unity producer](SDK/BeamSession.cs) submits frames. Use **Choose app** to select a local `.exe` or `.bat`, then **Start app** to launch it in its own folder. **Auto-start if no app is streaming** is opt-in and resets when selecting a new file. While a trusted Beam is connected, Direct allows 2.5 seconds on the waiting card for any producer to resume. It tries the selected app once per continuous gap, including if a producer stops midstream. Launch failure never blocks streaming. An already-running executable or active batch is skipped. A batch that starts another process and exits should handle its own duplicate prevention. The choice is stored locally in `%LOCALAPPDATA%\AVTL\direct-app.json`; the headset never supplies a launch path.
5. Select **Switch to SteamVR** to return to the ordinary companion. Switching disconnects a live stream but does not close your application. Keep the `Build\Windows` and `Build\Direct` outputs beside one another for both launchers.

Direct reserves the UDP stream port before advertising it to the Beam. If a previous session or another process still owns the configured port, Direct negotiates a free port for this connection only. It leaves the saved port, other processes, and firewall settings alone. A reconnecting Beam waits for its previous session to close; it cannot take over another headset's stream.

**Direct settings:** Select **Open ALVR** in Direct mode. The Direct Dashboard uses ALVR 20.14.1's settings controls and statistics, not its SteamVR launcher or driver management. The Beam client manages its own hardware decoder. Reconnect to apply GPU, resolution, refresh or PC audio changes.

- **Audio:** Enable **Headset speaker** to stream PC playback. Normally only the selected Windows output is captured. If muting the PC also silences the glasses, enable **Capture all PC apps before speaker mute** and **Mute desktop audio when streaming**, then reconnect. This opt-in Direct mode requires Windows build 20348 or newer and `BeamAudio.exe` beside the companion. It captures playback across all outputs before endpoint mute; the selected device is the only one muted locally. Application-level mute still applies. Closing the stream stops capture and restores the selected output if Direct muted it. No virtual audio driver is needed for playback.
- **Microphone:** In Direct, select **Open ALVR → Audio → Download VB-CABLE** to open the [official driver page](https://vb-audio.com/Cable/). Install the Windows driver and restart the PC. Keep your normal speakers as the playback default. Enable **Audio → Headset microphone via VB-CABLE** in Direct (in SteamVR ALVR select **Headset microphone → VB Cable**), then reconnect. Select **CABLE Output** as the recording device in the Windows app. Direct sends microphone audio to **CABLE Input**. If the cable is missing, Direct leaves the mic unavailable rather than routing it to speakers. With the microphone enabled, all-app playback excludes the companion and its child apps to prevent echo. Start the app separately if you need its audio.
- **On the Beam:** Tap **Mic off**, grant Android microphone access, then tap again to start. **Mic on** indicates the client is sending audio. This uses the glasses' USB headset microphone, not the built-in phone mic. Capture is opt-in per stream and stops on focus loss, backgrounding, reported removal or disconnect. **Speaker on/off** controls playback separately. Microphone audio travels on the ALVR stream, not the paired keyboard/mouse link; use only a trusted network and PC.

- **Encoding GPU:** Auto tries physical adapters in Windows high-performance order, skipping unavailable encoders. NVIDIA uses native NVENC, AMD uses FFmpeg `h264_amf` and Intel uses FFmpeg `h264_qsv` (Quick Sync). Auto can fall back to hardware Media Foundation. A named GPU pins that DXGI adapter instead; check the selection again if you change GPUs. This selects the encoder, not the Unity renderer. Cross-adapter transfer uses CPU readback.
- **Video > Bitrate > Mode:** Native NVENC follows ALVR's Constant or Adaptive target live, limited to 5–200 Mbps. Expand Adaptive to configure throughput limits and latency targets. The FFmpeg encoders use the constant setting at connection time. All paths currently stream H.264.
- **Use device resolution** sets Scale to 1.0. Absolute fixes the width and uses the suggested aspect ratio unless you set a height. ALVR aligns the result to 32 pixels and Beam caps the width at 1920 per eye. Preferred FPS is not a display override: ALVR uses the closest rate the glasses advertise in stereo. A 60 Hz display has a 16.7 ms frame budget even when 72 Hz is preferred.

**Application SDK:** Include `SDK\BeamSession.cs` and the MIT notice in a Windows x64 Unity project. Use one `AlvrBeam.BeamSession` per consumer on the main thread. `Poll()` checks the local companion heartbeat; `Streaming`, `Direct` and nullable `Worn` describe the active Beam. Wear reporting uses paired PC input on updated clients; unsupported sensors or unavailable input report unknown, not a guessed physical state. A removed headset is distinct from a disconnected stream.

In Direct mode call `ReadFrame(out frame)` before rendering. Poses use Unity coordinates in metres, the eyes are head-local, and the FOV vectors are signed frustum tangents (left, right, up, down). Hand arrays are reused; joint 0 is the corrected pointing pose. Render the two eyes left first to a side-by-side `RenderTexture` of `2 * frame.Width` by `frame.Height`, then call `Submit(stereo, frame.TimestampNs)` using the original sample timestamp. Only one producer should submit. Dispose the session on shutdown. Shared memory is local to the Windows session; pixels are not saved to disk.

For D3D11, run `pwsh -File .\SDK\BuildGpu.ps1 -Output PLAYER_DIRECTORY` with the x64 C++ build tools to put `BeamGpu.dll` beside the Unity player. On the same GPU as native NVENC, the producer transfers a shared texture using a keyed mutex instead of reading pixels back to the CPU. Other configurations use asynchronous readback. The renderer can call `WaitForPose(previousTimestampNs, refreshRate)` before `ReadFrame` in place of a separate frame limiter. It waits at most 25 ms and returns false when the companion does not support pacing. Observers must not consume the rendering signal.

## Connect

1. `run.bat` opens the Windows companion. Open **ALVR Dashboard 20.14.1**, register its SteamVR driver if necessary, and start SteamVR. Use only one Dashboard installation at a time.
2. Install `Build\ALVR-Beam.apk` on the Beam Pro. With a previously authorized Android device, use `adb -s DEVICE install -r Build\ALVR-Beam.apk`. An update requires the same signing key.
3. Connect the glasses, launch **ALVR Beam** from **MyGlasses**, and choose your PC on the same trusted LAN. The Beam checks the PC's video settings before starting ALVR. Match the client ID before trusting it on Windows.
4. For PC control, compare the code and confirm on **both** devices. Use the phone keyboard or touchpad without accessories, or pair peripherals in Android Bluetooth settings. The gear opens permissions, pointer height, overlay and stabilization. [Try the offline UI mock](mock/remote.html) by opening it locally in a browser.

**Privacy:** Head and hand poses go to the selected PC. Keyboard and mouse input use a separate paired TLS link while the app is focused. Optional Accessibility filtering forwards physical Win and Alt shortcuts (including Alt+Tab, Alt+Shift+Tab and Alt+Esc); it does not request screen content. Optional display-over-other-apps permission lets XREAL keep the glasses active when the phone switches apps. Discovery uses UDP 9946 and input uses TCP 9946, in addition to ALVR's own network requirements. Do not expose these services to the internet.

Hardware support depends on the XREAL runtime. Positional tracking and hands require compatible hardware; rotation-only tracking is the fallback. Phone text uses Windows Unicode input, which some raw-input games may ignore.

### Automatic compatibility

Update **both** apps for this feature. By default the Windows companion checks the active ALVR 20.14.1 profile on startup and on settings changes. When ALVR is idle it caps oversized **transcoding** widths at 1920 pixels per eye (automatic height), turns off foveated encoding and HDR, and checks the result. It does not edit the SteamVR render settings, bitrate, preferred refresh rate, prediction or client trust. In **Scale** mode the Beam limits its suggested eye size only when needed; this also affects the effective render size if the render setting itself uses Scale.

ALVR settings are shared across headsets and persist after closing the companion. Uncheck **Automatic compatibility** on Windows to manage the profile yourself; the Beam will still check it. No settings are written during an active connection. If ALVR requests a restart, the Beam waits for the companion to verify the new session and retries once. Keep just one ALVR Dashboard open.

If the companion does not reply, **Connect anyway** explicitly skips the check for that attempt. Use this with a legacy or standalone server only after checking its video settings. A busy or incompatible PC does not offer this bypass. The Beam still rejects unsupported streams, including widths over 4096 pixels across both eyes.

### Glasses quick settings

On glasses that forward the XREAL multi-function key, tap once to cycle supported electrochromic levels or hold to recenter. The increase/decrease keys adjust Android media volume when forwarded by XREAL. Some firmware handles these controls itself instead of forwarding key events.

While streaming, tap the **sliders** beside the settings gear on the Beam. **3DoF** tracks rotation only. **6DoF** also tracks position and is available when XREAL reports positional tracking support. The app remembers successful choices separately for each glasses model. The view may briefly blank as XREAL changes modes.

In **3DoF**, **Neck compensation** estimates how your eyes move when you turn or tilt your head. Start at **50%** and compare with **Off** (the default). At 100% the estimated pivot is 8 cm behind and 7.5 cm below the eye center. It cannot detect leaning or walking. **Recenter View** resets the neutral pose. SteamVR receives the estimated movement; choose **Settings → Stabilization → 2 m** to also correct translation locally at an approximate two-metre depth. The estimate is never added to 6DoF or used during temporary 6DoF position loss.

**Head prediction** switches live in Quick settings. **Off** removes the extra ALVR lead, **Original** passes sensor velocities through, and **Adaptive** reduces the lead as you slow down, stop or reverse. Choose Gentle, Balanced (default) or Strong braking. **Maximum lead** independently limits steady motion to 15, 30 or 45 ms. **Auto** uses ALVR's horizon for sensor velocities and caps estimates from consecutive poses at 30 ms. The readout shows ALVR's horizon, the requested lead for turns and (in 6DoF) movement, and the source of each active lead. These settings do not change local XREAL tracking, add position sensing to 3DoF, or change pointer prediction.

**Glasses brightness** adjusts the displays; **Electrochromic dimming** adjusts how much of the real world shows through the lenses. These are experimental XREAL hardware controls, not video filters. The panel reads device levels when opened and checks changes after you release a slider or tap +/−. Availability depends on the glasses, firmware and XREAL runtime. If a control is unavailable, use the glasses' own controls where supported.

### Remote modes

- **Beam:** Tap to select. Slide immediately to move only the SteamVR right thumbstick. Hold still for 250 ms until **Trigger held** appears, then slide to move the stick with the trigger pressed. Returning to the starting point centers the stick without releasing the trigger. Lift to release both.
- **Center Beam** aligns the pointer to the center of your current view without moving the world. **Recenter View** resets the view and the pointer together.
- **Hands:** Pinch to select or drag. Tracked hands stay active regardless of posture, so the receiving app can decide how to handle resting hands.
- **Start on:** The phone opens on Touchpad after setup. Choose **Settings → Start on** to select Beam, Hands, Touchpad or Keyboard for the next connection. A saved Hands preference falls back to Beam if unsupported. Pairing or resuming PC input is still required to use the desktop tabs.
- **Touchpad and Keyboard:** Both suspend the Beam controller and both hands, including their SteamVR buttons and local indicators. Head tracking, video and paired PC input continue. Switching between these tabs or losing the PC input connection does not re-enable VR controls. Select **Beam** or **Hands** to resume.
- **Touchpad clicks:** Tap with one finger for left-click or two fingers for right-click. Slide to move, or hold still for 200 ms until **Left button held** appears and then slide to drag. The separate **Left click** and **Right click** buttons press immediately and stay down while held. Quick clicks last about 80 ms so apps that poll once per frame can detect them.
- **Touchpad scrolling:** Slide two fingers horizontally or vertically. The first clear motion chooses the axis until you lift.
- **Pinch zoom:** Spread two fingers to zoom in or pinch to zoom out. **Settings → Pinch zoom** changes the mode and sensitivity (0.5×–3×) globally. **Native** (default, 1×) uses Windows Precision Touchpad gestures with the updated companion, falling back to Ctrl + wheel on unsupported Windows builds. **Fine Ctrl + wheel** holds Ctrl for the pinch and sends small wheel increments. Some apps round those increments to full steps. Lift before switching gestures.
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
