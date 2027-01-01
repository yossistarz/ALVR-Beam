using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Unity.XR.XREAL;
using UnityEngine;
using UnityEngine.XR;

namespace Avtl
{
    [RequireComponent(typeof(Camera))]
    public sealed partial class BeamClient : MonoBehaviour
    {
        readonly Eye[] eyes = new Eye[2];
        readonly Vector4[] projections = new Vector4[2];
        readonly List<DiscoveredPc> hosts = new List<DiscoveredPc>();
        Camera display;
        Material stereo;
#if AVTL_FORWARD
        ForwardDepth forward;
        bool projecting;
#endif
        Mesh screen;
        MeshRenderer background;
        PhonePanel phone;
        TextMesh hud;
        readonly WaitingFollow waitingFollow = new WaitingFollow();
        readonly GlassesHandoff handoff = new GlassesHandoff();
        Quaternion cardFacing;
        ScanSocket scan;
        UdpClient approval;
        VideoProbe probe;
        string confirmedServer;
        bool retried, offerManual;
        Alvr alvr;
        BeamInput input;
        InputOverlay overlay;
        readonly OverlayState visibility = new OverlayState();
        DiscoveredPc selectedPc;
        IPAddress selected => selectedPc?.Address;
        Tracking mode;
        Quaternion origin = Quaternion.identity, orientation = Quaternion.identity;
        readonly HeadTranslation translation = new HeadTranslation();
        readonly HeadPrediction prediction = new HeadPrediction();
        bool predictionReported;
        bool configured, switching, live;
        float deadline, scanEnd, nextScan, retryMode, lastTracked, nextNotice;
        string device, error, status;
        const string WaitingForStream = "Waiting for stream to start";
        static readonly Vector3 StandingHeight = Vector3.up * 1.6f;

        void OnEnable()
        {
            Application.onBeforeRender += SampleHead;
            XREALCallbackHandler.OnXREALGlassesBrightness += OnLevelChanged;
            XREALCallbackHandler.OnXREALGlassesECLevel += OnLevelChanged;
            XREALCallbackHandler.OnXREALGlassesRGBCameraPlugState += CameraChanged;
            XREALCallbackHandler.OnXREALGlassesWearingState += WearingChanged;
            XREALCallbackHandler.OnXREALGlassesKeyClick += GlassesKey;
        }

