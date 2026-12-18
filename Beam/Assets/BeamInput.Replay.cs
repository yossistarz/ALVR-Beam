#if UNITY_EDITOR || AVTL_REPLAY
using System;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace Avtl
{
    public sealed partial class BeamInput
    {
        public BeamInput(Action<int,int> events)
        {
            sendTrigger = events;
            SupportsHands = true;
        }

        public void ReplayPointer(Quaternion direction, float time)
        {
            Point(direction, Quaternion.identity, Vector3.zero, time);
        }

        public bool PinchReplay;
        public int ReplaySide = 1;
        public bool ReplayTracked = true;

        // Only the sensor samples are synthetic. The joint mapping, gesture
        // thresholds, controller routing and ALVR output remain the production path.
        public void ReplayHands(Vector3 head, Quaternion rotation)
        {
            Hands = true;
            LeftAim = RightAim = null;
            Left = ReplayHand(0, head, rotation);
            Right = ReplayHand(1, head, rotation);
        }

        DevicePose[] ReplayHand(int side, Vector3 head, Quaternion rotation)
        {
            if (!ReplayTracked || side != ReplaySide)
                return MapHand(side, null, rotation, -head, head);
            float sign = side == 0 ? -1 : 1;
            var palm = new Vector3(.06f * sign, -.03f, .49f);
            rawJoints[0] = new Pose(palm - Vector3.up * .065f, Quaternion.identity);
            rawJoints[1] = new Pose(palm, Quaternion.Euler(0, 90 * sign, 0));
            int index = 2;
            for (int finger = 0; finger < 5; finger++)
                for (int segment = 0; segment < (finger == 0 ? 4 : 5); segment++)
                {
                    var p = palm + new Vector3((finger-2.5f) * .021f * sign, .012f + segment * .022f, 0);
                    rawJoints[index++] = new Pose(p, Quaternion.identity);
                }
            var spread = Vector3.right * sign * .025f;
            rawJoints[XRHandJointID.IndexProximal.ToIndex()].position = Vector3.forward * .49f + spread;
            rawJoints[XRHandJointID.ThumbProximal.ToIndex()].position = Vector3.forward * .49f - spread;
            if (PinchReplay) spread *= .3f;
            rawJoints[XRHandJointID.IndexTip.ToIndex()].position = Vector3.forward * .56f + spread;
            rawJoints[XRHandJointID.ThumbTip.ToIndex()].position = Vector3.forward * .56f - spread;
            return MapHand(side, rawJoints, rotation, -head, head);
        }
    }
}
#endif
