using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avtl
{
    public enum WarpMode { Rotation, Focus, Off, Depth, XrealPlane }

    public sealed partial class PhonePanel
    {
        public WarpMode Warp { get; private set; } = WarpMode.Rotation;
        public bool Paced { get; private set; }

        public void SetPacing(bool enabled)
        {
            Paced = enabled;
            PlayerPrefs.SetInt("framePacing",enabled ? 1 : 0);
            PlayerPrefs.Save();
        }

        double fastUntil, onsetUntil;
        public FrameTiming FrameTiming
        {
            get
            {
                double now = Time.realtimeSinceStartupAsDouble;
                bool fast = !glassesOnly && now < fastUntil;
                if (fast && now < onsetUntil) return FrameTiming.Latest;
                if (Paced) return FrameTiming.Paced;
                return fast ? FrameTiming.Retry : FrameTiming.Normal;
            }
        }
        static readonly Color Ink = new Color32(250, 250, 254, 255);
        static readonly Color Muted = new Color32(184, 187, 199, 255);
        static readonly Color Accent = new Color32(255, 112, 62, 255);
        static readonly Color Night = new Color32(20, 21, 27, 255);
        static readonly Color Slate = new Color32(39, 41, 50, 255);
        static readonly Color Sky = new Color32(102, 222, 178, 255);
        readonly Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        readonly RectTransform panel;
        readonly Text brand;
        readonly Action scan, end, recenter, audio;
        readonly Action<string> glasses;
        Action connectAnyway;
        Action<int> menuAction;
        PcMenuState menu;
        string menuTitle, menuCode, menuNotice;
        bool rememberMode, legacyMode, menuRetry;
        readonly Action<DiscoveredPc> connect;
        readonly OverlayState visibility;
        DiscoveredPc selected;
        bool searching, manual, running, live, muted, privacy, glassesOnly, wasDesktopMode;
        string address, client, status, error, entered = "";
        Text tracking;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
        string lastTracking, lastDetail;
        static readonly float[] DotDepths = {1f, 1.5f, 2f, 3f};
        int dotDepth;
        bool lastHands, lastMuted;
        float nextFrameReport;
        int reportedChecks;
        int lastMicrophone = -1;
        long airSession;
        readonly BeamInput.AirAim airAim = new BeamInput.AirAim();
        bool airTracked;
        AndroidJavaClass pc;
#else
        Text inputStatus, overlayButton;
#endif
        BeamInput input;
        readonly Sprite rounded;
        bool nativeHome;

        public void UseNativeHome(bool visible)
        {
            nativeHome=visible;
            panel.GetComponentInParent<Canvas>().enabled=!visible;
            if (!visible && !live) Draw();
        }

        public PhonePanel(Action scan, Action<DiscoveredPc> connect, Action end, Action recenter, Action audio,
            OverlayState visibility, Action<string> glasses = null)
        {
            this.glasses = glasses;
            this.visibility = visibility;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
#if AVTL_PREFER_DEPTH
            Warp = SavedWarp(WarpMode.Depth);
#else
            Warp = SavedWarp(WarpMode.Rotation);
#endif
            Paced = PlayerPrefs.GetInt("framePacing",0) == 1;
            visibility.Mode = (OverlayMode)Mathf.Clamp(PlayerPrefs.GetInt("overlay",0),0,2);
            // Preserve the former "Outline only" preference when upgrading.
            visibility.ShowTargets = PlayerPrefs.GetInt("handStyle",0) == 0;
#endif
            this.scan = scan;
            this.connect = connect;
            this.end = end;
            this.recenter = recenter;
            this.audio = audio;
            new GameObject("Touch", typeof(EventSystem), typeof(StandaloneInputModule));
            var canvas = new GameObject("Beam Pro", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var scaler = canvas.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(720, 1360);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            canvas.AddComponent<Image>().color = Night;
            var texture = new Texture2D(64, 64, TextureFormat.RGBA32, false);
            for (int y = 0; y < 64; y++)
                for (int x = 0; x < 64; x++)
                {
                    var delta = new Vector2(x - 31.5f, y - 31.5f);
                    texture.SetPixel(x,y,new Color(1,1,1,Mathf.Clamp01(32 - delta.magnitude)));
                }
            texture.Apply(false,true);
            rounded = Sprite.Create(texture,new Rect(0,0,64,64),new Vector2(.5f,.5f),100,
                0,SpriteMeshType.FullRect,new Vector4(31,31,31,31));
            panel = new GameObject("Controls", typeof(RectTransform)).GetComponent<RectTransform>();
            panel.SetParent(canvas.transform, false);
            panel.sizeDelta = new Vector2(660, 1300);
            brand = Label(canvas.transform, "ALVR   /   BEAM", 0, -576, 38, Accent, true);
#if AVTL_REPLAY
            brand.text = "ALVR BEAM   /   TEST REPLAY";
#endif
            tracking = Label(canvas.transform, "", 0, 566, 30, Ink, true);
        }

        public static WarpMode SavedWarp(WarpMode initial, string key = "warp") =>
            (WarpMode)Mathf.Clamp(PlayerPrefs.GetInt(key,(int)initial),0,(int)WarpMode.XrealPlane);

        T Make<T>(Transform parent, string name, float x, float y, float w, float h) where T : Graphic
        {
            var node = new GameObject(name, typeof(RectTransform));
            var graphic = node.AddComponent<T>();
            var rect = graphic.rectTransform;
            rect.SetParent(parent, false);
            rect.sizeDelta = new Vector2(w, h);
            rect.anchoredPosition = new Vector2(x, -y);
            return graphic;
        }

        Text Label(Transform parent, string value, float x, float y, int size, Color color,
            bool bold = false, float w = 640, float h = 108)
        {
            var label = Make<Text>(parent, "Text", x, y, w, h);
            label.font = font;
            label.fontSize = size;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.alignment = TextAnchor.MiddleCenter;
            label.supportRichText = false;
            label.text = value;
            label.color = color;
            label.raycastTarget = false;
            return label;
        }

        Image Button(string text, float y, Action action, bool primary = false, float x = 0, float width = 612)
        {
            var image = Card(text, x, y, width, 98);
            image.color = primary ? Accent : Slate;
            var btn = image.gameObject.AddComponent<Button>();
            btn.targetGraphic = image;
            if (action != null) btn.onClick.AddListener(() => action());
            Label(image.transform, text, 0, 0, 30, primary ? Night : Ink, true, width);
            return image;
        }

        Image Card(string name, float x, float y, float width, float height, Transform parent = null)
        {
            var image = Make<Image>(parent ?? panel,name,x,y,width,height);
            image.sprite = rounded;
            image.type = Image.Type.Sliced;
            image.color = Slate;
            return image;
        }

        public void SetInput(BeamInput source)
        {
            input = source;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            if (input != null)
            {
                input.LowPointer = PlayerPrefs.GetInt("height",0) == 0;
                dotDepth = Mathf.Clamp(PlayerPrefs.GetInt("dotDepth",2),0,DotDepths.Length-1);
                input.DotDepth = DotDepths[dotDepth];
                for (int i = 0; i < 2; i++)
                    LoadAim(i,(HandMethod)Mathf.Clamp(PlayerPrefs.GetInt("aim"+i,0),0,2));
            }
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
        void LoadAim(int side, HandMethod method)
        {
            string key = $"aim{side}.{method}";
            input.SelectAim(side,method,new Vector2(PlayerPrefs.GetFloat(key+".yaw"),PlayerPrefs.GetFloat(key+".pitch")));
        }

        void SaveAim(int side, HandMethod method)
        {
            PlayerPrefs.SetInt("aim"+side,(int)method);
            PlayerPrefs.Save();
            LoadAim(side,method);
            lastTracking = null;
        }

        void SaveCalibration()
        {
            var session = input.Calibration;
            if (session == null || !session.Done || session.Best < 0) return;
            var method = (HandMethod)session.Best;
            var offset = session.Offset(session.Best);
            string key = $"aim{session.Side}.{method}";
            PlayerPrefs.SetFloat(key+".yaw",offset.x);
            PlayerPrefs.SetFloat(key+".pitch",offset.y);
            SaveAim(session.Side,method);
            input.EndCalibration();
        }
#endif

        public bool CanBackground
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
                return pc != null && pc.CallStatic<bool>("canBackground");
#else
                return false;
#endif
            }
        }

        public bool IsFloating
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
                return pc != null && pc.CallStatic<bool>("isFloating");
#else
                return false;
#endif
            }
        }

        public void SetBackground(bool active)
        {
            if (glassesOnly == active) return;
            glassesOnly = active;
            if (active)
            {
                fastUntil = onsetUntil = 0;
                input.EndCalibration();
                wasDesktopMode = input.DesktopMode;
                input.ReadPad(-1);
            }
            else if (!wasDesktopMode) input.ReadPad(0);
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            airTracked = false;
            pc?.CallStatic("background",active);
#endif
        }

        public void SetWearing(int state)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            pc?.CallStatic("wearing",state);