        void OnDisable()
        {
            waitingFollow.Reset();
            prediction.Reset();
            Application.onBeforeRender -= SampleHead;
            XREALCallbackHandler.OnXREALGlassesBrightness -= OnLevelChanged;
            XREALCallbackHandler.OnXREALGlassesECLevel -= OnLevelChanged;
            XREALCallbackHandler.OnXREALGlassesRGBCameraPlugState -= CameraChanged;
            XREALCallbackHandler.OnXREALGlassesWearingState -= WearingChanged;
            XREALCallbackHandler.OnXREALGlassesKeyClick -= GlassesKey;
            alvr?.SetMicrophone(0);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Launch()
        {
            var rig = new GameObject("AVTL head", typeof(Camera)) { tag = "MainCamera" };
            rig.AddComponent<BeamClient>();
        }

        public static int SavedNeckStrength(string key = "neckStrength") =>
            Mathf.Clamp(PlayerPrefs.GetInt(key,4),0,4);

        void Awake()
        {
            Application.runInBackground = true;
            neckStrength = SavedNeckStrength();
            prediction.Select((HeadPredictionMode)Mathf.Clamp(PlayerPrefs.GetInt("headPrediction",3),0,4));
            prediction.SetLimit(PlayerPrefs.GetInt("headLeadMs",0));
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            display = GetComponent<Camera>();
            display.clearFlags = CameraClearFlags.SolidColor;
            display.backgroundColor = Color.black;
            display.nearClipPlane = .05f;
            display.allowHDR = false;
            display.allowMSAA = false;
            stereo = new Material(Resources.Load<Shader>("Stereo"));
#if AVTL_FORWARD
            forward = new ForwardDepth();
            Debug.Log($"[AVTL] Forward depth supported: {forward.Supported}");
#endif
#if AVTL_DEPTH_HD
            stereo.EnableKeyword("AVTL_DEPTH_HD");
            Debug.Log("[AVTL] DepthHD comparison: measured hits, no surface smoothing; 2 m keeps depth delivery");
#endif
            var video = new GameObject("Stereo background", typeof(MeshFilter), typeof(MeshRenderer));
            video.transform.SetParent(transform, false);
            screen = new Mesh
            {
                vertices = new[] { new Vector3(-1, -1, 1), new Vector3(3, -1, 1), new Vector3(-1, 3, 1) },
                triangles = new[] { 0, 1, 2 }
            };
            video.GetComponent<MeshFilter>().sharedMesh = screen;
            background = video.GetComponent<MeshRenderer>();
            background.sharedMaterial = stereo;
            background.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            background.enabled = false;
            overlay = new InputOverlay(transform);
            hud = new GameObject("Connection status").AddComponent<TextMesh>();
            hud.transform.SetParent(transform, false);
            hud.transform.localPosition = Vector3.forward * 2;
            hud.anchor = TextAnchor.MiddleCenter;
            hud.alignment = TextAlignment.Center;
            hud.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            hud.GetComponent<MeshRenderer>().sharedMaterial = hud.font.material;
            hud.fontSize = 48;
            hud.richText = false;
            hud.characterSize = .007f;
            phone = new PhonePanel(Scan, Connect, Disconnect, Recenter, ToggleAudio, visibility, GlassesAction);
            Scan();
            Refresh();
        }

        void Refresh()
        {
            bool running = probe != null || alvr?.Running == true;
            phone.UpdateConnection(device, mode, running, live, alvr?.Muted == true,
                selectedPc, alvr?.Hostname, status, error, offerManual ? ConnectAnyway : (Action)null);
            bool calibrating = live && mode != Tracking.None && input.Calibration != null;
            hud.gameObject.SetActive(!live || mode == Tracking.None || calibrating);
            if (calibrating || mode == Tracking.None)
                hud.transform.SetLocalPositionAndRotation(calibrating ? new Vector3(0,.30f,2) : Vector3.forward * 2, Quaternion.identity);
            hud.characterSize = calibrating ? .004f : .007f;
            background.enabled = live && mode != Tracking.None && !calibrating;
            hud.text = "ALVR  /  BEAM\n" + (mode == Tracking.None ? "Check tracking on Beam Pro" :
                error != null ? "Check Beam Pro" : running ? status : "Choose a PC on Beam Pro");
            if (menuOpen) DrawMenuHud();
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            RenderHome();
#endif
        }

        sealed class ScanSocket : IDisposable
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            readonly AndroidJavaObject socket;
            TailnetScan vpn;
            public bool HasVpn => vpn != null;

            public ScanSocket()
            {
                using var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = player.GetStatic<AndroidJavaObject>("currentActivity");
                const string scanner = "com.avtl.beam.WifiDiscovery";
                try
                {
                    using var wifi = new AndroidJavaClass(scanner);
                    string local = wifi.CallStatic<string>("vpnAddress", activity);
                    if (Discovery.TryAddress(local, out var ip) && Discovery.IsTailAddress(ip))
                        vpn = new TailnetScan(ip);
                }
                catch (Exception e) when (e is SocketException || e is AndroidJavaException)
                {
                    Debug.LogWarning("[AVTL] VPN discovery unavailable. Continuing on Wi-Fi.");
                }
                try { socket = new AndroidJavaObject(scanner, activity, Discovery.Port); }
                catch (AndroidJavaException) when (vpn != null) { }
            }

            public void Send(string query) => socket?.Call("send", query);

            public bool Poll(out DiscoveredPc pc)
            {
                pc = null;
                try { if (vpn != null && vpn.Poll(out pc)) return true; }
                catch (SocketException) { vpn.Dispose(); vpn = null; }
                string packet = socket?.Call<string>("poll");
                if (packet == null) return false;
                int split = packet.IndexOf(' ');
                if (split > 0 && Discovery.TryAddress(packet.Substring(0, split), out var address))
                    pc = Discovery.ParseHost(address, Encoding.UTF8.GetBytes(packet.Substring(split + 1)));
                return true;
            }

            public void Dispose()
            {
                vpn?.Dispose();
                try { socket?.Call("close"); }
                catch (AndroidJavaException) { }
                socket?.Dispose();
            }
#else
            readonly UdpClient socket = new UdpClient(0) { EnableBroadcast = true };
            public bool HasVpn => false;

            public void Send(string text)
            {
                var query = Encoding.ASCII.GetBytes(text);
                socket.Send(query, query.Length, new IPEndPoint(IPAddress.Broadcast, Discovery.Port));
            }

            public bool Poll(out DiscoveredPc pc)
            {
                pc = null;
                if (socket.Available == 0) return false;
                IPEndPoint sender = null;
                var packet = socket.Receive(ref sender);
                if (sender.Port == Discovery.Port && Discovery.TryAddress(sender.Address.ToString(), out var address))
                    pc = Discovery.ParseHost(address, packet);
                return true;
            }

            public void Dispose() => socket.Dispose();
#endif
        }

