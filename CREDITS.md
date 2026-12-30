# Credits and third-party notices

ALVR Beam is developed by [yossistarz](https://github.com/yossistarz) and contributors, with assistance from GitHub Copilot. Our original work is [MIT licensed](LICENSE). The following projects remain the work of their respective authors. No affiliation, sponsorship or endorsement is implied.

## Streaming and XR

- [FFmpeg](https://ffmpeg.org/) by the FFmpeg developers. The V0.14.2 Windows ZIP includes the separate, unmodified [Gyan Windows build](https://www.gyan.dev/ffmpeg/builds/) 9.0.2-full_build under GPL v3. See `FFmpeg\LICENSE` and `FFmpeg\README.txt` in the ZIP for the license, build configuration and [source revision](https://github.com/FFmpeg/FFmpeg/commit/946fcce07b).
- NVIDIA NVENC API header, copyright (c) 2010-2022 NVIDIA Corporation, used from the pinned ALVR source by the Direct build. See `NVENC-LICENSE.txt` in the Direct output. The encoder runtime is supplied by the installed NVIDIA driver.
- [ALVR](https://github.com/alvr-org/ALVR/tree/v20.14.1) by alvr-org and the [ALVR contributors](https://github.com/alvr-org/ALVR/graphs/contributors), building on [polygraphene's original ALVR](https://github.com/polygraphene/ALVR). Copyright (c) 2018-2019 polygraphene, 2020-2024 alvr-org. [MIT license](https://github.com/alvr-org/ALVR/blob/v20.14.1/LICENSE). Provides the client core, protocol, video/audio pipeline, SteamVR driver, encoders and Dashboard. Our client-side changes are in `Native/client.patch` and `Native/frames.patch`. The APK includes the [client core notice](https://github.com/alvr-org/ALVR/blob/v20.14.1/alvr/client_core/LICENSE). Keep the Dashboard's own `licenses` directory with it.
- [Valve OpenVR](https://github.com/ValveSoftware/openvr/tree/4c85abcb7f7f1f02adaf3812018c99fc593bc341), copyright (c) 2015 Valve Corporation, [BSD 3-Clause terms](https://github.com/ValveSoftware/openvr/blob/4c85abcb7f7f1f02adaf3812018c99fc593bc341/LICENSE). The companion uses the upstream C# bindings and runtime DLL; the scene tests use its C++ SDK. Steam, SteamVR and the installed controller render models belong to their respective owners and are not included here.
- [XREAL](https://docs.xreal.com/) for Beam Pro, MyGlasses, XREAL SDK 3.1.0, display integration, gestures, tracking and Multi Resume. The SDK is **not** distributed in this repository or sublicensed under MIT. Review the [SDK terms](https://developer.xreal.com/download/) and [privacy policy](https://www.xreal.com/privacy-policy/) before use and distribution.
- [Unity Technologies](https://unity.com/legal) for Unity 6, XR Plug-in Management, XR Hands, XR Core Utilities, XR Interaction Toolkit, Input System and Unity UI. Exact dependencies are in `Beam/Packages/packages-lock.json`. Each package has its own license and third-party notices.
- Android Open Source Project and Google for Android, MediaCodec, the NDK, system keyboard, pointer capture and Accessibility APIs; Khronos Group for OpenGL ES, EGL and OpenXR conventions. Microsoft for Windows, .NET, WPF, DPAPI and the Windows input APIs.

## Engineering and design references

- [Pocket XR](https://github.com/pocket-xr/pocket-xr) for public engineering notes on glasses and PCVR streaming; [Moonlight Android](https://github.com/moonlight-stream/moonlight-android) for keyboard capture research; [XREAL SDK Template](https://github.com/dengxian-xreal/XREALSDKTemplate) for configuration guidance. These are references, not bundled applications.
- [Virtual Desktop](https://www.vrdesktop.net/) for the remote-workspace inspiration. No Virtual Desktop assets or software are included.
- Rust and Cargo contributors, [cbindgen](https://github.com/mozilla/cbindgen), LLVM/Clang, Git, PowerShell and the authors of the crates in [ALVR's locked dependency tree](https://github.com/alvr-org/ALVR/blob/v20.14.1/Cargo.lock). Testing uses xUnit, Microsoft.NET.Test.Sdk, Python, NumPy, FFmpeg, Node.js, Playwright and Chromium.

For redistribution, retain this project's MIT notice, upstream license files, Unity/package notices and the notices required by the exact SDKs, codecs, native libraries and binaries you ship. This credit list is not a license to redistribute third-party components.
