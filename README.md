# ALVR Beam

Stream SteamVR from Windows to an XREAL Beam Pro and compatible glasses. Point with the Beam, pinch with tracked hands, or use the phone as a touchpad and keyboard. **ALVR Beam Streamer** is the Windows companion. This is an independent project, not an official ALVR or XREAL release.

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

### Remote modes

- **Beam:** Tap to select. Slide immediately to move only the SteamVR right thumbstick. Hold still for 250 ms until **Trigger held** appears, then slide to move the stick with the trigger pressed. Returning to the starting point centers the stick without releasing the trigger. Lift to release both.
- **Center Beam** aligns the pointer to the center of your current view without moving the world. **Recenter View** resets the view and the pointer together.
- **Hands:** Pinch to select or drag. Tracked hands stay active regardless of posture, so the receiving app can decide how to handle resting hands.
- **Touchpad and Keyboard:** Both suspend the Beam controller and both hands, including their SteamVR buttons and local indicators. Head tracking, video and paired PC input continue. Switching between these tabs or losing the PC input connection does not re-enable VR controls. Select **Beam** or **Hands** to resume.
- **Touchpad clicks:** Tap to click, slide to move, or hold still for 200 ms until **Left button held** appears and then slide to drag. The separate **Left click** and **Right click** buttons press immediately and stay down while held. Quick clicks last about 80 ms so apps that poll once per frame can detect them.

### Hand aiming

With supported glasses, open **Settings → Left hand aim** or **Right hand aim**. Choose **XREAL native** (default, with ergonomic fallback), **Ergonomic** (estimated shoulder and wrist), or **Head assisted** (includes head direction, not eye tracking). Pinching uses recent aiming history to reduce selection drift, then allows deliberate dragging.

Choose **Calibrate** for each hand. Face forward, point naturally at each of nine rings in the glasses, pause briefly, pinch and release. The stream stays connected, but the local targets replace the video and hand input is withheld from SteamVR. The phone compares all three methods at three depths. Review the estimated error, steadiness and pinch shift; save the recommendation or cancel without changing your profile. Only the selected method and angular correction are saved, not raw samples. Use **Reset this hand** to clear that side.

**Settings → Target visibility → Hide** hides both Beam and hand dots while keeping hand outlines, pointing, clicking and dragging active. This preserves the previous **Outline only** choice. **Local overlay** still controls the overall overlay, and calibration rings remain visible. **Hand dot depth** sets the approximate screen distance when dots are shown. SteamVR and other apps can still draw their own indicators.

### Mouse responsiveness (experimental)

Open the remote's gear after connecting. **Mouse prediction: Strong** and **Fast response: On** are the defaults for anyone who hasn't chosen settings yet. Each can be changed independently. Upgrades keep your saved choices, including Off.

- **Fast response** requests unbatched input. After at least 200 ms without motion, the first real movement starts a 150 ms window where the Beam selects the newest available decoded image just before rendering, rather than locking in an older image during Update. Continuous movement then returns to normal frame acquisition with one late retry on a miss. The counter shows successful pre-render reads, not measured latency savings. SteamVR still controls frame production. This does not change refresh rate, bitrate, resolution or mouse prediction strength.
- **Mouse prediction** works with a physical mouse or the phone touchpad. Choose **Measure only** to compare forecasts without moving the pointer ahead. The Windows companion compares four motion models against later timestamped movement and reports rolling median/95th-percentile errors in relative counts at 8, 16, 24, 32 and 48 ms. Update both ends for prediction; older peers use ordinary input.
- **Light / Balanced / Strong** allow up to 8 / 16 / 24 ms of prediction for steady strokes. Recent ALVR frame rate and latency limit the horizon; they do not measure mouse-to-photon latency. The companion subtracts earlier predictions from subsequent movement and settles the remaining lead before clicks or on idle. It never predicts clicks or drags. Windows acceleration and spatial focus changes can still cause overshoot; use Off for precision work. No motion traces are saved.

For PCs without the Steam client, see [Valve's official offline deployment and licensing guide](https://partner.steamgames.com/doc/features/steamvr/enterprise). This is not a separate SteamVR download. The current **Start SteamVR** button uses Steam.

See [build and test instructions](AGENTS.md), [credits and third-party terms](CREDITS.md), and the [MIT license](LICENSE) for our original work.
