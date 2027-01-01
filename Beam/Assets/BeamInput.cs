using System.Runtime.InteropServices;
using System.Collections.Generic;
using Unity.XR.XREAL;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace Avtl
{
    [StructLayout(LayoutKind.Sequential)]
    public struct DevicePose
    {
        public Quaternion rotation;
        public Vector3 position;

        public DevicePose(Quaternion orientation, Vector3 point)
        {
            rotation = Eye.Mirror(orientation);
            position = Eye.Mirror(point);
        }

        // ALVR's Quest2Touch profile takes a grip pose, while XREAL supplies an aim pose.
        // Undo the OpenVR render model's "tip" transform and ALVR's 11 cm forward offset.
        public static DevicePose FromAim(Quaternion rotation, Vector3 point, bool right)
        {
            var grip = rotation * Quaternion.AngleAxis(-Mathf.Atan2(.6073758f, .7944147f) * Mathf.Rad2Deg, Vector3.right);
            var tipOffset = new Vector3(right ? -.016694f : .016694f, -.02522f, .11f - .024687f);
            return new DevicePose(grip, point - grip * tipOffset);
        }

        public static DevicePose BeamPointer(Quaternion aim, Quaternion headRotation, Vector3 head, bool right, bool low)
        {
            if (low)
            {
                // A ray through the eyes splits into two near-field lines in stereo.
                // Converge the lower ray on the same two-metre plane as the local dot.
                var start = headRotation * new Vector3(right ? .12f : -.12f, -.36f, .16f);
                var direction = aim * Vector3.forward;
                float depth = Mathf.Max(.5f, Vector3.Dot(direction, headRotation * Vector3.forward));
                var target = direction * (2f / depth);
                return FromAim(Quaternion.LookRotation(target - start, headRotation * Vector3.up), head + start, right);
            }
            // SteamVR renders the Touch mesh at the grip. Slide the tip backwards
            // on its own ray so the same line hits every panel, without covering either eye.
            var forward = headRotation * Vector3.forward;
            var offset = aim * Vector3.back * .28f;
            // Keep the grip behind the viewer even when the Beam points away from the display.
            offset -= forward * Mathf.Max(0, Vector3.Dot(offset, forward) + .25f);
            return FromAim(aim, head + offset, right);
        }

        public static DevicePose HandTracker(Pose ray, bool right)
        {
            // ALVR 20.14.1 uses joint 0 as the tracker root, then applies its mirrored
            // hand offset in OpenVR space. Wrist and fingers remain global samples.
            float sign = right ? -1 : 1;
            var offset = Quaternion.AngleAxis(-45 * sign, Vector3.up) *
                Quaternion.AngleAxis(-90 * sign, Vector3.forward);
            var root = new DevicePose(ray.rotation, ray.position);
            root.position -= root.rotation * new Vector3(sign * .04f, -.02f, -.13f);
            root.rotation *= Quaternion.Inverse(offset);
            return root;
        }
    }

    public sealed partial class BeamInput
    {
        [DllImport("avtl")] static extern void avtl_trigger(int hand, int pressed);
        [DllImport("avtl")] static extern void avtl_dashboard(int pressed);
        [DllImport("avtl")] static extern void avtl_stick(float x, float y, int touched);
        readonly DevicePose[] leftAim = new DevicePose[1], rightAim = new DevicePose[1];
        readonly Vector3[] pinch = new Vector3[2];
        readonly Pose[] handRays = new Pose[2];
        readonly HandAim[] aim = { new HandAim(), new HandAim() };
        readonly bool[] waitForOpen = new bool[2];
        readonly InputDevice[] handDevices = new InputDevice[2];
        readonly List<InputDevice> candidates = new List<InputDevice>();
        readonly float[] nextLookup = new float[2];
        static readonly InputFeatureUsage<Vector3> PointerPosition = new InputFeatureUsage<Vector3>("pointerPosition");
        static readonly InputFeatureUsage<Quaternion> PointerRotation = new InputFeatureUsage<Quaternion>("pointerRotation");
        readonly Pose[] rawJoints = new Pose[26];
        readonly DevicePose[] left = new DevicePose[26], right = new DevicePose[26];
        readonly bool[] pressed = new bool[2];
        readonly Trigger touch = new Trigger();
        readonly System.Action<int, int> sendTrigger = avtl_trigger;
        readonly System.Action<float,float,int> sendStick = avtl_stick;
        readonly XRHandSubsystem hands;
        readonly bool combinedInput;
        public bool DesktopMode { get; private set; }
        public bool Hands { get; private set; }
        public bool LowPointer { get; set; } = true;
        public bool SupportsHands { get; }
        public DevicePose[] LeftAim { get; private set; }
        public DevicePose[] RightAim { get; private set; }
        public Pose BeamRay { get; private set; }
        public DevicePose[] Left { get; private set; }
        public DevicePose[] Right { get; private set; }
        public string Status { get; private set; }
        Quaternion pointerYaw, pointerGrip;
        bool waitForStickRelease;
        long stick, sentStick;
        bool centerPointer = true;
        bool menu;
        float menuStart = -1;
        bool MenuPending => menuStart >= 0;
        public bool Pressed(int side) => pressed[side];
        public Vector3 PinchPoint(int side) => pinch[side];
        public Pose HandRay(int side) => handRays[side];
        public HandCalibration Calibration { get; private set; }
        public HandMethod Method(int side) => aim[side].Method;
        public float DotDepth { get; set; } = 2;

        public void SelectAim(int side, HandMethod method, Vector2 offset)
        {
            aim[side].Select(method,offset);
        }

        public bool Calibrate(int side)
        {
            if (DesktopMode || !SupportsHands || (!Hands && !Switch())) return false;
            Release();
            Calibration = new HandCalibration(side);
            return true;
        }

        public void EndCalibration()
        {
            if (Calibration == null) return;
            Calibration = null;
            Release();
            // The last calibration pinch must never become a SteamVR click.
            waitForOpen[0] = waitForOpen[1] = true;
        }

        void ResetRays()
        {
            aim[0].Clear();
            aim[1].Clear();
            Calibration?.Lost();
        }

        public void CenterPointer()
        {
            centerPointer = true;
            ResetRays();
        }

        public BeamInput()
        {
            hands = XREALUtility.GetLoadedSubsystem<XRHandSubsystem>();
            SupportsHands = hands != null && XREALPlugin.IsHandTrackingSupported();
            var source = XREALPlugin.GetInputSource();
            Hands = source == InputSource.Hands;
#if !AVTL_REPLAY
            // Initialize before ALVR connects, not while rendering a live frame.
            combinedInput = SupportsHands && (source == InputSource.ControllerAndHands ||
                XREALPlugin.SetInputSource(InputSource.ControllerAndHands));
#endif
            Debug.Log($"[AVTL] Input: {source}, XR Hands available: {SupportsHands}, combined: {combinedInput}");
        }

        public bool Switch()
        {
            if (!Hands && !SupportsHands) return false;
            EndCalibration();
            Release();
            var target = Hands ? InputSource.Controller : InputSource.Hands;
#if !AVTL_REPLAY
            if (!combinedInput && !XREALPlugin.SetInputSource(target)) return false;
#endif
            Hands = !Hands;
            if (Hands) waitForOpen[0] = waitForOpen[1] = true;
            CenterPointer();
            LeftAim = RightAim = Left = Right = null;
            Debug.Log($"[AVTL] Input switched to {target}");
            return true;
        }

        public void Release()
        {
            ResetRays();
            waitForStickRelease |= stick != 0;
            stick = 0;
            SendStick(0);
            touch.Sample(false, 0);
            if (menu) avtl_dashboard(0);
            menu = false;
            menuStart = -1;
            Trigger(0, false);
            Trigger(1, false);
        }

        public void Dashboard()
        {
            if (!DesktopMode && Calibration == null && !MenuPending) menuStart = Time.realtimeSinceStartup;
        }

        public void AfterTracking()
        {
            if (!MenuPending) return;
            float elapsed = Time.realtimeSinceStartup - menuStart;
            if (!menu && elapsed >= .20f && elapsed < .48f)
            {
                avtl_dashboard(1);
                menu = true;
            }
            else if (menu && elapsed >= .48f)
            {
                avtl_dashboard(0);
                menu = false;
            }
            if (elapsed >= .75f) menuStart = -1;
        }

        public void Touch(bool down)
        {
            if (Hands || DesktopMode) return;
            Trigger(1, touch.Update(down, RightAim != null, Time.realtimeSinceStartup));
        }

        public void ReadPad(long state)
        {
            // Negative means the phone is controlling the PC, not a VR device.
            if (DesktopMode != (state < 0))
            {
                EndCalibration();
                Release();
                LeftAim = RightAim = Left = Right = null;
                DesktopMode = state < 0;
                if (Hands) waitForOpen[0] = waitForOpen[1] = true;
            }
            if (state <= 0 || Hands) waitForStickRelease = false;
            stick = Hands || DesktopMode || waitForStickRelease ? 0 : state;
        }

        void SendStick(long state)
        {
            if (sentStick == state) return;
            sentStick = state;
            sendStick(unchecked((short)(state >> 16)) / 32767f,
                unchecked((short)state) / 32767f,state == 0 ? 0 : 1);
        }

        void Trigger(int hand, bool down)
        {
            if (pressed[hand] == down) return;
            pressed[hand] = down;
            sendTrigger(hand, down ? 1 : 0);
        }

        public Quaternion BeamOrientation(Quaternion direction, Quaternion headRotation)
        {
            if (centerPointer)
            {
                // Align heading about gravity, and correct grip tilt on the device
                // side. A combined world-space tilt would tip the axis of every turn.
                pointerYaw = Heading(headRotation) * Quaternion.Inverse(Heading(direction));
                pointerGrip = Quaternion.Inverse(pointerYaw * direction) * headRotation;
                centerPointer = false;
            }
            return pointerYaw * direction * pointerGrip;
        }

        void Point(Quaternion direction, Quaternion headRotation, Vector3 head, float now)
        {
            if (DesktopMode) return;
            var aim = BeamOrientation(direction,headRotation);
            BeamRay = new Pose(head, aim);
            rightAim[0] = DevicePose.BeamPointer(aim, headRotation, head, true, LowPointer);
            RightAim = rightAim;
            SendStick(stick);
            Trigger(1, touch.Sample(true, now));
        }

        public int AirRay(Quaternion direction, Quaternion headRotation)
        {
            var local = Quaternion.Inverse(headRotation) * BeamOrientation(direction,headRotation);
            var angles = HandAim.Angles(local * Vector3.forward);
            return (LowPointer ? 1 << 30 : 0) | ((Mathf.RoundToInt(angles.x*64) & 0x7fff) << 15)
                | (Mathf.RoundToInt(-angles.y*64) & 0x7fff);
        }

        public void Sample(Quaternion origin, Vector3 anchor, Quaternion headRotation, Vector3 head)
        {
            if (DesktopMode)
            {
                Status = "PC input  /  VR controls paused";
                return;
            }
            string status;
            if (Hands)
            {
                // In ALVR a simultaneous device motion selects a Touch controller
                // instead of the SteamVR Input 2.0 hand tracker.
                LeftAim = RightAim = null;
#if AVTL_REPLAY
                ReplayHands(head, headRotation);
#else
                Left = ReadHand(0, hands.leftHand, origin, anchor, head, headRotation);
                Right = ReadHand(1, hands.rightHand, origin, anchor, head, headRotation);
#endif
                if (Calibration != null)
                {
                    Calibration.Observe(new Pose(head,headRotation),aim[Calibration.Side],Time.unscaledTimeAsDouble);
                    status = Calibration.Message;
                }
                else if ((Left != null && aim[0].Active != aim[0].Method) ||
                         (Right != null && aim[1].Active != aim[1].Method))
                    status = "XREAL aim unavailable · Ergonomic fallback";
                else status = Left != null ? Right != null ? "Both hands tracked" : "Left hand tracked" :
                    Right != null ? "Right hand tracked" : "Show hands to the glasses";
            }
            else
            {
                LeftAim = null;
                if (TryBeamRotation(out var direction))
                {
                    Point(direction, headRotation, head, Time.realtimeSinceStartup);
                    status = "Beam pointer  /  Right controller";
                }
                else
                {
                    RightAim = null;
                    Release();
                    status = "Waiting for Beam pointer";
                }
            }
            // SteamVR's Touch profile binds system to the left controller only.
            // Keep it valid through both events, even when pointing with the Beam.
            if (MenuPending && LeftAim == null && Left == null)
            {
                leftAim[0] = DevicePose.BeamPointer(headRotation, headRotation, head, false, LowPointer);
                LeftAim = leftAim;
            }
            if (Status != status) Debug.Log("[AVTL] " + status);
            Status = status;
        }

        public static bool TryBeamRotation(out Quaternion direction)
        {
            direction = Quaternion.identity;
            var controller = XREALVirtualController.Singleton;
            if (controller == null || !controller.Controller.isValid ||
                !controller.Controller.TryGetFeatureValue(CommonUsages.deviceRotation, out var rotation) ||
                !(Mathf.Abs(Quaternion.Dot(rotation,rotation) - 1) < .05f)) return false;
            direction = rotation.normalized;
            return true;
        }

        static Quaternion Heading(Quaternion rotation)
        {
            var forward = Vector3.ProjectOnPlane(rotation * Vector3.forward,Vector3.up);
            if (forward.sqrMagnitude < .0001f) forward = Vector3.Cross(rotation * Vector3.right,Vector3.up);
            return Quaternion.LookRotation(forward);
        }

        public sealed class AirAim
        {
            Quaternion yawBase, grip, filtered, steady;
            float previousYaw, totalYaw, recentMotion;

            public void Reset(Quaternion current)
            {
                filtered = steady = current;
                var heading = Heading(current);
                yawBase = Quaternion.Inverse(heading);
                grip = Quaternion.Inverse(current) * heading;
                previousYaw = totalYaw = recentMotion = 0;
            }

            public Quaternion Stabilize(Quaternion current, float seconds)
            {
                // Smooth the device, not the view-relative ray: turning the head
                // must not move a stationary pointer with it.
                var gap = Quaternion.Angle(filtered,current);
                recentMotion = Mathf.Max(Mathf.InverseLerp(.75f,2.5f,gap),recentMotion - seconds * 8);
                float tau = Mathf.Lerp(.13f,.009f,Mathf.SmoothStep(0,1,recentMotion));
                filtered = Quaternion.Slerp(filtered,current,1-Mathf.Exp(-seconds/tau));
                float travel = Quaternion.Angle(steady,filtered);
                // A quiet grip stays parked. As movement becomes deliberate,
                // shrink the dead zone so the cursor catches up with the aim.
                float jitter = Mathf.Lerp(.24f,.035f,Mathf.Max(recentMotion,Mathf.InverseLerp(.24f,1.1f,travel)));
                if (travel > jitter)
                    steady = Quaternion.Slerp(steady,filtered,1-jitter/travel);
                return steady;
            }

            public Vector2 Sample(Quaternion current)
            {
                var angles = HandAim.Angles(yawBase * current * grip * Vector3.forward);
                totalYaw += Mathf.DeltaAngle(previousYaw,angles.x);
                previousYaw = angles.x;
                // Relative movement is unbounded. Only Desktop clamps at its
                // screen edges, after filtering and any regrip offset.
                return new Vector2(.5f + totalYaw/160, .5f - angles.y/90);
            }
        }

        Pose? NativeAim(int side, Quaternion origin, Vector3 anchor)
        {
            if (!handDevices[side].isValid && Time.unscaledTime >= nextLookup[side])
            {
                nextLookup[side] = Time.unscaledTime + 1;
                InputDevices.GetDevicesWithCharacteristics(side == 0 ?
                    InputDeviceCharacteristics.Left : InputDeviceCharacteristics.Right,candidates);
                foreach (var device in candidates)
                    if (device.name.StartsWith("XREAL Hand Tracking",System.StringComparison.Ordinal))
                    {
                        handDevices[side] = device;
                        break;
                    }
            }
            var source = handDevices[side];
            if (!source.isValid || (source.TryGetFeatureValue(CommonUsages.isTracked,out bool tracked) && !tracked) ||
                !source.TryGetFeatureValue(PointerPosition,out var p) ||
                !source.TryGetFeatureValue(PointerRotation,out var q) ||
                !(Mathf.Abs(Quaternion.Dot(q,q)-1) < .05f)) return null;
            var wrist = rawJoints[XRHandJointID.Wrist.ToIndex()].position;
            if (!(p.sqrMagnitude > .0001f && (p - wrist).sqrMagnitude < .35f * .35f)) return null;
            return new Pose(origin * p - anchor,origin * q.normalized);
        }

        DevicePose[] ReadHand(int side, XRHand hand, Quaternion origin, Vector3 anchor, Vector3 head, Quaternion headRotation)
        {
            bool valid = hand.isTracked;
            for (int i = 0; valid && i < rawJoints.Length; i++)
                valid = hand.GetJoint(XRHandJointIDUtility.FromIndex(i)).TryGetPose(out rawJoints[i]);
            return MapHand(side, valid ? rawJoints : null, origin, anchor, head, headRotation,
                valid ? NativeAim(side,origin,anchor) : null);
        }

        DevicePose[] MapHand(int side, Pose[] samples, Quaternion origin, Vector3 anchor, Vector3 head,
            Quaternion headRotation, Pose? native)
        {
            if (samples == null)
            {
                aim[side].Clear();
                Trigger(side, false);
                return null;
            }
            var root = samples[XRHandJointID.Wrist.ToIndex()];
            var thumb = samples[XRHandJointID.ThumbTip.ToIndex()].position;
            var index = samples[XRHandJointID.IndexTip.ToIndex()].position;
            float gap = Vector3.Distance(thumb,index);
            bool pinched = TrackingPolicy.Pinched(true,gap,aim[side].Pinched);
            var joints = side == 0 ? left : right;
            for (int i = 1; i < joints.Length; i++)
            {
                // ALVR reserves slot 0 for the tracker root. Unity puts the wrist first.
                var pose = samples[i == 1 ? 0 : i];
                joints[i] = new DevicePose(origin * pose.rotation, origin * pose.position - anchor);
            }
            pinch[side] = origin * ((thumb + index) * .5f) - anchor;

            // The two MCP knuckles move with the palm, not the bending fingertips.
            var knuckles = Vector3.Lerp(samples[XRHandJointID.IndexProximal.ToIndex()].position,
                samples[XRHandJointID.MiddleProximal.ToIndex()].position, 1f / 3f);
            aim[side].Sample(side,head,headRotation,origin * root.position - anchor,origin * knuckles - anchor,
                native,pinched,Time.unscaledTimeAsDouble);
            if (Calibration != null) return null;
            if (waitForOpen[side])
            {
                if (TrackingPolicy.Pinched(true,gap,true)) return null;
                waitForOpen[side] = false;
            }
            handRays[side] = aim[side].Corrected(headRotation);
            joints[0] = DevicePose.HandTracker(handRays[side], side == 1);
            Trigger(side, pinched);
            return joints;
        }
    }
}
