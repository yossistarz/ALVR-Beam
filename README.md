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
3. Connect the glasses, launch **ALVR Beam** from **MyGlasses**, and choose your PC on the same trusted LAN. Match the client ID before trusting it on Windows. For a Beam Pro, start with H.264 at **1920 pixels per eye**. Wider streams can exceed the hardware decoder limit.
4. For PC control, compare the code and confirm on **both** devices. Use the phone keyboard or touchpad without accessories, or pair peripherals in Android Bluetooth settings. The gear opens permissions, pointer height, overlay and stabilization. [Try the offline UI mock](mock/remote.html) by opening it locally in a browser.

**Privacy:** Head and hand poses go to the selected PC. Keyboard and mouse input use a separate paired TLS link while the app is focused. Optional Accessibility filtering handles Windows shortcuts; it does not request screen content. Optional display-over-other-apps permission lets XREAL keep the glasses active when the phone switches apps. Discovery uses UDP 9946 and input uses TCP 9946, in addition to ALVR's own network requirements. Do not expose these services to the internet.

Hardware support depends on the XREAL runtime. Positional tracking and hands require compatible hardware; rotation-only tracking is the fallback. Phone text uses Windows Unicode input, which some raw-input games may ignore.

See [build and test instructions](AGENTS.md), [credits and third-party terms](CREDITS.md), and the [MIT license](LICENSE) for our original work.
