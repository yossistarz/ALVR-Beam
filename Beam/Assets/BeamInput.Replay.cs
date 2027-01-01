#if UNITY_EDITOR || AVTL_REPLAY
using System;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace Avtl
{
    public sealed partial class BeamInput
    {
        public BeamInput(Action<int,int> events, Action<float,float,int> stickEvents = null)
        {
            sendTrigger = events;
            if (stickEvents != null) sendStick = stickEvents;
            SupportsHands = true;
            combinedInput = true;
        }

        public void ReplayPointer(Quaternion direction, float time, Pose? head = null)
        {
            var pose = head ?? Pose.identity;
            Point(direction, pose.rotation, pose.position, time);
        }

        public bool PinchReplay;
        public int ReplaySide = 1;
        public bool ReplayTracked = true;

        // Only the sensor samples are synthetic. The joint mapping, gesture
        // thresholds, controller routing and ALVR output remain the production path.
        public void ReplayHands(Vector3 head, Quaternion rotation)
        {
            if (DesktopMode) return;
            Hands = true;
            LeftAim = RightAim = null;
            Left = ReplayHand(0, head, rotation);
            Right = ReplayHand(1, head, rotation);
        }

        DevicePose[] ReplayHand(int side, Vector3 head, Quaternion rotation)
        {
            if (!ReplayTracked || (ReplaySide >= 0 && side != ReplaySide))
                return MapHand(side, null, rotation, -head, head, rotation, null);
            float sign = side == 0 ? -1 : 1;
            var palm = new Vector3(.06f * sign, -.03f, .49f);
            rawJoints[0] = new Pose(Vector3.forward * .40f, Quaternion.identity);
            rawJoints[1] = new Pose(palm, Quaternion.Euler(0, 90 * sign, 0));
            int index = 2;
            for (int finger = 0; finger < 5; finger++)
                for (int segment = 0; segment < (finger == 0 ? 4 : 5); segment++)
                {
                    var p = palm + new Vector3((finger-2.5f) * .021f * sign, .012f + segment * .022f, 0);
                    rawJoints[index++] = new Pose(p, Quaternion.identity);
                }
            rawJoints[XRHandJointID.IndexProximal.ToIndex()].position = new Vector3(-.007f * sign, 0, .49f);
            rawJoints[XRHandJointID.MiddleProximal.ToIndex()].position = new Vector3(.014f * sign, 0, .49f);
            // Closing the fingers moves the pinch down and inward without moving the knuckles.
            var midpoint = PinchReplay ? new Vector3(-.030f * sign, -.022f, .535f) : Vector3.forward * .56f;
            var spread = Vector3.right * sign * (PinchReplay ? .0075f : .025f);
            rawJoints[XRHandJointID.IndexTip.ToIndex()].position = midpoint + spread;
            rawJoints[XRHandJointID.ThumbTip.ToIndex()].position = midpoint - spread;
            var native = new Pose(head + rotation * Vector3.forward * .49f, rotation);
            return MapHand(side, rawJoints, rotation, -head, head, rotation, native);
        }
    }
}
#endif
