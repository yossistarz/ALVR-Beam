using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;

namespace Avtl
{
    public static class Regression
    {
        static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException("AVTL regression: " + reason);
        }

        static void CheckWalkingPointers()
        {
            var input = new BeamInput((side,value) => {});
            var grip = Quaternion.Euler(31,56,17);
            var initial = new Pose(new Vector3(.2f,1.6f,-.6f),Quaternion.Euler(-7,16,0));
            var hand = new HandAim();
            var airAim = new BeamInput.AirAim();
            foreach (int hz in new[] {60,90,120})
            {
                airAim.Reset(grip);
                for (int i=1; i<=hz; i++)
                {
                    float wobble = .65f * Mathf.Sin(i * 8f * Mathf.PI * 2 / hz);
                    var stable = airAim.Stabilize(Quaternion.Euler(0,wobble,0)*grip,1f/hz);
                    Require(Quaternion.Angle(grip,stable) < .1f,"Direct ray moved under resting tremor");
                }
                var turn = Quaternion.Euler(0,12,0)*grip;
                var previousAim = grip;
                for (int i=0; i<hz*.15f; i++) previousAim = airAim.Stabilize(turn,1f/hz);
                Require(Quaternion.Angle(turn,previousAim) < .35f,"Direct stabilization resisted a deliberate turn");
            }
            airAim.Reset(grip);
            var previous = airAim.Sample(grip);
            float beamError = 0, airError = 0, handError = 0;
            for (int i=0; i<=210; i++)
            {
                var yaw = Quaternion.Euler(0,i,0);
                var head = new Pose(initial.position + new Vector3(.004f*i,.02f*Mathf.Sin(i*.16f),-.014f*i),
                    yaw*initial.rotation);
                var device = yaw*grip;
                input.ReplayPointer(device,i/90f,head);
                beamError = Mathf.Max(beamError,Vector3.Angle(input.BeamRay.forward,head.forward));
                int raySample = input.AirRay(device,head.rotation);
                Require(raySample == (1 << 30),"Air mouse must stay centered like the lowered Beam during a turn");
                var air = airAim.Sample(device);
                if (i>0) airError = Mathf.Max(airError,Vector2.Distance(
                    Vector2.Scale(air-previous,new Vector2(160,90)),Vector2.right));
                previous = air;
                var tip = new Pose(head.position+head.rotation*new Vector3(.18f,-.12f,.48f),head.rotation);
                hand.Sample(1,head.position,head.rotation,tip.position-tip.forward*.1f,
                    tip.position,tip,i>=15,i/90d);
                var ray = hand.Corrected(head.rotation);
                handError = Mathf.Max(handError,Vector3.Distance(ray.position+ray.forward*2,tip.position+tip.forward*2));
            }
            Debug.Log($"Walking replay: Beam {beamError:F3} deg, Air step {airError:F3} deg, hand {handError:F4} m");
            input.CenterPointer();
            input.LowPointer = false;
            Require(input.AirRay(grip,initial.rotation)==0,"Center Air Mouse must align to the current view");
            var offset = Quaternion.Euler(0,-12,0)*grip;
            input.ReplayPointer(offset,3,initial);
            int packed = input.AirRay(offset,initial.rotation);
            var decoded = Quaternion.Euler((packed<<17>>17)/64f,(packed<<2>>17)/64f,0)*Vector3.forward;
            Require(Vector3.Angle(initial.rotation*decoded,input.BeamRay.forward)<.05f,"Air and Beam aim diverged");
            Require(beamError < .1f && airError < .01f && handError < .005f,
                $"walking through 210 degrees: Beam heading error {beamError:F3} deg, Air step error {airError:F3} deg, hand drift {handError:F4} m");
        }