        void Scan()
        {
            offerManual = false;
            scan?.Dispose();
            scan = null;
            hosts.Clear();
            error = null;
            LoadRecentPcs();
            ScanLink();
            try
            {
                scan = new ScanSocket();
                scanEnd = Time.unscaledTime + (scan.HasVpn ? 8 : 3);
                nextScan = 0;
                ShowComputers(true);
            }
            catch (Exception e) when (e is SocketException || e is AndroidJavaException)
            {
                ShowComputers(linkScanning);
            }
        }

        void Discover()
        {
            if (scan == null) return;
            try
            {
                float now = Time.unscaledTime;
                if (now >= nextScan)
                {
                    scan.Send(Discovery.CatalogQuery);
                    scan.Send(Discovery.IdentityQuery);
                    scan.Send(Discovery.Query);
                    nextScan = now + 1;
                }
                for (int n = 0; n < 8 && scan.Poll(out var pc); n++)
                {
                    if (pc != null && Discovery.AddHost(hosts, pc))
                    {
                        CheckKnownPc(pc);
                        ShowComputers(true);
                    }
                }
                if (now >= scanEnd)
                {
                    scan.Dispose();
                    scan = null;
                    ShowComputers(linkScanning);
                }
            }
            catch (Exception e) when (e is SocketException || e is AndroidJavaException)
            {
                scan?.Dispose();
                scan = null;
                ShowComputers(linkScanning);
            }
        }

        void Connect(DiscoveredPc pc)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            scanPending=false;
            panelId=Guid.NewGuid().ToString("N");
#endif
            scan?.Dispose();
            scan = null;
            selectedPc = pc;
            error = null;
            offerManual = false;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            if (pc.LinkId != null) { ConnectLink(); return; }
            EndLink();
            OpenMenu();
#else
            BeginVideo();
#endif
        }

        void BeginVideo()
        {
            menuOpen = false;
            phone.HideMenu();
            retried = false;
            confirmedServer = null;
            CheckVideo();
        }

        void CheckVideo()
        {
            offerManual = false;
            scan?.Dispose();
            scan = null;
            error = null;
            if (mode == Tracking.None) { Fail("Connect your glasses and wait for tracking."); return; }
            probe = new VideoProbe(confirmedServer);
            try { approval = new UdpClient(0); }
            catch (SocketException e) { Fail("Cannot check PC video settings: " + e.Message); return; }
            status = retried ? "Restarting stream" : "Checking PC video";
            nextNotice = 0;
            deadline = Time.unscaledTime + (retried ? 75 : 5);
            Refresh();
        }

        void PollVideo()
        {
            float now = Time.unscaledTime;
            try
            {
                if (now >= nextNotice)
                {
                    if (selectedPc.Id == null)
                    {
                        byte[] identity = Encoding.ASCII.GetBytes(Discovery.IdentityQuery);
                        approval.Send(identity,identity.Length,new IPEndPoint(selected,Discovery.Port));
                    }
                    byte[] data = Encoding.ASCII.GetBytes(probe.Query);
                    approval.Send(data,data.Length,new IPEndPoint(selected,Discovery.Port));
                    nextNotice = now + .5f;
                }
                for (int i = 0; i < 8 && approval.Available > 0; i++)
                {
                    IPEndPoint sender = null;
                    byte[] data = approval.Receive(ref sender);
                    if (!sender.Address.Equals(selected) || sender.Port != Discovery.Port || data.Length > 112) continue;
                    if (selectedPc.Id == null && Discovery.ParseHost(selected, data) is DiscoveredPc pc && pc.Id != null)
                    {
                        selectedPc = pc;
                        continue;
                    }
                    bool first = !probe.Responded;
                    probe.Receive(Encoding.ASCII.GetString(data));
                    if (probe.Error != null) { Fail(probe.Error); return; }
                    if (probe.Server != null)
                    {
                        confirmedServer = probe.Server;
                        int limit = probe.SourceLimit;
                        probe = null;
                        StartConnection(limit);
                        return;
                    }
                    if (first && probe.Responded && !retried)
                    {
                        deadline = now + 45;
                        status = "Waiting for ALVR";
                        Refresh();
                    }
                }
            }
            catch (SocketException e)
            {
                Fail("Video compatibility check failed: " + e.Message);
                return;
            }
            if (now < deadline) return;
            offerManual = probe.CanSkip;
            Fail(offerManual ? "No compatibility reply. Update or open ALVR Beam Streamer. Connect anyway skips the video check."
                : "ALVR is not ready. Check ALVR Beam Streamer on your PC.");
        }

