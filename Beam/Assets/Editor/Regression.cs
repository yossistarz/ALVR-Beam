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

        static void CheckBeam()
        {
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
            panel.UpdateConnection("Test", Tracking.Position, true, true, false, "test", "test", "Streaming", null);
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
                Require(!controls.Pressed(1), "A Beam press survived phone backgrounding");
                panel.SetBackground(false);
                using var file = new StreamWriter("../Build/DeviceTests/rays.txt");
                foreach (bool low in new[] {false, true})
                foreach (var point in new[] {Vector2.zero, new Vector2(.23f, -.1f), new Vector2(-.21f, .14f),
                    new Vector2(.42f, .22f), new Vector2(-.42f, -.22f)})
                {
                    controls.LowPointer = low;
                    var direction = Quaternion.LookRotation(new Vector3(point.x, point.y, 1));
                    controls.ReplayPointer(basis * direction, start + 1);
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
            var panel = new PhonePanel(null,null,null,null,null,new OverlayState());
            panel.UpdateConnection("Test",Tracking.Rotation,false,false,false,"192.0.2.1",null,null,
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
            input.ReadPad(-1);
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
            var head = new HeadTranslation();
            var forward = Quaternion.identity;
            var right = Quaternion.Euler(0,90,0);
            var spin = Vector3.up;
            var point = new Vector3(.3f,1.5f,.2f);
            head.Sample(Tracking.Rotation,point,forward,0);
            head.Sample(Tracking.Rotation,point,right,0);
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
            Require(Vector3.Distance(head.Position,turn*.5f+Vector3.right*.1f) < .00001f &&
                head.Velocity(point,spin) == point,"6DoF must use only measured motion after rebasing");
            before = head.Position;
            head.Sample(Tracking.Rotation,Vector3.zero,right,50);
            head.Sample(Tracking.Rotation,Vector3.zero,right,0);
            head.Sample(Tracking.Rotation,Vector3.zero,forward,0);
            Require(Vector3.Distance(head.Position,before) < .00001f,"3DoF switch or disabling compensation jumped");
        }

        public static void Run()
        {
            Require(SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null, "GPU required (do not use -nographics)");
            Require(Marshal.SizeOf<StereoFrame>() == 88 && Marshal.OffsetOf<StereoFrame>("right").ToInt32() == 44,
                "ALVR stereo ABI mismatch");
            Directory.CreateDirectory("../Build/DeviceTests");
            CheckHeadPrediction();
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
                Debug.Log($"AVTL TEST: GPU passed 240 eye renders, {held} empty polls, all warp modes");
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
