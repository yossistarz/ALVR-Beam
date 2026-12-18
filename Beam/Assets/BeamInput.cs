using System.Runtime.InteropServices;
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
        readonly DevicePose[] leftAim = new DevicePose[1], rightAim = new DevicePose[1];
        readonly Vector3[] pinch = new Vector3[2];
        readonly Pose[] handRays = new Pose[2];
        readonly Pose[] rawJoints = new Pose[26];
        readonly DevicePose[] left = new DevicePose[26], right = new DevicePose[26];
        readonly bool[] pressed = new bool[2];
        readonly Trigger touch = new Trigger();
        readonly System.Action<int, int> sendTrigger = avtl_trigger;
        readonly XRHandSubsystem hands;
        public bool Hands { get; private set; }
        public bool LowPointer { get; set; } = true;
        public bool SupportsHands { get; }
        public DevicePose[] LeftAim { get; private set; }
        public DevicePose[] RightAim { get; private set; }
        public Pose BeamRay { get; private set; }
        public DevicePose[] Left { get; private set; }
        public DevicePose[] Right { get; private set; }
        public string Status { get; private set; }
        Quaternion pointerBase;
        bool centerPointer = true;
        bool menu;
        float menuStart = -1;
        bool MenuPending => menuStart >= 0;
        public bool Pressed(int side) => pressed[side];
        public Vector3 PinchPoint(int side) => pinch[side];
        public Pose HandRay(int side) => handRays[side];
        public void CenterPointer() => centerPointer = true;

        public BeamInput()
        {
            hands = XREALUtility.GetLoadedSubsystem<XRHandSubsystem>();
            SupportsHands = hands != null && XREALPlugin.IsHandTrackingSupported();
            Hands = XREALPlugin.GetInputSource() == InputSource.Hands;
            Debug.Log($"[AVTL] Input: {XREALPlugin.GetInputSource()}, XR Hands available: {SupportsHands}");
        }

        public bool Switch()
        {
            Release();
            var target = Hands ? InputSource.Controller : InputSource.Hands;
#if !AVTL_REPLAY
            if (!XREALPlugin.SetInputSource(target)) return false;
#endif
            Hands = !Hands;
            CenterPointer();
            LeftAim = RightAim = Left = Right = null;
            Debug.Log($"[AVTL] Input switched to {target}");
            return true;
        }

        public void Release()
        {
            touch.Sample(false, 0);
            if (menu) avtl_dashboard(0);
            menu = false;
            menuStart = -1;
            Trigger(0, false);
            Trigger(1, false);
        }

        public void Dashboard()
        {
            if (!MenuPending) menuStart = Time.realtimeSinceStartup;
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
            if (!Hands) Trigger(1, touch.Update(down, RightAim != null, Time.realtimeSinceStartup));
        }

        void Trigger(int hand, bool down)
        {
            if (pressed[hand] == down) return;
            pressed[hand] = down;
            sendTrigger(hand, down ? 1 : 0);
        }

        void Point(Quaternion direction, Quaternion headRotation, Vector3 head, float now)
        {
            if (centerPointer)
            {
                pointerBase = headRotation * Quaternion.Inverse(direction);
                centerPointer = false;
            }
            var aim = pointerBase * direction;
            BeamRay = new Pose(head, aim);
            rightAim[0] = DevicePose.BeamPointer(aim, headRotation, head, true, LowPointer);
            RightAim = rightAim;
            Trigger(1, touch.Sample(true, now));
        }

        public void Sample(Quaternion origin, Vector3 anchor, Quaternion headRotation, Vector3 head)
        {
            string status;
            if (Hands)
            {
                // In ALVR a simultaneous device motion selects a Touch controller
                // instead of the SteamVR Input 2.0 hand tracker.
                LeftAim = RightAim = null;
#if AVTL_REPLAY
                ReplayHands(head, headRotation);
#else
                Left = ReadHand(0, hands.leftHand, origin, anchor, head);
                Right = ReadHand(1, hands.rightHand, origin, anchor, head);
#endif
                status = Left != null ? Right != null ? "Both hands tracked" : "Left hand tracked" :
                    Right != null ? "Right hand tracked" : "Show hands to the glasses";
            }
            else
            {
                LeftAim = null;
                var controller = XREALVirtualController.Singleton;
                if (controller != null && controller.Controller.isValid &&
                    controller.Controller.TryGetFeatureValue(CommonUsages.deviceRotation, out var direction))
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

        DevicePose[] ReadHand(int side, XRHand hand, Quaternion origin, Vector3 anchor, Vector3 head)
        {
            bool valid = hand.isTracked;
            for (int i = 0; valid && i < rawJoints.Length; i++)
                valid = hand.GetJoint(XRHandJointIDUtility.FromIndex(i)).TryGetPose(out rawJoints[i]);
            return MapHand(side, valid ? rawJoints : null, origin, anchor, head);
        }

        DevicePose[] MapHand(int side, Pose[] samples, Quaternion origin, Vector3 anchor, Vector3 head)
        {
            if (samples == null)
            {
                Trigger(side, false);
                return null;
            }
            var joints = side == 0 ? left : right;
            for (int i = 1; i < joints.Length; i++)
            {
                // OpenXR / ALVR starts with palm, wrist. Unity starts with wrist, palm.
                var pose = samples[i < 2 ? 1 - i : i];
                joints[i] = new DevicePose(origin * pose.rotation, origin * pose.position - anchor);
            }
            var thumb = joints[XRHandJointID.ThumbTip.ToIndex()].position;
            var index = joints[XRHandJointID.IndexTip.ToIndex()].position;
            pinch[side] = Eye.Mirror((thumb + index) * .5f);
            float distance = Vector3.Distance(thumb, index);
            var bases = (joints[XRHandJointID.ThumbProximal.ToIndex()].position +
                joints[XRHandJointID.IndexProximal.ToIndex()].position) * .5f;
            var direction = pinch[side] - Eye.Mirror(bases);
            if (direction.sqrMagnitude < .0001f) direction = pinch[side] - head;
            var rotation = direction.sqrMagnitude > .0001f ? Quaternion.LookRotation(direction) : origin;
            handRays[side] = new Pose(pinch[side], rotation);
            joints[0] = DevicePose.HandTracker(handRays[side], side == 1);
            Trigger(side, TrackingPolicy.Pinched(true, distance, pressed[side]));
            return joints;
        }
    }
}