        void ConnectAnyway()
        {
            if (!offerManual) return;
            offerManual = false;
            try { approval = new UdpClient(0); }
            catch (SocketException e) { Debug.LogWarning("Companion notifications unavailable: " + e.Message); }
            StartConnection(0);
        }

        void StartConnection(int sourceLimit)
        {
            if (mode == Tracking.None) { Fail("Connect your glasses and wait for tracking."); return; }
            if (alvr == null)
            {
                var size = Vector2Int.zero;
                uint hz = 0;
                if (!XREALPlugin.GetDeviceResolution(XREALComponent.XREAL_COMPONENT_DISPLAY_LEFT, ref size)
                    || size.x <= 0 || size.y <= 0 || !XREALPlugin.GetDeviceRefreshRate(ref hz) || hz == 0)
                {
                    Fail("Display timing unavailable. Reconnect your glasses.");
                    return;
                }
                for (int i = 0; i < 2; i++)
                {
                    var eye = (XREALComponent)i;
                    var pose = Pose.identity;
                    var matrix = Matrix4x4.identity;
                    if (!XREALPlugin.GetDevicePoseFromHead(eye, ref pose)
                        || !XREALPlugin.GetCameraProjectionMatrix(eye, .05f, 100, ref matrix)
                        || !(matrix.m00 > 0 && matrix.m11 > 0))
                    {
                        Fail("Could not read the glasses’ stereo calibration.");
                        return;
                    }
                    projections[i] = Eye.Projection(matrix);
                    eyes[i].position = Eye.Mirror(pose.position);
                    eyes[i].rotation = Eye.Mirror(pose.rotation);
                    // Request a guard band for local head movement while the next frame is in flight.
                    for (int j = 0; j < 4; j++) eyes[i].angles[j] = Mathf.Atan(projections[i][j] * 1.10f);
                }
                XREALPlugin.SetTargetFrameRate((int)hz);
                var suggested = size;
                if (sourceLimit > 0 && size.x > sourceLimit)
                    suggested = new Vector2Int(sourceLimit,Mathf.RoundToInt(size.y * (float)sourceLimit / size.x));
                alvr = new Alvr(eyes, suggested.x, suggested.y, hz);
                input = new BeamInput();
                phone.SetInput(input);
                Debug.Log($"[AVTL] {device} {size} per eye, {hz} Hz, SDK target {XREALPlugin.GetTargetFrameRate()}");
            }
            error = null;
            alvr.Connect(selected,confirmedServer != null);
            nextNotice = 0;
            status = "Approve on your PC";
            deadline = Time.unscaledTime + 60;
            Refresh();
        }

        void Disconnect()
        {
            CloseStream();
            if (ReturnToMenu(null)) return;
            CloseMenu();
            Scan();
            Refresh();
        }

        void CloseStream()
        {
            waitingFollow.Reset();
            ResetPlane();
            measureDraw = false;
            prediction.Reset();
            predictionReported = false;
            quickOpen = false;
            wearing = XREALWearingStatus.UNKNOWN;
            nextWearCheck = 0;
            probe = null;
            phone?.StopPcInput();
            approval?.Dispose();
            approval = null;
            live = false;
            visibility.Receive(Discovery.Desktop, 0);
            background.enabled = false;
            stereo.mainTexture = null;
#if AVTL_FORWARD
            stereo.DisableKeyword("AVTL_FORWARD");
            projecting = false;
            forward.Dispose();
#endif
            overlay.Hide();
            input?.Release();
            phone.SetInput(null);
            input = null;
            alvr?.Dispose();
            alvr = null;
        }