#endif
        }

        public void UpdateGlasses(int dof, bool supportsSix, bool switching, int neckStrength, GlassesLevel brightness,
            GlassesLevel dimming, string hint, string message)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            pc?.CallStatic("glasses",dof,supportsSix,switching,neckStrength,brightness.Value,brightness.Count,
                dimming.Value,dimming.Count,brightness.Requested >= 0 || dimming.Requested >= 0,hint,message,Paced);
#endif
        }

        public void UpdateHeadPrediction(HeadPrediction prediction, bool positional)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            pc?.CallStatic("headPrediction",(int)prediction.Mode,prediction.LimitMs,prediction.HorizonMs,
                prediction.RotationPercent,positional ? prediction.PositionPercent : -1,prediction.EstimateFlags);
#endif
        }

        public void AdjustVolume(int direction)
        {
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            pc?.CallStatic("volume",direction);
#endif
        }

        public void UpdateRemote(Alvr stream, Quaternion headRotation)
        {
            if (input == null || glassesOnly) return;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            if (pc == null) return;
            int lateChecks = stream.LateChecks, lateFrames = stream.LateFrames;
            int mic = stream.MicrophoneState;
            if (mic != lastMicrophone)
            {
                lastMicrophone = mic;
                pc.CallStatic("microphone",mic);
            }
            long pad = pc.CallStatic<long>("readPad");
            input.ReadPad(pad);
            if (pad < -1)
            {
                if (pad != airSession)
                {
                    airTracked = false;
                    if (input.Hands && !input.Switch()) pc.CallStatic("switchFailed",true);
                }
                if (BeamInput.TryBeamRotation(out var direction))
                {
                    if (!airTracked)
                    {
                        airAim.Reset(direction);
                        input.CenterPointer();
                    }
                    airTracked = true;
                    var aim = airAim.Sample(direction);
                    var steady = airAim.Stabilize(direction,Time.unscaledDeltaTime);
                    pc.CallStatic("aim",pad,aim.x,aim.y,input.AirRay(steady,headRotation));
                }
                else if (airTracked || pad != airSession)
                {
                    airTracked = false;
                    pc.CallStatic("aim",pad,float.NaN,float.NaN,0);
                }
            }
            airSession = pad;
            for (int i = 0; i < 16; i++)
            {
                string action = pc.CallStatic<string>("pollAction");
                if (string.IsNullOrEmpty(action)) break;
                if (action.StartsWith("quick",StringComparison.Ordinal))
                {
                    glasses?.Invoke(action);
                    continue;
                }
                switch (action)
                {
                    case "tap": input.Touch(true); input.Touch(false); break;
                    case "down": input.Touch(true); break;
                    case "up": input.Touch(false); break;
                    case "mouseStart":
                        onsetUntil = Time.realtimeSinceStartupAsDouble + .15;
                        goto case "mouseActive";
                    case "mouseActive": fastUntil = Time.realtimeSinceStartupAsDouble + .20; break;
                    case "mouseIdle": fastUntil = onsetUntil = 0; break;
                    case "centerBeam":
                        if (!input.Hands && !input.DesktopMode) input.CenterPointer();
                        break;
                    case "center": recenter(); break;
                    case "mute": audio(); break;
                    case "mic": stream.SetMicrophone(pc.CallStatic<int>("micDevice")); break;
                    case "micOff": stream.SetMicrophone(0); break;
                    case "end": end(); return;
                    case "calibrate0": case "calibrate1":
                        if (!input.Calibrate(action[9]-'0')) pc.CallStatic("switchFailed",input.Hands);
                        lastTracking = null;
                        break;
                    case "cancelAim": input.EndCalibration(); lastTracking = null; break;
                    case "saveAim": SaveCalibration(); break;
                    case "aim00": case "aim01": case "aim02":
                    case "aim10": case "aim11": case "aim12":
                        SaveAim(action[3]-'0',(HandMethod)(action[4]-'0'));
                        break;
                    case "resetAim0": case "resetAim1":
                        int side = action[8]-'0';
                        for (int method = 0; method < 3; method++)
                        {
                            string key = $"aim{side}.{(HandMethod)method}";
                            PlayerPrefs.DeleteKey(key+".yaw");
                            PlayerPrefs.DeleteKey(key+".pitch");
                            LoadAim(side,(HandMethod)method);
                        }
                        SaveAim(side,HandMethod.Native);
                        break;
                    case "depth0": case "depth1": case "depth2": case "depth3":
                        dotDepth = action[5]-'0';
                        input.DotDepth = DotDepths[dotDepth];
                        PlayerPrefs.SetInt("dotDepth",dotDepth);
                        PlayerPrefs.Save();
                        lastTracking = null;
                        break;
                    case "hands": case "beam":
                        if (input.Hands != (action == "hands") && !input.Switch())
                        {
                            Debug.LogWarning("[AVTL] XREAL rejected the input source change.");
                            pc.CallStatic("switchFailed",input.Hands);
                        }
                        break;
                    case "height0": case "height1":
                        input.LowPointer = action == "height0";
                        PlayerPrefs.SetInt("height",input.LowPointer ? 0 : 1);
                        PlayerPrefs.Save();
                        break;
                    case "overlay0": case "overlay1": case "overlay2":
                        visibility.Mode = (OverlayMode)(action[7] - '0');
                        PlayerPrefs.SetInt("overlay",(int)visibility.Mode);
                        PlayerPrefs.Save();
                        break;
                    case "targets0": case "targets1":
                        visibility.ShowTargets = action == "targets0";
                        PlayerPrefs.SetInt("handStyle",visibility.ShowTargets ? 0 : 1);
                        PlayerPrefs.Save();
                        break;
                    case "warp0": case "warp1": case "warp2": case "warp3": case "warp4":
                        Warp = (WarpMode)(action[4] - '0');
                        PlayerPrefs.SetInt("warp",(int)Warp);
                        PlayerPrefs.Save();
                        break;
                }
            }
            if (lastTracking == tracking.text && lastDetail == input.Status &&
                lastHands == input.Hands && lastMuted == muted &&
                (reportedChecks == lateChecks || Time.unscaledTime < nextFrameReport)) return;
            reportedChecks = lateChecks;
            nextFrameReport = Time.unscaledTime + 1;
            lastTracking = tracking.text;
            lastDetail = input.Status;
            lastHands = input.Hands;
            lastMuted = muted;
            var calibration = input.Calibration;
            pc.CallStatic("update",lastTracking,lastDetail ?? "",lastHands,lastMuted,lateChecks,lateFrames,
                (int)input.Method(0),(int)input.Method(1),dotDepth,calibration?.Step ?? -1,
                calibration?.Best ?? -1,calibration?.Results ?? "");
#else
            if (inputStatus != null) inputStatus.text = input.Status;
#endif
        }

        public void StopPcInput()
        {
            fastUntil = onsetUntil = 0;
#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
            if (pc == null) return;
            pc.CallStatic("close");
            pc.Dispose();
            pc = null;
            lastMicrophone = -1;
            lastTracking = lastDetail = null;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR && !AVTL_REPLAY
        void DrawInput()
        {
            if (pc != null) return;
            pc = new AndroidJavaClass("com.avtl.beam.PcControls");
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                pc.CallStatic("open",activity,address,selected.Name,selected.Id ?? "",tracking.text,input.Hands,input.SupportsHands,
                    muted,input.LowPointer ? 0 : 1,(int)visibility.Mode,(int)Warp,visibility.ShowTargets ? 0 : 1);
        }
#else
        static void Hold(Image button, Action<bool> action)
        {
            var trigger = button.gameObject.AddComponent<EventTrigger>();
            void Bind(EventTriggerType type, bool down)
            {
                var entry = new EventTrigger.Entry { eventID = type };
                entry.callback.AddListener(_ => action(down));
                trigger.triggers.Add(entry);
            }
            Bind(EventTriggerType.PointerDown, true);
            Bind(EventTriggerType.PointerUp, false);
            Bind(EventTriggerType.PointerExit, false);
        }

        Image Disc(Transform parent, int size, Color color)
        {
            var image = Make<Image>(parent, "Control pad", 0, 0, size, size);
            image.sprite = rounded;
            image.color = color;
            return image;
        }

        void DrawInput()
        {
            overlayButton = Button("Overlay: " + visibility.Mode, -495, () =>
            {
                visibility.Mode = visibility.Mode == OverlayMode.Auto ? OverlayMode.Show :
                    visibility.Mode == OverlayMode.Show ? OverlayMode.Hide : OverlayMode.Auto;
                overlayButton.text = "Overlay: " + visibility.Mode;
            }, false, -157, 298).GetComponentInChildren<Text>();
            if (!input.Hands && input.SupportsHands)
                Button("Center Beam", -495, input.CenterPointer, false, 157, 298);
            else Label(panel, "STREAMING", 157, -495, 23, Sky, true, 298);
            inputStatus = Label(panel, input.Status, 0, -393, 30, Color.white, true);
            if (input.SupportsHands)
                Button(input.Hands ? "Beam pointer" : "Use hands", -293, () =>
                {
                    if (input.Switch()) Draw();
                    else
                    {
                        Debug.LogWarning("[AVTL] XREAL rejected the input source change.");
                        inputStatus.text = "Input switch unavailable";
                        inputStatus = null;
                    }
                }, false, 0, 298);
            else Button("Center Beam", -293, input.CenterPointer, false, 0, 298);

            var ring = Disc(panel, 444, Sky);
            var pad = Disc(ring.transform, 435, Slate);
            if (!input.Hands)
                Hold(pad, down =>
                {
                    ring.color = down ? Accent : Sky;
                    input?.Touch(down);
                });
#if AVTL_REPLAY
            else Hold(pad, down => input.PinchReplay = down);
            Debug.Log($"[AVTL REPLAY] controls {input.Hands} {Screen.width} {Screen.height} {address}");
#endif
            Label(pad.transform, input.Hands ? "Pinch to select" : "Tap to select", 0, -22, 38, Color.white, true, 420);
            Label(pad.transform, input.Hands ? "Thumb + index" : "Hold to drag", 0, 40, 26, Sky, false, 420);
            if (!input.Hands)
            {
                var height = Button(input.LowPointer ? "Low" : "Eye", 174, () =>
                {
                    input.LowPointer = !input.LowPointer;
                    Draw();
                }, false, 251, 110);
                height.rectTransform.sizeDelta = new Vector2(110, 78);
            }
            Button("Recenter View", 305, recenter, false, -157, 298);
            Button(muted ? "Unmute" : "Mute", 305, audio, false, 157, 298);
            string warp = Warp == WarpMode.Rotation ? "Rotation" : Warp == WarpMode.Focus ? "2 m" :
                Warp == WarpMode.Depth ? "Depth" : "Off";
            Button("Warp: " + warp, 433, () =>
            {
                Warp = Warp == WarpMode.Rotation ? WarpMode.Focus :
                    Warp == WarpMode.Focus ? WarpMode.Depth : Warp == WarpMode.Depth ? WarpMode.Off : WarpMode.Rotation;
                Debug.Log("[AVTL] Warp: " + Warp);
                Draw();
            }, false, -157, 298);
            Button("End stream", 433, end, false, 157, 298);
        }
#endif

        public void ShowHosts(List<DiscoveredPc> list, bool scanning)
        {
            searching = scanning;
            computers = PcCard.Group(list);
            if (!manual && !running && !privacy && menuAction == null && !details) Draw();
        }

        public void ShowMenu(string title, string code, PcMenuState options, string notice,
            bool remember, bool legacy, Action<int> action, bool retry = false)
        {
            manual = privacy = false;
            menuTitle = title;
            menuCode = code;
            menu = options;
            menuNotice = notice;
            rememberMode = remember;
            legacyMode = legacy;
            menuRetry = retry;
            menuAction = action;
            Draw();
        }

        public void HideMenu()
        {
            menuAction = null;
            menu = null;
            menuCode = null;
        }

        void DrawMenu()
        {
            Label(panel, menuCode == null ? "PC CONNECTION" : menuNotice == null ?
                "ALLOW THIS SESSION" : "PAIR FOR DIRECT", 0, -440, 25, Sky, true);
            Label(panel, menuTitle, 0, -358, menuTitle.Length > 22 ? 32 : 44, Ink, true);
            if (menuCode != null)
            {
                Label(panel, "Compare this code in ALVR Beam Streamer. Confirm on both screens.", 0, -194, 30, Muted, false, 594, 154);
                Label(panel, menuCode, 0, -48, 48, Sky, true);
                Label(panel, menuNotice ?? "Menu access only. This does not enable PC input.", 0, 76, 26, Muted, false, 604, 108);
                Button("Codes match", 225, () => menuAction(-1), true);
            }
            else if (menu != null)
            {
                Label(panel, menuNotice, 0, -235, 26, Muted, false, 606, 140);
                if (menu.Allows(PcMenuState.Resume))
                    Button(PcMenuState.ActionTitle(menu.active, true), -93, () => menuAction(PcMenuState.Resume), true);
                if (menu.Allows(PcMenuState.Direct) && menu.active != PcMenuState.Direct)
                    Button(PcMenuState.ActionTitle(PcMenuState.Direct, false), 22, () => menuAction(PcMenuState.Direct), menu.active == 0);
                if (menu.Allows(PcMenuState.Steam) && menu.active != PcMenuState.Steam)
                    Button("Start SteamVR", 137, () => menuAction(PcMenuState.Steam));
                if (!menu.busy)
                    Button("Remember choice: " + (rememberMode ? "On" : "Off"), 265, () => menuAction(-2));
            }
            else
            {
                Label(panel, menuNotice, 0, -90, 31, Muted, false, 608, 285);
                if (menuRetry) Button("Retry PC menu", 125, () => menuAction(-3), true);
                if (legacyMode) Button("Use current PC mode", 248, () => menuAction(-4));
            }
            Button(menu != null ? "Disconnect PC" : "Back to PCs", 408, () => menuAction(0));
        }

        public void UpdateConnection(string device, Tracking mode, bool active, bool streaming,
            bool silent, DiscoveredPc pc, string hostname, string current, string fault, Action fallback = null)
        {
            tracking.text = mode == Tracking.None ? "Connect glasses  /  Waiting for tracking" :
                device + (mode == Tracking.Position ? "  /  6DoF" : "  /  3DoF");
            bool changed = running != active || live != streaming || muted != silent || error != fault ||
                status != current || connectAnyway != fallback;
            connectAnyway = fallback;
            running = active;
            live = streaming;
            if (!live) glassesOnly = false;
            muted = silent;
            selected = pc;
            address = pc?.Address.ToString();
            client = hostname;
            status = current;
            error = fault;
            if (!changed) return;
            manual = false;
            privacy = false;
            Draw();
        }

        void Draw()
        {
            if (nativeHome && !live) return;
            input?.Release();
            PositionHeader(false);
            brand.color = live ? Color.white : Accent;
            tracking.color = Sky;
#if UNITY_EDITOR || AVTL_REPLAY || !UNITY_ANDROID
            inputStatus = null;
#endif
            foreach (Transform child in panel)
            {
                child.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(child.gameObject);
            }
            if (menuAction != null) { DrawMenu(); return; }
            if (privacy)
            {
                Label(panel, "About ALVR Beam", 0, -380, 52, Ink, true);
                Label(panel, "XREAL SDK processes tracking data. ALVR Beam sends head and hand poses to your PC. Paired input sends keyboard text, shortcuts and mouse events only while streaming in the foreground. Pause it in Settings. Use a trusted private network.\n\nEnable ALVR Beam - Win & Alt shortcuts in Accessibility for physical keyboards. This permits key filtering, not screen reading. Keys are not logged.\n\nXREAL Privacy Policy:\nwww.xreal.com/privacy-policy\n\nIndependent client powered by ALVR (MIT).", 0, 10, 27, Muted, false, 620, 636);
                Button("Back", 418, () => { privacy = false; Draw(); });
                return;
            }
            if (error != null)
            {
                Label(panel, "Unable to stream", 0, -340, 50, Ink, true);
                Label(panel, error, 0, -90, 29, Muted, false, 630, 350);
                if (selected != null) Button("Retry " + address, 190, () => connect(selected), true);
                if (connectAnyway != null) Button("Connect anyway", 324, connectAnyway);
                Button("Back to PCs", connectAnyway == null ? 324 : 458, end);
                return;
            }
            if (running)
            {
                if (live)
                {
                    if (!glassesOnly) DrawInput();
                }
                else
                {
                    Label(panel, status, 0, -370, status?.Length > 21 ? 42 : 52, Ink, true);
                    Label(panel, selected?.Name ?? address, 0, -260, 36, Muted);
                    if (client != null) Label(panel, client, 0, -90, 46, Accent, true);
                    Label(panel, client == null ? "Keep ALVR Beam Streamer open on the PC." :
                        "In ALVR Beam Streamer, match this ID and choose Trust & connect.", 0, 50, 29, Muted);
                    Button("Cancel", 310, end);
                }
                return;
            }
            if (manual)
            {
                Label(panel, "Enter PC address", 0, -380, 52, Ink, true);
                var field = Card("IPv4", 0, -205, 612, 108);
                var input = field.gameObject.AddComponent<InputField>();
                input.textComponent = Label(field.transform, "", 0, 0, 38, Ink, false, 560);
                // Android's decimal keyboard can reject the second and third IPv4 dots.
                input.keyboardType = TouchScreenKeyboardType.URL;
                input.characterLimit = 15;
                input.text = entered;
                input.onValueChanged.AddListener(value => entered = value);
                var hint = Label(panel, "Use your PC's Wi-Fi or VPN IPv4 address.", 0, -80, 28, Muted);
                Button("Connect", 60, () =>
                {
                    if (Discovery.TryAddress(entered, out var ip)) connect(new DiscoveredPc(ip, ip.ToString()));
                    else hint.text = "Enter a valid IPv4 address.";
                }, true);
                Button("Back", 190, () => { manual = false; Draw(); });
                return;
            }
            DrawComputers();
        }
    }
}
