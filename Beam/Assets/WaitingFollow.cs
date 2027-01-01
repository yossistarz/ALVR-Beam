using UnityEngine;

namespace Avtl
{
    // Filter the message, never the camera pose used for tracking or real video.
    public sealed class WaitingFollow
    {
        Quaternion facing;
        double previous;
        bool started, following;

        public void Reset() => started = false;

        public Quaternion Step(Quaternion head, double now)
        {
            double dt = now - previous;
            previous = now;
            if (!started || dt < 0 || dt > .25)
            {
                started = true;
                following = false;
                return facing = head;
            }
            var direction = Quaternion.Inverse(facing) * (head * Vector3.forward);
            float yaw = Mathf.Atan2(direction.x,direction.z) * Mathf.Rad2Deg;
            float pitch = Mathf.Asin(Mathf.Clamp(direction.y,-1,1)) * Mathf.Rad2Deg;
            float offset = Mathf.Max(Mathf.Abs(yaw),Mathf.Abs(pitch));
            // Stay anchored within a 10 degree box. Only re-lock near the
            // centre so small movements at the edge don't restart the chase.
            if (offset <= 1.5f) following = false;
            else if (offset > 10.001f) following = true;
            if (!following) return facing;
            float speed = Mathf.Max(5f,offset / 4f);
            return facing = Quaternion.Slerp(facing,head,1 - Mathf.Exp(-(float)dt * speed));
        }
    }
}