        void Fail(string reason)
        {
            Debug.LogWarning("[AVTL] " + reason);
            scan?.Dispose();
            scan = null;
            CloseStream();
            if (ReturnToMenu(reason)) return;
            error = reason;
            Refresh();
        }

        void Recenter()
        {
            waitingFollow.Reset();
            prediction.Reset();
            origin *= Quaternion.Euler(0, -orientation.eulerAngles.y, 0);
            translation.Reset(true);
            input?.CenterPointer();
        }

        void ToggleAudio()
        {
            alvr.ToggleMute();
            Refresh();
        }

        void MissingPose()
        {
            prediction.Reset();
            input?.Release();
            overlay.Hide();
            if (mode == Tracking.None ||
                TrackingPolicy.HoldLastView(live, Time.realtimeSinceStartup - lastTracked)) return;
            mode = Tracking.None;
            waitingFollow.Reset();
            translation.Reset(false);
            Debug.LogWarning("[AVTL] No usable head pose for 150 ms");
            Refresh();
        }

        void SampleHead()
        {
            var head = InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (!head.isValid || !head.TryGetFeatureValue(CommonUsages.deviceRotation, out var rotation)
                || !(Mathf.Abs(Quaternion.Dot(rotation, rotation) - 1) < .05f))
            {
                if (!head.isValid) configured = false;
                MissingPose();
                return;
            }
            if (!configured && !switching && Time.unscaledTime >= retryMode)
            {
                device = XREALPlugin.GetDeviceType().ToString().Replace("XREAL_DEVICE_TYPE_", "XREAL ").Replace('_', ' ');
                bool positionTracking = TrackingPolicy.UsePosition(SupportsPosition(),PlayerPrefs.GetInt(TrackingKey,6));
                _ = SetTracking(positionTracking,false);
            }
            bool flags = head.TryGetFeatureValue(CommonUsages.trackingState, out var state);
            bool hasPosition = head.TryGetFeatureValue(CommonUsages.devicePosition, out var point)
                && (!flags || (state & InputTrackingState.Position) != 0)
                && !float.IsNaN(point.sqrMagnitude) && !float.IsInfinity(point.sqrMagnitude);
            var active = XREALPlugin.GetTrackingType();
            bool rotationValid = flags ? (state & InputTrackingState.Rotation) != 0 :
                !head.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) || tracked;
            var current = TrackingPolicy.Resolve(rotationValid
                && (active == TrackingType.MODE_6DOF || active == TrackingType.MODE_3DOF),
                active == TrackingType.MODE_6DOF, hasPosition);
            if (current == Tracking.None)
            {
                MissingPose();
                return;
            }
            if (current != mode)
            {
                prediction.Reset();
                mode = current;
                Debug.Log("[AVTL] Tracking: " + mode);
                Refresh();
            }
            lastTracked = Time.realtimeSinceStartup;
            orientation = origin * rotation;
#if AVTL_MOTION
            if (live) ReplayPose(ref point,ref orientation);
#endif
            // A temporary loss of 6DoF position is not a request for simulated motion.
            translation.Sample(mode,origin * point,orientation,
                active == TrackingType.MODE_3DOF && !switching ? neckStrength * 25 : 0);
            Vector3 position = translation.Position;
            transform.SetLocalPositionAndRotation(position, orientation);
            if (!live)
            {
                var relative = Quaternion.Inverse(orientation) * waitingFollow.Step(orientation,Time.realtimeSinceStartupAsDouble);
                hud.transform.SetLocalPositionAndRotation(relative * (Vector3.forward * 2),relative);
            }
            if (alvr?.Video == null) return;
            if (!head.TryGetFeatureValue(CommonUsages.deviceVelocity, out var linear)) linear = Vector3.zero;
            if (!head.TryGetFeatureValue(CommonUsages.deviceAngularVelocity, out var spin)) spin = Vector3.zero;
            linear = origin * linear;
            var angular = origin * spin;
#if AVTL_MOTION
            linear = angular = Vector3.zero;
#endif
            prediction.Adjust(Time.realtimeSinceStartupAsDouble,alvr.HeadPredictionSeconds,
                position,orientation,ref linear,ref angular,mode == Tracking.Position);
            if (!predictionReported && (int)prediction.Mode >= 2 &&
                (angular != Vector3.zero || mode == Tracking.Position && linear != Vector3.zero))
            {
                predictionReported = true;
                Debug.Log("[AVTL] Adaptive head prediction active");
            }
            input.Sample(origin, translation.Anchor - StandingHeight, orientation, position + StandingHeight);
            if (live)
            {
                if (!alvr.CheckLateFrame())
                {
                    Fail("GPU video import failed during fast response.");
                    return;
                }
                var warp = translation.EffectiveWarp(phone.Warp);
                if (alvr.WaitingCard)
                {
                    cardFacing = waitingFollow.Step(orientation,Time.realtimeSinceStartupAsDouble);
                    warp = WarpMode.Rotation;
                }
                else waitingFollow.Reset();
#if AVTL_MOTION
                warp = motionWarp;
#endif
                UpdateDisplay(warp);
#if AVTL_FORWARD
                bool project = warp == WarpMode.Depth && alvr.HasDepth && forward.Supported;
                if (project != projecting)
                {
                    projecting = project;
                    if (project)
                    {
                        stereo.EnableKeyword("AVTL_FORWARD");
                        Debug.Log("[AVTL] Forward depth active");
                    }
                    else stereo.DisableKeyword("AVTL_FORWARD");
                }
                if (project)
                    forward.Project(stereo,alvr.Depth,alvr.Frame,eyes,projections,orientation,position + StandingHeight,
                        measureDraw ? gpuMarker : IntPtr.Zero);
                else if (warp == WarpMode.Depth) warp = WarpMode.Focus;
#else
                if (warp == WarpMode.Depth)
                {
                    if (alvr.HasDepth)
                    {
                        stereo.SetTexture("_BeamDepth",alvr.Depth);
                        stereo.SetVector("_DepthLimits",alvr.DepthLimits);
                    }
                    else warp = WarpMode.Focus;
                }
#endif
                UpdateEye(0,warp);
                UpdateEye(1,warp);
#if AVTL_MOTION
                CaptureEyes(warp);
#endif
                if (input.Calibration != null) hud.text = input.Calibration.Message;
                if (input.Calibration != null || visibility.Visible(Time.unscaledTime))
                    overlay.Update(input, position + StandingHeight, orientation, visibility.ShowTargets);
                else overlay.Hide();
            }
            alvr.Track(orientation, position + StandingHeight, translation.Velocity(linear,angular),
                angular, input, active == TrackingType.MODE_6DOF, mode == Tracking.Position);
            input.AfterTracking();
        }

        // This UDP channel carries only discovery and display status, never PC input.
        void CheckCompanion()
        {
            try
            {
                if (Time.unscaledTime >= nextNotice)
                {
                    byte[] data = Encoding.ASCII.GetBytes(live ? Discovery.View : Discovery.Waiting + alvr.Hostname);
                    approval.Send(data, data.Length, new IPEndPoint(selected, Discovery.Port));
                    nextNotice = Time.unscaledTime + (live ? .35f : 2f);
                }
                if (approval.Available == 0) return;
                IPEndPoint sender = null;
                string reply = Encoding.ASCII.GetString(approval.Receive(ref sender));
                if (!sender.Address.Equals(selected) || sender.Port != Discovery.Port) return;
                if (live) visibility.Receive(reply, Time.unscaledTime);
                else if (reply == Discovery.Declined + alvr.Hostname)
                    Fail("Connection declined on the PC.");
            }
            catch (SocketException e)
            {
                Debug.LogWarning("Companion notifications unavailable: " + e.Message);
                approval.Dispose();
                approval = null;
            }
        }

        void Update()
        {
            bool glassesOnly = GlassesOnly;
            if (handoff.EndSession(Time.realtimeSinceStartupAsDouble, glassesOnly))
            {
                StopForPause();
                return;
            }
            Discover();
            PollLink();
            phone.AnimateScan();
            PollMenu();
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            PollHome();
#endif
            if (probe != null) { PollVideo(); return; }
            if (alvr == null || !alvr.Running) return;
            if (live)
            {
                var calibration = input.Calibration;
                bool backgroundOnly = glassesOnly || handoff.Paused;
                phone.SetBackground(backgroundOnly);
                ReportWear();
                if (backgroundOnly) alvr.SetMicrophone(0);
                phone.UpdateRemote(alvr,orientation);
                if (alvr == null) return;
                var selectedWarp = translation.EffectiveWarp(phone.Warp);
                bool request = selectedWarp == WarpMode.Depth || selectedWarp == WarpMode.XrealPlane;
#if AVTL_MOTION
                request = true;
#elif AVTL_DEPTH_HD
                // Keep the entire depth pipeline active on both sides of the shader comparison.
                request |= selectedWarp == WarpMode.Focus;
#endif
                alvr.RequestDepth(request,selectedWarp == WarpMode.XrealPlane);
                if (quickOpen && !backgroundOnly) UpdateGlasses();
                if (calibration != input.Calibration) Refresh();
            }
            if (mode == Tracking.None && Time.realtimeSinceStartup - lastTracked > 3)
            {
                Fail("Head tracking lost. Check the glasses and reconnect.");
                return;
            }
            string fault = alvr.Pump(!live || Time.realtimeSinceStartup - lastTracked < .1f,
                live ? phone.FrameTiming : FrameTiming.Normal);
            if (fault != null) { Fail(fault); return; }
            if (alvr.RestartRequested)
            {
                if (retried || confirmedServer == null || live)
                {
                    Fail("ALVR requested a restart. Check the PC streamer before reconnecting.");
                    return;
                }
                // Stop native reconnection until the companion sees a new, compatible driver.
                CloseStream();
                retried = true;
                CheckVideo();
                return;
            }
            if (!live && alvr.LastFrame > 0)
            {
                live = true;
                SaveMenuChoice();
                nextNotice = 0;
                stereo.mainTexture = alvr.Video;
                status = "Streaming";
                Refresh();
            }
            else if (!live && status != WaitingForStream && (alvr.Video != null || alvr.Message.Contains("Successful connection")))
            {
                status = WaitingForStream;
                deadline = Time.unscaledTime + 30;
                Refresh();
            }
            else if (live && Time.unscaledTime - alvr.LastFrame > 5)
                Fail("Video interrupted. Check Wi-Fi and reconnect.");
            else if (!live && Time.unscaledTime >= deadline)
                Fail("No video. Check PC approval and ALVR Beam Streamer.\n" + alvr.Message);
            else if (approval != null && (live || alvr.Video == null)) CheckCompanion();
        }

        void UpdateEye(int i,WarpMode warp)
        {
            var frame = i == 0 ? alvr.Frame.left : alvr.Frame.right;
            if (alvr.WaitingCard) frame.rotation = Eye.Mirror(cardFacing);
            frame.Bind(stereo, i, eyes[i], projections[i], orientation, translation.Position + StandingHeight,
                warp);
        }

        bool GlassesOnly => (live && phone != null && phone.IsFloating) ||
            (XREALMultiResumeMediator.Singleton != null && XREALMultiResumeMediator.Singleton.IsMultiResumeBackground);

        void OnApplicationFocus(bool focused)
        {
            if (!focused) alvr?.SetMicrophone(0);
        }

        void OnApplicationPause(bool paused)
        {
            waitingFollow.Reset();
            prediction.Reset();
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            suspended=paused && !GlassesOnly;
            if (suspended) { scanPending=false; CloseHome(); }
            if (!paused && phone!=null && !live && !menuOpen && probe==null && alvr?.Running!=true) Scan();
#endif
            if (!paused)
            {
                handoff.Resume();
                configured = false;
                return;
            }
            alvr?.SetMicrophone(0);
            if (live)
            {
                phone.SetBackground(true);
                // On some phones Android pauses the controller before XREAL
                // signals that the glasses display is still rendering.
                handoff.Pause(Time.realtimeSinceStartupAsDouble,phone.CanBackground);
                if (!handoff.EndSession(Time.realtimeSinceStartupAsDouble,GlassesOnly)) return;
            }
            else if (GlassesOnly) return;
            StopForPause();
        }

        void StopForPause()
        {
            if (selectedPc?.LinkId != null && (menuOpen || probe != null || alvr?.Running == true))
            {
                CloseStream();
                CloseMenu();
                EndLink();
                Refresh();
                return;
            }
            if (menuOpen) { CloseMenu(); Scan(); Refresh(); }
            if (probe != null || alvr?.Running == true) Fail("Session paused. Reconnect to resume.");
        }

        void OnDestroy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            CloseHome();
#endif
#if AVTL_MOTION
            EndCapture();
#endif
            scan?.Dispose();
            CloseMenu();
            CloseStream();
            EndLink();
            overlay.Dispose();
            Destroy(screen);
            Destroy(stereo);
        }
    }
}