        static void CheckBeam()
        {
            CheckWalkingPointers();
            CheckStick();
            CheckManualConnection();
            var edges = new List<int>();
            var controls = new BeamInput((side, value) =>
            {
                Require(side == 1, "Beam pointer emitted a left trigger");
                edges.Add(value);
            });
            int viewResets = 0;
            var panel = new PhonePanel(null, null, null, () => viewResets++, null, new OverlayState());
            panel.SetInput(controls);
            panel.UpdateConnection("Test", Tracking.Position, true, true, false,
                new DiscoveredPc(System.Net.IPAddress.Loopback, "test"), "test", "Streaming", null);
            var canvas = GameObject.Find("Beam Pro");
            var events = GameObject.Find("Touch");
            try
            {
                var pad = canvas.GetComponentInChildren<EventTrigger>();
                Require(pad, "No tap target on the streaming panel");
                var pointer = new PointerEventData(events.GetComponent<EventSystem>());
                var basis = Quaternion.Euler(16, 10, -3);
                var headPose = new Pose(new Vector3(.2f,1.6f,-.4f),Quaternion.Euler(-15,48,5));
                controls.ReplayPointer(Quaternion.identity,0);
                controls.ReplayPointer(basis,0,headPose);
                Require(Quaternion.Angle(controls.BeamRay.rotation,headPose.rotation) > 10,"Expected off-center pointer");
                ExecuteEvents.Execute(GameObject.Find("Center Beam"),pointer,ExecuteEvents.pointerClickHandler);
                controls.ReplayPointer(basis,0,headPose);
                Require(viewResets == 0 && controls.BeamRay.position == headPose.position &&
                    Quaternion.Angle(controls.BeamRay.rotation,headPose.rotation) < .1f,
                    "Center Beam must align to the current head pose without resetting the view");
                ExecuteEvents.Execute(GameObject.Find("Recenter View"),pointer,ExecuteEvents.pointerClickHandler);
                Require(viewResets == 1,"Recenter View did not invoke the full reset");
                controls.CenterPointer();
                controls.ReplayPointer(basis, 0);
                ExecuteEvents.Execute(pad.gameObject, pointer, ExecuteEvents.pointerDownHandler);
                ExecuteEvents.Execute(pad.gameObject, pointer, ExecuteEvents.pointerUpHandler);
                float start = Time.realtimeSinceStartup;
                controls.ReplayPointer(basis, start + .025f);
                Require(edges.Count == 1 && edges[0] == 1, "Fast tap disappeared between two driver polls");
                controls.ReplayPointer(basis, start + .5f);
                Require(edges.Count == 2 && edges[1] == 0, "Tap did not release exactly once");
                controls.Touch(true);
                panel.SetBackground(true);
                Require(!controls.Pressed(1) && controls.DesktopMode && controls.RightAim == null,
                    "A Beam press or pointer survived phone backgrounding");
                panel.SetBackground(false);
                Require(!controls.DesktopMode && !controls.Pressed(1), "Expanding the phone did not restore idle Beam input");
                using var file = new StreamWriter("../Build/DeviceTests/rays.txt");
                foreach (bool low in new[] {false, true})
                foreach (var point in new[] {Vector2.zero, new Vector2(.23f, -.1f), new Vector2(-.21f, .14f),
                    new Vector2(.42f, .22f), new Vector2(-.42f, -.22f)})
                {
                    controls.LowPointer = low;
                    var direction = Quaternion.LookRotation(new Vector3(point.x, point.y, 1));
                    var heading = Quaternion.Euler(0,basis.eulerAngles.y,0);
                    controls.ReplayPointer(heading * direction * Quaternion.Inverse(heading) * basis, start + 1);
                    var grip = controls.RightAim[0];
                    var matrix = Matrix4x4.TRS(grip.position, grip.rotation, Vector3.one);
                    file.Write(FormattableString.Invariant($"1 {(low ? 1 : 0)} {point.x:R} {point.y:R}"));
                    for (int i = 0; i < 3; i++)
                        for (int j = 0; j < 4; j++)
                            file.Write(" " + matrix[i,j].ToString("R", CultureInfo.InvariantCulture));
                    file.WriteLine();
                }
                foreach (bool right in new[] {false, true})
                {
                    var head = new Vector3(.4f, 1.6f, -.6f);
                    for (int yaw = -180; yaw <= 180; yaw += 10)
                    {
                        var aim = basis * Quaternion.Euler(0, yaw, 0);
                        var pose = DevicePose.BeamPointer(aim, basis, head, right, false);
                        var grip = Eye.Mirror(pose.position + pose.rotation * Vector3.back * .11f);
                        // The installed Touch components fit inside a 20 cm sphere about the grip.
                        Require(Vector3.Dot(grip - head, basis * Vector3.forward) < -.20f,
                            $"Controller could enter the eye frustum at {yaw} degrees");
                        pose = DevicePose.BeamPointer(aim, basis, head, right, true);
                        grip = Eye.Mirror(pose.position + pose.rotation * Vector3.back * .11f);
                        var local = Quaternion.Inverse(basis) * (grip - head);
                        Require(local.y + .20f < -.25f * Mathf.Max(0, local.z + .20f),
                            $"Low controller could enter the eye frustum at {yaw} degrees");
                    }
                }
                Debug.Log("AVTL TEST: Beam UI quick-tap press/release and grip replay passed");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas);
                UnityEngine.Object.DestroyImmediate(events);
            }
        }

        static void CheckManualConnection()
        {
            bool chosen = false;
            DiscoveredPc connected = null;
            bool refreshed = false;
            var panel = new PhonePanel(() => refreshed = true,pc => connected = pc,null,null,null,new OverlayState());
            panel.UpdateConnection("Test",Tracking.Rotation,false,false,false,
                new DiscoveredPc(System.Net.IPAddress.Parse("192.0.2.1"),"test"),null,null,
                "No compatibility reply.",() => chosen = true);
            var canvas = GameObject.Find("Beam Pro");
            var events = GameObject.Find("Touch");
            try
            {
                var fallback = GameObject.Find("Connect anyway");
                Require(fallback && !chosen,"Missing or automatic compatibility bypass");
                ExecuteEvents.Execute(fallback,new PointerEventData(events.GetComponent<EventSystem>()),
                    ExecuteEvents.pointerClickHandler);
                Require(chosen,"Manual connection was not selectable");
                void Tap(string title)
                {
                    var button = GameObject.Find(title);
                    Require(button, "Missing button: " + title);
                    ExecuteEvents.Execute(button, new PointerEventData(events.GetComponent<EventSystem>()),
                        ExecuteEvents.pointerClickHandler);
                }
                void TapIcon(string name)
                {
                    var icon = GameObject.Find(name + " icon").GetComponent<UnityEngine.UI.RawImage>();
                    Require(icon.texture && !icon.raycastTarget &&
                        icon.rectTransform.rect.width == icon.rectTransform.rect.height,
                        name + " icon must stay square and let taps reach the button.");
                    ExecuteEvents.ExecuteHierarchy(icon.gameObject, new PointerEventData(events.GetComponent<EventSystem>()),
                        ExecuteEvents.pointerClickHandler);
                }
                string reply = Discovery.CatalogPrefix + Guid.NewGuid().ToString("N") + " " + new string('a',32) + " 0 Studio";
                var studio = Discovery.ParseHost(System.Net.IPAddress.Parse("192.0.2.2"),System.Text.Encoding.ASCII.GetBytes(reply));
                var secure = DiscoveredPc.NetworkPeer(new string('a',64),"Studio",true,false,"lan");
                panel.UpdateConnection("Test",Tracking.Rotation,false,false,false,null,null,null,null);
                panel.ShowHosts(new List<DiscoveredPc> { studio },false);
                Tap("Direct");
                var pairing = GameObject.Find("Pairing required on local network");
                Require(pairing && !pairing.GetComponent<UnityEngine.UI.Button>(),
                    "Missing local pairing guidance or enabled a connection without a Direct route.");
                TapIcon("Refresh");
                Require(refreshed,"Refresh icon did not rescan.");
                TapIcon("Add");
                Require(GameObject.Find("IPv4"),"Add icon did not open manual IP entry.");
                Tap("Back");
                TapIcon("Info");
                var instructions = Array.Find(canvas.GetComponentsInChildren<UnityEngine.UI.Text>(),
                    label => label.text.Contains("same local network") && label.text.Contains("Pair for Direct"));
                Require(instructions && instructions.preferredHeight <= instructions.rectTransform.rect.height,
                    "Direct first-time pairing instructions missing or clipped.");
                Tap("Back");
                panel.ShowHosts(new List<DiscoveredPc> { studio,
                    DiscoveredPc.NetworkPeer(secure.LinkId,"Studio",true,true,"") },false);
                Require(!GameObject.Find("Pairing required on local network") && GameObject.Find("Unavailable"),
                    "A paired PC with a missing route must not prompt for pairing again.");
                panel.ShowHosts(new List<DiscoveredPc> { studio,
                    DiscoveredPc.NetworkPeer(secure.LinkId,"Studio",false,false,"lan") },false);
                Require(GameObject.Find("Pair for Direct"),"Local pairing action missing.");
                panel.ShowHosts(new List<DiscoveredPc> { studio, secure,
                    DiscoveredPc.NetworkPeer(new string('b',64),"Offline",true,true,"") }, false);
                Require(GameObject.Find("Select Offline") && !GameObject.Find("Next PC"), "Computers list is missing");
                Tap("SteamVR");
                Tap("Start SteamVR");
                Require(connected.Address.Equals(studio.Address) && connected.LinkId == null &&
                    connected.RequestedMode == PcMenuState.Steam, "SteamVR selected the wrong route");
                Tap("Direct");
                Tap("Start Direct Connection");
                Require(connected.LinkId == secure.LinkId && connected.RequestedMode == PcMenuState.Direct,
                    "Direct did not use the paired route");
                var offline = GameObject.Find("Select Offline").transform.Find("Chevron icon");
                Require(offline && offline.localRotation == Quaternion.identity,"Collapsed PC needs a right chevron.");
                ExecuteEvents.ExecuteHierarchy(offline.gameObject, new PointerEventData(events.GetComponent<EventSystem>()),
                    ExecuteEvents.pointerClickHandler);
                Require(GameObject.Find("Select Offline").transform.Find("Chevron icon").localRotation ==
                    Quaternion.Euler(0,0,-90),"Expanded PC needs a down chevron.");
                Require(GameObject.Find("PC offline") && !GameObject.Find("Start Direct Connection"),
                    "Offline computer offered a connection");
                int choice = 0;
                var state = new PcMenuState { pc = "Test", app = "Windows AR Space", direct = true, steam = true };
                panel.ShowMenu(state.pc, null, state, "Choose what to stream", false, false, command => choice = command);
                Require(!GameObject.Find("Windows AR Space") && GameObject.Find("Start SteamVR") &&
                    choice == 0, "A producer name leaked into the PC menu or video started without selection.");
                Tap("Start Direct Connection");
                Require(choice == PcMenuState.Direct, "Direct selection was not delivered.");
                state.active = PcMenuState.Direct;
                panel.ShowMenu(state.pc, null, state, "", true, false, command => choice = command);
                Require(GameObject.Find("Resume Direct Connection") && GameObject.Find("Remember choice: On"),
                    "End stream must expose resume and the saved choice.");
                state.busy = true;
                panel.ShowMenu(state.pc, null, state, "Busy", true, false, command => choice = command);
                Require(!GameObject.Find("Resume Direct Connection") && !GameObject.Find("Start SteamVR") &&
                    GameObject.Find("Disconnect PC"), "Busy PC must not expose mode changes.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(canvas);
                UnityEngine.Object.DestroyImmediate(events);
            }
        }

        static void CheckStick()
        {
            var edges = new List<int>();
            var axes = new List<Vector3>();
            var input = new BeamInput((side,value) => edges.Add(value),
                (x,y,touch) => axes.Add(new Vector3(x,y,touch)));
            var turn = Quaternion.Euler(0,3,0);
            input.ReplayPointer(turn,0);
            input.ReplayPointer(turn,3.4f);
            Require(input.RightAim != null && edges.Count == 0 && axes.Count == 0,
                "Stationary Beam must stay tracked without generating button events");
            const long slide = 0x180017fffL;
            input.ReadPad(slide);
            input.ReplayPointer(turn,3.5f);
            input.ReplayPointer(turn,5);
            Require(input.RightAim != null && axes.Count == 1 && axes[0] == new Vector3(-1,1,1),
                "Stationary thumbstick repeated or lost signed axes");
            input.ReadPad(1L << 32);
            input.ReplayPointer(turn,5.1f);
            input.ReadPad(0);
            input.ReplayPointer(turn,5.2f);
            Require(axes.Count == 3 && axes[1] == Vector3.forward && axes[2] == Vector3.zero && edges.Count == 0,
                "Centered contact, touch release or trigger isolation failed");
            input.ReadPad(slide);
            input.ReplayPointer(turn,5.3f);
            input.Release();
            input.ReadPad(slide);
            input.ReplayPointer(turn,5.4f);
            Require(axes.Count == 5 && axes[4] == Vector3.zero,"Tracking loss resumed a stale stick");
            input.ReadPad(0);
            input.ReadPad(slide);
            input.ReplayPointer(turn,5.5f);
            input.ReadPad(-2);
            var center = Quaternion.Euler(0,179,0);
            var air = new BeamInput.AirAim();
            air.Reset(center);
            Require(Vector2.Distance(air.Sample(center),new Vector2(.5f,.5f)) < .001f &&
                Vector2.Distance(air.Sample(center * Quaternion.Euler(4.5f,8,0)),new Vector2(.55f,.55f)) < .001f &&
                air.Sample(center * Quaternion.Euler(50,85,0)).x > 1 &&
                air.Sample(center * Quaternion.Euler(-50,-85,0)).x < 0,
                "Air mouse failed neutral grip, yaw wrap or unbounded travel");
            input.Touch(true);
            input.Dashboard();
            input.Sample(Quaternion.identity,Vector3.zero,turn,Vector3.zero);
            Require(input.LeftAim == null && input.RightAim == null && edges.Count == 0 &&
                axes.Count == 7 && axes[6] == Vector3.zero,"PC mode leaked a Beam pose, stick or trigger");
            input.ReadPad(0);
            input.ReplayPointer(turn,6);
            input.Touch(true);
            float now = Time.realtimeSinceStartup;
            input.ReadPad(slide);
            input.ReplayPointer(turn,now+.1f);
            Require(input.Pressed(1) && axes[7] == new Vector3(-1,1,1),"Stick movement interrupted the trigger");
            input.ReadPad(1L << 32);
            input.ReplayPointer(turn,now+.2f);
            Require(input.Pressed(1) && axes[8] == Vector3.forward,"Centered stick interrupted the trigger");
            input.Touch(false);
            input.ReadPad(0);
            input.ReplayPointer(turn,now+.3f);
            Require(axes.Count == 10 && axes[9] == Vector3.zero && edges.Count == 2 &&
                edges[0] == 1 && edges[1] == 0,"Combined gesture must release both inputs exactly once");
        }

        static void CheckDesktopHands()
        {
            var edges = new List<int>();
            var input = new BeamInput((side,value) => edges.Add(2*side+value)) { ReplaySide = -1 };
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(input.Left != null && input.Right != null,"Both tracked hands should be available");
            input.PinchReplay = true;
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(input.Pressed(0) && input.Pressed(1),"Both pinches should be active");
            input.ReadPad(-1);
            input.Sample(Quaternion.identity,Vector3.zero,Quaternion.identity,Vector3.zero);
            Require(input.Left == null && input.Right == null && !input.Pressed(0) && !input.Pressed(1) && edges.Count == 4,
                "Desktop mode did not release hands");
            input.ReadPad(0);
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(input.Left == null && input.Right == null && edges.Count == 4,"Held pinch crossed desktop mode");
            input.PinchReplay = false;
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(input.Left != null && input.Right != null,"Open hands did not resume after desktop mode");
        }

        static void CheckHandAim(BeamInput input, int side, Vector3 head, Quaternion rotation)
        {
            var joints = side == 0 ? input.Left : input.Right;
            var ray = input.HandRay(side);
            float sign = side == 0 ? 1 : -1;
            var root = joints[0];
            // Reapply the server's XYZ hand offset in OpenVR coordinates.
            var q = root.rotation * Quaternion.AngleAxis(-45 * sign, Vector3.up) *
                Quaternion.AngleAxis(-90 * sign, Vector3.forward);
            var p = root.position + q * new Vector3(.04f * sign, -.02f, -.13f);
            Require(Vector3.Distance(ray.position, head + rotation * Vector3.forward * .49f) < .0001f &&
                Vector3.Distance(Eye.Mirror(p), ray.position) < .0001f &&
                Vector3.Dot(Eye.Mirror(q * Vector3.back), rotation * Vector3.forward) > .9999f &&
                Vector3.Dot(ray.rotation * Vector3.forward, rotation * Vector3.forward) > .9999f,
                $"Hand {side} SteamVR and local aim must follow the wrist and knuckles");
        }

        static void CheckCalibration()
        {
            var head = new Pose(new Vector3(.1f,1.6f,-.1f),Quaternion.Euler(5,27,0));
            var start = head.position + head.rotation * new Vector3(.1f,-.12f,.46f);
            var hand = new HandAim();
            var trial = new HandCalibration(1);
            trial.Observe(head,hand,0);
            var distances = new HashSet<int>();
            for (int i = 0; i < HandCalibration.Count; i++)
            {
                var target = trial.Target;
                distances.Add(Mathf.RoundToInt(Vector3.Dot(target - head.position,head.rotation * Vector3.forward)*10));
                var expected = HandAim.Angles(Quaternion.Inverse(head.rotation) * (target - start));
                // A consistent bias should be correctable; the closing twitch should not be fitted.
                for (int frame = 0; frame < 22; frame++)
                {
                    double now = i*.4 + frame*.016;
                    bool close = frame >= 18;
                    var native = new Pose(start,head.rotation *
                        Quaternion.Euler(-expected.y + 3,expected.x + 7 + (close ? 4 : 0),0));
                    hand.Sample(1,head.position,head.rotation,start - Vector3.forward*.09f,start,native,close,now);
                    trial.Observe(head,hand,now);
                    Require(trial.Step == (close ? i+1 : i), "A held pinch counted multiple targets");
                }
                Require(hand.Rays[0].PinchShift > 3, "Pre-pinch movement was not measured");
                if (trial.Done)
                {
                    Require(trial.Best == 0 && distances.Count == 3 &&
                        Vector2.Distance(trial.Offset(0),new Vector2(-7,3)) < .05f,
                        "Calibration failed to identify the consistent hand pointer bias");
                    hand.Select(HandMethod.Native,trial.Offset(0));
                    var adjusted = hand.Corrected(head.rotation);
                    Require(Vector3.Angle(adjusted.rotation * Vector3.forward,target - adjusted.position) < .1f,
                        "Calibration did not correct native aim in the recentered frame");
                }
            }
            hand.Sample(1,head.position,head.rotation,start - Vector3.forward*.09f,start,null,false,10);
            Require(hand.Active == HandMethod.Ergonomic, "Missing native aim must use the ergonomic ray");
            hand.Select(HandMethod.HeadAssisted,Vector2.zero);
            var axis = head.rotation * Vector3.forward;
            Require(Vector3.Angle(axis,hand.Corrected(head.rotation).rotation * Vector3.forward) <
                Vector3.Angle(axis,hand.Rays[1].Ray.rotation * Vector3.forward), "Head assist did not steer toward head direction");
            var history = new AimHistory();
            history.Step(Pose.identity,false,0);
            history.Step(new Pose(Vector3.zero,Quaternion.Euler(0,4,0)),true,.06);
            Require(Quaternion.Angle(history.Ray.rotation,Quaternion.identity) < .1f, "Pinch twitch changed selection");
            history.Step(new Pose(Vector3.right*.06f,Quaternion.Euler(0,15,0)),true,.08);
            Require(history.Ray.position.x > .05f,"Pinch stabilization blocked intentional drag");
        }

        static void CheckHands(Camera camera, Texture2D readback)
        {
            CheckDesktopHands();
            CheckCalibration();
            var edges = new List<int>();
            var input = new BeamInput((hand, state) => edges.Add(hand*2 + state));
            var overlay = new InputOverlay(camera.transform);
            camera.transform.position = Vector3.zero;
            camera.fieldOfView = 38;
            camera.nearClipPlane = .05f;
            input.ReplayPointer(Quaternion.identity, 0);
            overlay.Update(input, Vector3.zero, Quaternion.identity);
            camera.Render();
            RenderTexture.active = camera.targetTexture;
            readback.ReadPixels(new Rect(0, 0, readback.width, readback.height), 0, 0, false);
            int dot = 0;
            for (int y = 0; y < readback.height; y++)
                for (int x = 0; x < readback.width; x++)
                {
                    if (readback.GetPixel(x, y).b < .1f) continue;
                    Require(Mathf.Abs(x - readback.width/2) <= 3 && Mathf.Abs(y - readback.height/2) <= 3,
                        "Beam pointer drew a line outside its dot");
                    dot++;
                }
            Require(dot > 0, "Beam cursor is missing");
            input.Touch(true);
            overlay.Update(input, Vector3.zero, Quaternion.identity, showTargets:false);
            Require(!camera.GetComponentInChildren<MeshRenderer>().enabled && input.RightAim != null && input.Pressed(1),
                "Hidden Beam target must not reappear on click or disable the trigger");
            overlay.Update(input, Vector3.zero, Quaternion.identity, showTargets:true);
            Require(camera.GetComponentInChildren<MeshRenderer>().enabled, "Restoring Beam target failed");
            input.Release();
            overlay.Hide();
            Require(!camera.GetComponentInChildren<MeshRenderer>().enabled && input.RightAim != null,
                "Hiding local cues must not stop the controller");
            foreach (int side in new[] {0, 1})
            {
                edges.Clear();
                input.ReplaySide = side;
                input.ReplayTracked = true;
                input.PinchReplay = false;
                input.ReplayHands(Vector3.zero, Quaternion.identity);
                Require(input.LeftAim == null && input.RightAim == null, "Hands created a Touch controller");
                var joints = side == 0 ? input.Left : input.Right;
                Require(joints.Length == 26 && Vector3.Distance(joints[1].position, Vector3.back * .40f) < .0001f,
                    "Incorrect OpenXR wrist position");
                CheckHandAim(input, side, Vector3.zero, Quaternion.identity);
                overlay.Update(input, Vector3.zero, Quaternion.identity);
                camera.Render();
                RenderTexture.active = camera.targetTexture;
                readback.ReadPixels(new Rect(0, 0, readback.width, readback.height), 0, 0, false);
                int outline = 0, cursor = 0, fill = 0;
                for (int y = 0; y < readback.height; y++)
                    for (int x = 0; x < readback.width; x++)
                    {
                        var color = readback.GetPixel(x, y);
                        bool atTarget = Mathf.Abs(x-readback.width/2) <= 3 && Mathf.Abs(y-readback.height/2) <= 3;
                        if (atTarget && color.r > .6f) cursor++;
                        if (!atTarget && color.b > .05f) outline++;
                        if (!atTarget && color.b > .6f) fill++;
                    }
                Require(cursor > 0 && outline > 5 && outline < readback.width*readback.height*.05f && fill < 15,
                    $"Hand {side} cursor={cursor} outline={outline} opaque={fill}");
                var openPinch = input.PinchPoint(side);
                input.PinchReplay = true;
                input.ReplayHands(Vector3.zero, Quaternion.identity);
                Require(input.Pressed(side) && Vector3.Distance(input.PinchPoint(side), openPinch) > .03f,
                    "Asymmetric fingertip motion must close the pinch");
                overlay.Update(input, Vector3.zero, Quaternion.identity, showTargets:false);
                var mesh = camera.GetComponentInChildren<MeshFilter>().sharedMesh;
                Require(camera.GetComponentInChildren<MeshRenderer>().enabled && mesh.vertexCount > 0 &&
                    Array.TrueForAll(mesh.colors32, color => color.a < 255),
                    "Hidden targets must preserve the hand without the pinch dot");
                overlay.Update(input, Vector3.zero, Quaternion.identity, showTargets:true);
                Require(Array.Exists(mesh.colors32, color => color.a == 255) && input.Pressed(side),
                    "Restoring the target must not interrupt a pinch");
                CheckHandAim(input, side, Vector3.zero, Quaternion.identity);
                var head = new Vector3(.1f, 1.6f, -.1f);
                var orientation = Quaternion.Euler(18, -31, 8);
                input.ReplayHands(head, orientation);
                CheckHandAim(input, side, head, orientation);
                input.ReplayHands(Vector3.zero, Quaternion.identity);
                input.ReplayTracked = false;
                input.ReplayHands(Vector3.zero, Quaternion.identity);
                Require(edges.Count == 2 && edges[0] == side*2+1 && edges[1] == side*2,
                    "Pinch must select once and release on loss");
                overlay.Update(input, Vector3.zero, Quaternion.identity);
                Require(!camera.GetComponentInChildren<MeshRenderer>().enabled, "Lost hand left a ghost");
                input.PinchReplay = false;
                input.ReplayTracked = true;
                var reacquired = Quaternion.Euler(0, 1, 0);
                input.ReplayHands(Vector3.zero, reacquired);
                CheckHandAim(input, side, Vector3.zero, reacquired);
                Require(edges.Count == 2, "Reacquiring an open hand triggered a selection");
            }
            edges.Clear();
            Require(input.Calibrate(1), "Could not start calibration with tracked hands");
            input.PinchReplay = true;
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(input.Left == null && input.Right == null && edges.Count == 0,
                "Calibration forwarded a hand skeleton or trigger to the PC");
            input.Calibration.Observe(Pose.identity,new HandAim(),0);
            overlay.Update(input,Vector3.zero,Quaternion.identity,false);
            Require(camera.GetComponentInChildren<MeshRenderer>().enabled,"Calibration target hidden by target visibility");
            input.EndCalibration();
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(input.Right == null && edges.Count == 0, "Calibration exit leaked a held pinch");
            input.PinchReplay = false;
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(input.Right != null && edges.Count == 0,"Open hand did not restore tracking");
            overlay.Dispose();
            Debug.Log("AVTL TEST: Two hand replays, independent pinch, loss, outline and cursor passed");
        }

        static void CheckWaitingFollow()
        {
            foreach (int hz in new[] { 60,72,90,120 })
            {
                var follow = new WaitingFollow();
                var start = Quaternion.Euler(0,179,0);
                var end = start * Quaternion.Euler(0,11,0);
                follow.Step(start,0);
                foreach (var delta in new[] {Quaternion.Euler(10,10,0),Quaternion.Euler(-10,-10,0)})
                    Require(Quaternion.Angle(follow.Step(start*delta,0.01),start)<.05f,"Diagonal motion broke the spatial lock");
                float remaining = 11;
                Quaternion locked = start;
                for (int i=1; i<=hz; i++)
                {
                    var next = follow.Step(end,.01+(double)i/hz);
                    float error = Quaternion.Angle(next,end);
                    Require(error<=remaining+.05f,"Waiting message overshot or wrapped the long way");
                    if (i==1) Require(error>9 && error<11,"Waiting message snapped or did not follow");
                    if (i==hz/2) {
                        Require(error<=1.55f,"Waiting message did not settle");
                        locked=next;
                    }
                    if (i>hz/2) Require(Quaternion.Angle(next,locked)<.05f,"Waiting message drifted after re-locking");
                    remaining=error;
                }
                Require(Quaternion.Angle(follow.Step(locked*Quaternion.Euler(-11,0,0),1.01+1d/hz),locked)>.1f,
                    "Pitch must independently start following");
                var turn = Quaternion.Euler(35,120,0);
                Require(Quaternion.Angle(follow.Step(turn,1.01+2d/hz),turn)>10f,"Fast turn snapped the waiting message");
                Require(Quaternion.Angle(follow.Step(start,2),start)<.1f,"Tracking recovery retained old pose");
                follow.Reset();
                Require(Quaternion.Angle(follow.Step(end,2.01),end)<.1f,"Recenter retained old pose");
            }
        }

        static void CheckWarmInput()
        {
            var events = new List<int>();
            var input = new BeamInput((side,pressed)=>events.Add(pressed));
            input.ReplayPointer(Quaternion.identity,0);
            input.Touch(true);
            Require(input.Switch() && input.Hands && input.RightAim==null &&
                events.Count==2 && events[1]==0,"Switch to hands did not release Beam");
            input.PinchReplay=true;
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(!input.Pressed(1) && input.Right==null,"Pre-existing pinch activated on switch");
            input.PinchReplay=false;
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            input.PinchReplay=true;
            input.ReplayHands(Vector3.zero,Quaternion.identity);
            Require(input.Pressed(1) && input.Right!=null && input.RightAim==null,"Fresh pinch not routed");
            Require(input.Switch() && !input.Hands && !input.Pressed(1) && input.Right==null,
                "Switch to Beam retained a pinched hand");
            input.ReplayPointer(Quaternion.identity,1);
            Require(input.RightAim!=null && input.Right==null,"Controller did not resume after hands");
        }

        static void CheckHeadPrediction()
        {
            foreach (int hz in new[] { 60, 72, 90 })
            {
                var predictor = new HeadPrediction();
                float dt = 1f / hz, distance = 0, yaw = 0;
                double now = 0;
                Vector3 linear = default, spin = default;
                void Sample(float speed, float turn, float horizon = .07f, bool stopped = false)
                {
                    now += dt;
                    if (!stopped)
                    {
                        distance += speed * dt;
                        yaw += turn * dt * Mathf.Rad2Deg;
                    }
                    linear = Vector3.forward * speed;
                    spin = Vector3.up * turn;
                    predictor.Adjust(now,horizon,Vector3.forward * distance,Quaternion.Euler(0,yaw,0),
                        ref linear,ref spin);
                }

                for (int i = 0; i < 8; i++) Sample(.5f,1);
                Require(linear == .5f * Vector3.forward && spin == Vector3.up,
                    "Steady motion lost its ALVR lead");
                // Brake at 5 m/s². Compare the projected stop against v²/(2a).
                Sample(.25f + 5 * dt,1);
                Sample(.25f,1);
                float stop = .25f * .25f / 10;
                Require(Mathf.Abs(linear.z * .07f - stop) < .002f && spin == Vector3.up,
                    "Linear braking overshot the stop or reduced a steady turn");
                Sample(-.25f,1);
                Require(linear == Vector3.zero && spin == Vector3.up,
                    "A reversal must immediately cancel only the reversing lead");
                for (int i = 0; i < 6; i++) Sample(-.25f,1);
                Sample(-.25f,.4f);
                Require(linear == Vector3.back * .25f && spin.y >= 0 && spin.y < .15f,
                    "Angular braking affected translation or kept a full turn of lead");
                Sample(-.25f,-.4f);
                Require(spin == Vector3.zero, "A turn reversal was extrapolated");
                Sample(-.25f,-.4f,stopped:true);
                Require(linear == Vector3.zero && spin == Vector3.zero,
                    "A stationary pose inherited residual sensor velocity");
                for (int i = 0; i < 6; i++) Sample(.5f,1);
                Sample(0,0);
                Require(linear == Vector3.zero && spin == Vector3.zero, "Stopped motion retained a lead");
                Sample(.5f,1,0);
                Require(linear == Vector3.zero && spin == Vector3.zero, "Disabled prediction gained a lead");
                now += .2;
                Sample(.5f,1);
                Require(linear == Vector3.zero && spin == Vector3.zero, "Stale timing affected a recovered pose");
                predictor.Reset();
                Sample(.5f,1);
                Require(linear == Vector3.zero && spin == Vector3.zero, "Recenter inherited prediction history");

                predictor.Select(HeadPredictionMode.Off);
                Sample(.5f,1);
                Require(linear == Vector3.zero && spin == Vector3.zero, "Off still predicted motion");
                predictor.Select(HeadPredictionMode.Original);
                Sample(.5f,1);
                Sample(-.5f,-1);
                Require(linear == .5f * Vector3.back && spin == Vector3.down,
                    "Original mode must pass ALVR the unmodified velocities");

                int previous = 101;
                foreach (var strength in new[]{HeadPredictionMode.Gentle,HeadPredictionMode.Balanced,HeadPredictionMode.Strong})
                {
                    predictor.Select(strength);
                    for (int i = 0; i < 6; i++) Sample(.5f,1);
                    Sample(.5f - 4 * dt,1);
                    Require(predictor.PositionPercent > 0 && predictor.PositionPercent < previous &&
                        predictor.RotationPercent == 100, "Braking strength did not independently change position lead");
                    previous = predictor.PositionPercent;
                }

                void PoseOnly(bool positional = true, float sensorTurn = 0)
                {
                    now += dt;
                    linear = Vector3.zero;
                    spin = Vector3.up * sensorTurn;
                    predictor.Adjust(now,.07f,Vector3.forward * distance,Quaternion.Euler(0,yaw,0),
                        ref linear,ref spin,positional);
                }
                predictor.Reset();
                PoseOnly();
                distance += .5f * dt;
                PoseOnly();
                Require(linear == Vector3.zero, "A single position change created a lead");
                for (int i = 0; i < 6; i++)
                {
                    distance += .5f * dt;
                    yaw += dt * Mathf.Rad2Deg;
                    PoseOnly();
                }
                Require(predictor.EstimateFlags == 3 && Mathf.Abs(linear.z * .07f - .015f) < .0001f &&
                    Mathf.Abs(spin.y * .07f - .03f) < .0001f, "Auto did not cap pose-only lead at 30 ms");
                distance -= .5f * dt;
                PoseOnly();
                Require(linear == Vector3.zero && spin == Vector3.zero && predictor.EstimateFlags == 0,
                    "Pose-only prediction coasted through a reversal or stop");
                predictor.SetLimit(15);
                for (int i = 0; i < 8; i++)
                {
                    distance += .5f * dt;
                    yaw += dt * Mathf.Rad2Deg;
                    PoseOnly(sensorTurn:1);
                }
                Require(predictor.EstimateFlags == 2 && Mathf.Abs(linear.z * .07f - .0075f) < .0001f &&
                    Mathf.Abs(spin.y * .07f - .015f) < .0001f, "Mixed pose and sensor lead ignored the limit");
                predictor.Reset();
                for (int i = 0; i < 6; i++)
                {
                    distance += .5f * dt;
                    yaw += dt * Mathf.Rad2Deg;
                    PoseOnly(false);
                }
                Require(predictor.EstimateFlags == 1 && linear == Vector3.zero && spin.y > 0,
                    "3DoF should estimate only angular velocity");
                predictor.Select(HeadPredictionMode.Original);
                for (int i = 0; i < 5; i++)
                {
                    distance += .5f * dt;
                    yaw += dt * Mathf.Rad2Deg;
                    PoseOnly();
                }
                Require(linear == Vector3.zero && spin == Vector3.zero, "Original synthesized missing velocities");
            }
        }

        static void CheckNeckCompensation()
        {
            string key = "avtl.test."+Guid.NewGuid().ToString("N");
            try
            {
                Require(BeamClient.SavedNeckStrength(key)==4 && PhonePanel.SavedWarp(WarpMode.Depth,key)==WarpMode.Depth &&
                    PhonePanel.SavedWarp(WarpMode.Rotation,key)==WarpMode.Rotation,"Fresh display preferences");
                PlayerPrefs.SetInt(key,0);
                Require(BeamClient.SavedNeckStrength(key)==0 && PhonePanel.SavedWarp(WarpMode.Depth,key)==WarpMode.Rotation,
                    "Saved zero-valued choices were overwritten on upgrade");
                PlayerPrefs.SetInt(key,2);
                Require(BeamClient.SavedNeckStrength(key)==2 && PhonePanel.SavedWarp(WarpMode.Depth,key)==WarpMode.Off,
                    "Existing display preferences changed on upgrade");
            }
            finally { PlayerPrefs.DeleteKey(key); }
            var head = new HeadTranslation();
            var forward = Quaternion.identity;
            var right = Quaternion.Euler(0,90,0);
            var spin = Vector3.up;
            var point = new Vector3(.3f,1.5f,.2f);
            head.Sample(Tracking.Rotation,point,forward,0);
            head.Sample(Tracking.Rotation,point,right,0);
            Require(head.EffectiveWarp(WarpMode.XrealPlane) == WarpMode.Rotation,
                "XREAL plane requested without position tracking");
            Require(head.Position == Vector3.zero && head.Velocity(point,spin) == Vector3.zero &&
                head.EffectiveWarp(WarpMode.Focus) == WarpMode.Rotation,"Off must keep 3DoF rotation-only");
            head.Sample(Tracking.Rotation,point,forward,100);
            head.Sample(Tracking.Rotation,point,right,100);
            var turn = new Vector3(.08f,0,-.08f);
            Require(Vector3.Distance(head.Position,turn) < .00001f &&
                Vector3.Distance(head.Velocity(point,spin),Vector3.back*.08f) < .00001f &&
                (head.Anchor+head.Position).sqrMagnitude < 1e-10f,
                "Neck rotation must move the head and input origin together with tangential velocity");
            Require(head.EffectiveWarp(WarpMode.Focus) == WarpMode.Focus &&
                head.EffectiveWarp(WarpMode.Rotation) == WarpMode.Rotation &&
                head.EffectiveWarp(WarpMode.Off) == WarpMode.Off,"Neck model overrode stabilization choice");
            head.Sample(Tracking.Rotation,point,forward,100);
            Require(head.Position.sqrMagnitude < 1e-10f,"Returning to neutral left positional drift");
            head.Sample(Tracking.Rotation,point,Quaternion.Euler(30,0,0),100);
            Require(head.Position.y < 0 && head.Position.z > 0,"Looking down should move eyes down and forward");
            var before = head.Position;
            head.Sample(Tracking.Rotation,point,Quaternion.Euler(30,0,0),50);
            Require(Vector3.Distance(head.Position,before) < .00001f,"Changing neck strength jumped");
            head.Reset(true);
            head.Sample(Tracking.Rotation,point,forward,50);
            head.Sample(Tracking.Rotation,point,right,50);
            Require(Vector3.Distance(head.Position,turn*.5f) < .00001f,"Half-strength radius or recenter failed");
            head.Reset(false);
            head.Sample(Tracking.Rotation,point,forward,50);
            Require(Vector3.Distance(head.Position,turn*.5f) < .00001f,"Tracking recovery jumped");
            head.Sample(Tracking.Position,point,forward,100);
            head.Sample(Tracking.Position,point+Vector3.right*.1f,right,100);
            Require(head.EffectiveWarp(WarpMode.XrealPlane) == WarpMode.XrealPlane,
                "XREAL plane was not restored after 6DoF recovery");
            Require(Vector3.Distance(head.Position,turn*.5f+Vector3.right*.1f) < .00001f &&
                head.Velocity(point,spin) == point,"6DoF must use only measured motion after rebasing");
            before = head.Position;
            head.Sample(Tracking.Rotation,Vector3.zero,right,50);
            head.Sample(Tracking.Rotation,Vector3.zero,right,0);
            head.Sample(Tracking.Rotation,Vector3.zero,forward,0);
            Require(Vector3.Distance(head.Position,before) < .00001f,"3DoF switch or disabling compensation jumped");
        }

        static void CheckDepthEdges(Camera camera, RenderTexture target, Texture2D readback, Texture2D video,
            Texture2D grid, Material mat, Eye left, Eye right, Vector4 projection, ForwardDepth forward = null)
        {
            // One bright stroke just inside each side of a panel at 1 m.
            // The previous UV must not show a second copy as the panel moves.
            var pixels = new Color32[256*72];
            for (int i = 0; i < pixels.Length; i++)
            {
                int x = i % 128;
                pixels[i] = new Color(x == 34 || x == 35 ? 1 : 0, x == 92 || x == 93 ? 1 : 0,0);
            }
            video.SetPixels32(pixels);
            video.Apply(false);
            int eyeWidth = grid.width / 2;
            var codes = new byte[grid.width * grid.height];
            int missing = 0, ghosts = 0;
            foreach (byte rear in new byte[] { 0, 32 })
            {
                for (int i = 0; i < codes.Length; i++)
                    codes[i] = i%eyeWidth >= eyeWidth/4 && i%eyeWidth < eyeWidth*3/4 ? (byte)64 : rear;
                grid.LoadRawTextureData(codes);
                grid.Apply(false);
                mat.SetVector("_DepthLimits",new Vector4(1,1,0,0));
                foreach (float shift in new[] { -.06f, -.025f, 0, .025f, .06f })
                {
                    left.Bind(mat,0,left,projection,Quaternion.identity,Vector3.right*shift,WarpMode.Depth);
                    right.Bind(mat,1,right,projection,Quaternion.identity,Vector3.right*shift,WarpMode.Depth);
                    forward?.Project(mat,grid,new StereoFrame { left=left, right=right },new[] { left,right },
                        new[] { projection,projection },Quaternion.identity,Vector3.right*shift);
                    for (int eye = 0; eye < 2; eye++)
                    {
                        camera.transform.position = eye == 0 ? left.position : right.position;
                        camera.Render();
                        RenderTexture.active = target;
                        readback.ReadPixels(new Rect(0,0,128,72),0,0,false);
                        for (int channel = 0; channel < 2; channel++)
                        {
                            float expected = 64 + (channel == 0 ? -29 : 29)*1.1f - 160*shift;
                            float peak = 0, trail = 0;
                            int tailX = -1;
                            for (int x = 0; x < 128; x++)
                            {
                                float value = readback.GetPixel(x,36)[channel];
                                if (Mathf.Abs(x+.5f-expected) < 2) peak = Mathf.Max(peak,value);
                                else if (value > trail) { trail = value; tailX = x; }
                            }
                            if (peak < .7f)
                            {
                                Debug.Log($"Depth miss: {eyeWidth}, rear {rear}, shift {shift}, eye {eye}, ch{channel}, peak {peak}");
                                missing++;
                            }
                            if (trail > .15f)
                            {
                                if (eye == 0) Debug.Log($"Depth trail: {rear}, {shift}, ch{channel}, expected {expected}, x={tailX} v={trail}");
                                ghosts++;
                            }
                        }
                    }
                }
            }
            Require(missing == 0 && ghosts == 0, $"Depth edges: {missing} missing, {ghosts} duplicate strokes");
        }

        static void CheckForward(Camera camera, RenderTexture target, Texture2D readback, Texture2D video,
            Texture2D grid, Material mat, Eye left, Eye right, Vector4 projection)
        {
            using var forward = new ForwardDepth();
            Require(forward.Supported,"Forward projection compute kernels unavailable");
            var eyes = new[] { left,right };
            var projections = new[] { projection,projection };
            var source = new StereoFrame { left=left, right=right };
            var pixels = new Color32[256*72];
            mat.EnableKeyword("AVTL_FORWARD");
            foreach (int width in new[] { 1920,960,480 })
            {
                if (width*2 != grid.width)
                    Require(grid.Reinitialize(width*2,width*1088/1920),"Forward grid resize failed");
                CheckDepthEdges(camera,target,readback,video,grid,mat,left,right,projection,forward);
                for (int i=0;i<pixels.Length;i++)
                    pixels[i] = new Color(i%128 >= 64 ? 1 : 0,i%128 < 64 ? 1 : 0,i%256 >= 128 ? 1 : 0);
                video.SetPixels32(pixels);
                video.Apply(false);
                var codes = new byte[grid.width*grid.height];
                for (int i=0;i<codes.Length;i++) codes[i] = (byte)(i%width >= width/2 ? 64 : 32);
                grid.LoadRawTextureData(codes);
                grid.Apply(false);
                var shift = Vector3.right*.1f;
                for (int eye=0;eye<2;eye++)
                    eyes[eye].Bind(mat,eye,eyes[eye],projection,Quaternion.identity,shift,WarpMode.Depth);
                forward.Project(mat,grid,source,eyes,projections,Quaternion.identity,shift);
                for (int eye=0;eye<2;eye++)
                {
                    camera.transform.position = eyes[eye].position;
                    camera.Render();
                    RenderTexture.active = target;
                    readback.ReadPixels(new Rect(0,0,128,72),0,0,false);
                    // At x=52 the 1 m and 2 m panels overlap after translation.
                    var front = readback.GetPixel(52,36);
                    Require(front.r > .9f && front.g < .1f && Mathf.Abs(front.b-eye) < .1f &&
                        readback.GetPixel(41,36).g > .9f,$"Forward occlusion, eye {eye}, width {width}");
                }
            }
            // Project an isolated patch from above the centre while translating and turning.
            for (int i=0;i<pixels.Length;i++) pixels[i] = Color.white;
            video.SetPixels32(pixels);
            video.Apply(false);
            var patch = new byte[grid.width*grid.height];
            for (int i=0;i<patch.Length;i++)
                if (Mathf.Abs(i%(grid.width/2)+.5f-grid.width/4f) < 12 &&
                    Mathf.Abs(i/grid.width+.5f-grid.height/4f) < 9) patch[i] = 64;
            grid.LoadRawTextureData(patch);
            grid.Apply(false);
            var head = Quaternion.Euler(-2,6,3);
            var center = new Vector3(.045f,.018f,.035f);
            for (int eye=0;eye<2;eye++)
                eyes[eye].Bind(mat,eye,eyes[eye],projection,head,center,WarpMode.Depth);
            forward.Project(mat,grid,source,eyes,projections,head,center);
            for (int eye=0;eye<2;eye++)
            {
                camera.transform.position = eyes[eye].position;
                camera.Render();
                RenderTexture.active = target;
                readback.ReadPixels(new Rect(0,0,128,72),0,0,false);
                var origin = Eye.Mirror(eyes[eye].position);
                var world = origin + new Vector3(0,projection.z*.55f,1);
                var local = Quaternion.Inverse(head)*(world-center) - origin;
                int x = Mathf.FloorToInt(64 + 160*local.x/local.z);
                int y = Mathf.FloorToInt(36 + 160*local.y/local.z);
                if (SystemInfo.graphicsUVStartsAtTop) y = 71-y;
                Require(readback.GetPixel(x,y).maxColorComponent > .7f &&
                    readback.GetPixel(64,36).maxColorComponent < .1f,$"Forward 6DoF eye {eye} expected {x},{y}");
            }
            // A previous frame's surface must not survive a completely empty depth map.
            grid.LoadRawTextureData(new byte[grid.width*grid.height]);
            grid.Apply(false);
            forward.Project(mat,grid,source,eyes,projections,Quaternion.identity,Vector3.right*.1f);
            camera.Render();
            RenderTexture.active = target;
            readback.ReadPixels(new Rect(0,0,128,72),0,0,false);
            Require(readback.GetPixel(52,36).maxColorComponent < .01f,"Forward retained stale coverage");
            mat.DisableKeyword("AVTL_FORWARD");
            Debug.Log("Forward: stereo edges, nearest surface and stale coverage passed at 100%, 50%, 25%");
        }

        static void CheckDepthHD(Camera camera, RenderTexture target, Texture2D readback, Texture2D video,
            Texture2D grid, Material mat, Eye left, Eye right, Vector4 projection)
        {
            // A synthetic 2 m background would occlude this 3 m window's trailing edge.
            var pixels = new Color32[256*72];
            var codes = new byte[grid.width*grid.height];
            for (int i=0;i<pixels.Length;i++)
                pixels[i] = i%128 < 64 ? Color.white : Color.black;
            for (int i=0;i<codes.Length;i++)
                if (i%(grid.width/2) < grid.width/4) codes[i] = 21;
            video.SetPixels32(pixels);
            video.Apply(false);
            grid.LoadRawTextureData(codes);
            grid.Apply(false);
            mat.SetVector("_DepthLimits",new Vector4(21/64f,21/64f,0,0));
            var shift = Vector3.right*.16f;
            left.Bind(mat,0,left,projection,Quaternion.identity,shift,WarpMode.Depth);
            right.Bind(mat,1,right,projection,Quaternion.identity,shift,WarpMode.Depth);
            for (int eye=0;eye<2;eye++)
            {
                camera.transform.position = eye == 0 ? left.position : right.position;
                camera.Render();
                RenderTexture.active = target;
                readback.ReadPixels(new Rect(0,0,128,72),0,0,false);
                Require(readback.GetPixel(53,36).r > .9f && readback.GetPixel(58,36).r < .1f,
                    $"DepthHD eye {eye}: missing depth occluded or duplicated the far window edge");
            }
        }

        static void CheckDepthContinuity(Camera camera, Material mat, Eye left, Eye right, Vector4 projection,
            int gridWidth,int gridHeight)
        {
            // A tilted continuous surface becomes steps after inverse depth is
            // quantized. Render source X as a ramp to detect cracks or folds.
            const int width = 1920, height = 108;
            var target = new RenderTexture(width,height,16,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
            var read = new Texture2D(width,1,TextureFormat.RGBAFloat,false,true);
            var ramp = new Texture2D(2*width,1,TextureFormat.RGBAFloat,false,true);
            var grid = new Texture2D(2*gridWidth,gridHeight,TextureFormat.R8,false,true) {filterMode = FilterMode.Point};
            var previous = camera.targetTexture;
            var original = mat.mainTexture;
            try
            {
                var colours = new Color[2*width];
                var codes = new byte[2*gridWidth*gridHeight];
                for (int i=0;i<colours.Length;i++)
                    colours[i] = new Color((i%width+.5f)/width,1,0,1);
                for (int i=0;i<codes.Length;i++)
                    codes[i] = (byte)Mathf.RoundToInt(40 + 28*(i%gridWidth+.5f)/gridWidth);
                ramp.SetPixels(colours);
                ramp.Apply(false);
                grid.LoadRawTextureData(codes);
                grid.Apply(false);
                mat.mainTexture = ramp;
                mat.SetTexture("_BeamDepth",grid);
                mat.SetVector("_DepthLimits",new Vector4(68/64f,68/64f,0,0));
                camera.targetTexture = target;
                int holes = 0, folds = 0;
                float largest = 0;
                foreach (float shift in new[]{-.12f,-.08f,.08f,.12f})
                {
                    left.Bind(mat,0,left,projection,Quaternion.identity,Vector3.right*shift,WarpMode.Depth);
                    right.Bind(mat,1,right,projection,Quaternion.identity,Vector3.right*shift,WarpMode.Depth);
                    for (int eye=0;eye<2;eye++)
                    {
                        camera.transform.position = eye == 0 ? left.position : right.position;
                        camera.Render();
                        RenderTexture.active = target;
                        read.ReadPixels(new Rect(0,54,width,1),0,0,false);
                        var samples = read.GetRawTextureData<Color>();
                        for (int x=320;x<width-320;x++)
                        {
                            if (samples[x].g < .99f) { holes++; continue; }
                            if (samples[x-1].g < .99f) continue;
                            float step = (samples[x].r-samples[x-1].r)*width;
                            if (step < -.01f) folds++;
                            largest = Mathf.Max(largest,step);
                        }
                    }
                }
                Debug.Log($"Depth ramp {gridWidth}x{gridHeight}: {holes} holes, {folds} folds, largest step {largest:F2} px");
                Require(holes==0 && folds==0 && largest<1.8f,"Fast translation split a continuous surface");
            }
            finally
            {
                camera.targetTexture = previous;
                RenderTexture.active = null;
                mat.mainTexture = original;
                mat.SetTexture("_BeamDepth",null);
                foreach (var item in new UnityEngine.Object[]{target,read,ramp,grid})
                    UnityEngine.Object.DestroyImmediate(item);
            }
        }

        public static void Run()
        {
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "GPU required (do not use -nographics)");
            Require(Marshal.SizeOf<StereoFrame>() == 88 && Marshal.OffsetOf<StereoFrame>("right").ToInt32() == 44,
                "ALVR stereo ABI mismatch");
            Directory.CreateDirectory("../Build/DeviceTests");
            CheckHeadPrediction();
            CheckWaitingFollow();
            CheckWarmInput();
            CheckNeckCompensation();
            CheckBeam();
            var scene = EditorSceneManager.NewPreviewScene();
            var camera = new GameObject("Measurement camera").AddComponent<Camera>();
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(camera.gameObject, scene);
            camera.scene = scene;
            camera.enabled = false;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.allowHDR = false;
            var target = new RenderTexture(128, 72, 16, RenderTextureFormat.ARGB32);
            camera.targetTexture = target;
            var readback = new Texture2D(128, 72, TextureFormat.RGB24, false);
            var test = new Texture2D(256, 72, TextureFormat.RGBA32, false);
            var shader = Resources.Load<Shader>("Stereo");
            Require(shader && shader.isSupported, "Stereo shader unavailable");
            var mat = new Material(shader) { mainTexture = test };
            var screen = new GameObject("Stereo surface", typeof(MeshFilter), typeof(MeshRenderer));
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(screen, scene);
            var mesh = new Mesh
            {
                vertices = new[] {new Vector3(-1, -1, 1), new Vector3(3, -1, 1), new Vector3(-1, 3, 1)},
                triangles = new[] {0, 1, 2}
            };
            screen.GetComponent<MeshFilter>().sharedMesh = mesh;
            screen.GetComponent<MeshRenderer>().sharedMaterial = mat;
            try
            {
                var pixels = new Color32[256 * 72];
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = i % 256 < 128 ? new Color32(20, 92, 215, 255) : new Color32(215, 92, 20, 255);
                test.SetPixels32(pixels);
                test.Apply();
                var projection = new Vector4(-.4f, .4f, .225f, -.225f);
                var left = new Eye {rotation = Quaternion.identity, position = Vector3.left * .032f};
                var right = new Eye {rotation = Quaternion.identity, position = Vector3.right * .032f};
                for (int i = 0; i < 4; i++) left.angles[i] = right.angles[i] = Mathf.Atan(projection[i]*1.1f);
                var poll = new FramePoll();
                int lateReads = 0;
                int Late(IntPtr _, out StereoFrame result)
                {
                    lateReads++;
                    result = new StereoFrame { left = left, right = right };
                    return 23;
                }
                int Empty(IntPtr _, out StereoFrame result) { result = default; return 0; }
                poll.Begin(1,FrameTiming.Retry,IntPtr.Zero,Empty);
                Require(poll.BeforeRender(1,IntPtr.Zero,Late) == 23 && poll.Current.left.position == left.position,
                    "Frame decoded between Update and render was lost");
                poll.BeforeRender(1,IntPtr.Zero,Late);
                poll.Begin(2,FrameTiming.Retry,IntPtr.Zero,Late);
                poll.BeforeRender(2,IntPtr.Zero,Late);
                poll.Begin(3,FrameTiming.Retry,IntPtr.Zero,Empty);
                poll.BeforeRender(4,IntPtr.Zero,Late);
                poll.Begin(5,FrameTiming.Retry,IntPtr.Zero,Empty);
                poll.BeforeRender(5,IntPtr.Zero,Empty);
                Require(lateReads == 2 && poll.LateChecks == 2 && poll.LateFrames == 1 &&
                    poll.Current.right.position == right.position, "Duplicate ticket or lost metadata on late poll");
                int newest = 24, reads = 0;
                int Latest(IntPtr _, out StereoFrame result)
                {
                    reads++;
                    result = new StereoFrame { left = left, right = right };
                    result.left.position.z = result.right.position.z = newest;
                    return newest;
                }
                Require(poll.Begin(6,FrameTiming.Latest,IntPtr.Zero,Latest) == 0 && reads == 0,
                    "First motion latched the stale image in Update");
                newest = 25;
                Require(poll.BeforeRender(6,IntPtr.Zero,Latest) == 25 && poll.Current.left.position.z == 25 &&
                    poll.Current.right.position.z == 25 && poll.BeforeRender(6,IntPtr.Zero,Latest) == 0 && reads == 1,
                    "First motion must submit only the newest stereo pair");
                poll.Begin(7,FrameTiming.Latest,IntPtr.Zero,Latest);
                Require(poll.BeforeRender(7,IntPtr.Zero,Empty) == 0 && poll.Current.right.position.z == 25,
                    "Busy renderer must preserve the previous image");
                poll.Begin(8,FrameTiming.Normal,IntPtr.Zero,Empty);
                Require(poll.BeforeRender(8,IntPtr.Zero,Latest) == 25 && reads == 2 &&
                    poll.BeforeRender(8,IntPtr.Zero,Latest) == 0, "Idle stream missed a late frame or submitted twice");
                poll.Begin(9,FrameTiming.Normal,IntPtr.Zero,Latest);
                Require(poll.BeforeRender(9,IntPtr.Zero,Latest) == 0 && reads == 3,
                    "Idle stream replaced an already scheduled frame");
                Require(poll.Begin(10,FrameTiming.Paced,IntPtr.Zero,Late) == 0 && lateReads == 2,
                    "Paced mode consumed a frame before the XR callback");
                Require(poll.BeforeRender(10,IntPtr.Zero,Latest) == 23 && lateReads == 3 && reads == 3 &&
                    poll.BeforeRender(10,IntPtr.Zero,Latest) == 0 && poll.Current.left.position == left.position,
                    "Paced render skipped the bounded reader or submitted twice");
                poll.Begin(11,FrameTiming.Paced,IntPtr.Zero,Empty);
                Require(poll.BeforeRender(11,IntPtr.Zero,Latest) == 0 && poll.Current.right.position == right.position,
                    "Paced underrun replaced stereo metadata");
                poll.Begin(12,FrameTiming.Paced,IntPtr.Zero,Late);
                Require(poll.BeforeRender(13,IntPtr.Zero,Latest) == 0 && lateReads == 3,
                    "Paced render used a stale schedule");
                poll.Begin(14,FrameTiming.Latest,IntPtr.Zero,Late);
                Require(poll.BeforeRender(14,IntPtr.Zero,Latest) == 25 && reads == 4 && lateReads == 3,
                    "Pacing defeated the Fast response override");
                Require(poll.Begin(15,FrameTiming.Normal,IntPtr.Zero,Late) == 23 &&
                    poll.BeforeRender(15,IntPtr.Zero,Latest) == 0, "Disabling pacing did not restore early acquisition");
                var shown = new StereoFrame();
                int held = 0;
                for (int frame = 0; frame < 120; frame++)
                {
                    var mode = (WarpMode)(frame / 40);
                    int Decode(IntPtr _, out StereoFrame result)
                    {
                        result = default;
                        if (frame % 5 != 0) return 0;
                        result = new StereoFrame { left = left, right = right };
                        return frame + 1;
                    }

                    if (shown.Acquire(IntPtr.Zero, Decode) == 0) held++;
                    var rotation = Quaternion.Euler(Mathf.Sin(frame * .1f), Mathf.Cos(frame * .2f), 0);
                    var center = new Vector3(.02f, .01f, .015f);
                    shown.left.Bind(mat, 0, left, projection, rotation, center, mode);
                    shown.right.Bind(mat, 1, right, projection, rotation, center, mode);
                    for (int eye = 0; eye < 2; eye++)
                    {
                        camera.transform.position = eye == 0 ? left.position : right.position;
                        camera.Render();
                        RenderTexture.active = target;
                        readback.ReadPixels(new Rect(0, 0, 128, 72), 0, 0, false);
                        // ReadPixels populates the CPU buffer directly. Check a grid, not just a central pixel.
                        for (int y = 8; y < 72; y += 14)
                            for (int x = 8; x < 128; x += 16)
                            {
                                var pixel = readback.GetPixel(x, y);
                                Require((eye == 0 ? pixel.b - pixel.r : pixel.r - pixel.b) > .4f,
                                    $"{mode}, frame {frame}, eye {eye}, blank/wrong pixel at ({x},{y}): {pixel}");
                            }
                    }
                }
                var grid = new Texture2D(1920,544,TextureFormat.R8,false,true) { filterMode = FilterMode.Point };
                try
                {
                    var codes = new byte[grid.width * grid.height];
                    for (int y=0;y<grid.height;y++)
                        for (int x=0;x<grid.width;x++)
                            // One 2 m quadrant is unmeasured: it must use the
                            // local fallback, not borrow from the opposite eye.
                            codes[y*grid.width+x] = (byte)((x < grid.width/2) == (y < grid.height/2)
                                ? 64 : x < grid.width/2 ? 32 : 0);
                    grid.LoadRawTextureData(codes);
                    grid.Apply(false);
                    mat.SetTexture("_BeamDepth",grid);
                    mat.SetVector("_DepthLimits",new Vector4(1,1,0,0));
                    for (int i=0;i<pixels.Length;i++)
                        pixels[i] = new Color(i%128 == 63 || i%128 == 64 ? 1 : 0,i/256 >= 36 ? 1 : 0,0);
                    test.SetPixels32(pixels);
                    test.Apply();
                    foreach (float forward in new[] { -.15f, 0, .15f })
                    {
                        var delta = new Vector3(.08f,0,forward);
                        left.Bind(mat,0,left,projection,Quaternion.identity,delta,WarpMode.Depth);
                        right.Bind(mat,1,right,projection,Quaternion.identity,delta,WarpMode.Depth);
                        for (int eye=0;eye<2;eye++)
                        {
                            camera.transform.position = eye == 0 ? left.position : right.position;
                            camera.Render();
                            RenderTexture.active = target;
                            readback.ReadPixels(new Rect(0,0,128,72),0,0,false);
                            foreach (int row in new[] { 16, 55 })
                            {
                                // The clip-space triangle bypasses Unity's render-target Y flip.
                                bool upperSource = readback.GetPixel(64,row).g > .5f;
                                float z = (eye == 0) == upperSource ? 1 : 2;
                                float expected = 64 - 160 * delta.x / (z - forward);
                                float mass = 0, sum = 0;
                                for (int x=0;x<128;x++)
                                {
                                    float value = readback.GetPixel(x,row).r;
                                    sum += (x+.5f)*value;
                                    mass += value;
                                }
                                Require(mass > .5f && Mathf.Abs(sum/mass-expected) < .7f,
                                    $"Depth eye {eye} row {row}: expected {expected}, got {sum/mass}");
                            }
                        }
                    }
                    CheckDepthEdges(camera,target,readback,test,grid,mat,left,right,projection);
                    foreach (var size in new[] { new Vector2Int(768,218),new Vector2Int(1422,403),new Vector2Int(3840,1088) })
                    {
                        Require(grid.Reinitialize(size.x,size.y), "Depth resize failed");
                        mat.SetTexture("_BeamDepth",grid);
                        CheckDepthEdges(camera,target,readback,test,grid,mat,left,right,projection);
                    }
                    mat.EnableKeyword("AVTL_DEPTH_HD");
                    CheckDepthEdges(camera,target,readback,test,grid,mat,left,right,projection);
                    CheckDepthHD(camera,target,readback,test,grid,mat,left,right,projection);
                    mat.DisableKeyword("AVTL_DEPTH_HD");
                    Debug.Log("DepthHD: stereo near and far window edges passed");
                    CheckForward(camera,target,readback,test,grid,mat,left,right,projection);
                }
                finally { UnityEngine.Object.DestroyImmediate(grid); }
                CheckDepthContinuity(camera,mat,left,right,projection,384,218);
                CheckDepthContinuity(camera,mat,left,right,projection,1920,1088);
                Debug.Log($"AVTL TEST: GPU passed 433 eye renders, {held} empty polls, all warp modes");
                screen.SetActive(false);
                var handTarget = new RenderTexture(512, 288, 16, RenderTextureFormat.ARGB32);
                var handPixels = new Texture2D(512, 288, TextureFormat.RGB24, false);
                try
                {
                    camera.targetTexture = handTarget;
                    CheckHands(camera, handPixels);
                }
                finally
                {
                    RenderTexture.active = null;
                    camera.targetTexture = null;
                    UnityEngine.Object.DestroyImmediate(handTarget);
                    UnityEngine.Object.DestroyImmediate(handPixels);
                }
            }
            finally
            {
                RenderTexture.active = null;
                EditorSceneManager.ClosePreviewScene(scene);
                foreach (var item in new UnityEngine.Object[] {target, readback, test, mat, mesh})
                    UnityEngine.Object.DestroyImmediate(item);
            }
        }
    }
}
