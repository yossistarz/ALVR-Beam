using UnityEngine;

namespace Avtl
{
    public sealed class HeadTranslation
    {
        // Approximate neck pivot to eye centre, in Unity's forward-positive space.
        static readonly Vector3 NeckToEyes = new Vector3(0, .075f, .080f);
        Vector3 pivot, arm, inputOrigin;
        int strength;
        bool measured;

        public Vector3 Position { get; private set; }
        public Vector3 Anchor { get; private set; }

        public void Reset(bool recenter)
        {
            measured = false;
            strength = 0;
            arm = Vector3.zero;
            if (recenter) Position = Anchor = Vector3.zero;
        }

        public void Sample(Tracking tracking, Vector3 point, Quaternion orientation, int neckPercent)
        {
            if (tracking == Tracking.Position)
            {
                // A new SLAM origin must not teleport the viewer after 3DoF or tracking loss.
                if (!measured) Anchor = point - Position;
                Position = point - Anchor;
                measured = true;
                strength = 0;
                arm = Vector3.zero;
                return;
            }
            measured = false;
            int next = tracking == Tracking.Rotation ? Mathf.Clamp(neckPercent,0,100) : 0;
            if (next == 0)
            {
                strength = 0;
                arm = Vector3.zero;
                return;
            }
            arm = orientation.normalized * NeckToEyes * (next * .01f);
            if (next != strength)
            {
                // The current pose stays fixed when enabling or changing the radius.
                pivot = Position - arm;
                inputOrigin = Anchor + Position;
                strength = next;
            }
            Position = pivot + arm;
            Anchor = inputOrigin - Position;
        }

        public Vector3 Velocity(Vector3 linear, Vector3 angular)
        {
            if (measured) return linear;
            if (strength == 0) return Vector3.zero;
            // Derive the neck motion from the same turn prediction as the head.
            return Vector3.Cross(angular,arm);
        }

        public WarpMode EffectiveWarp(WarpMode requested) =>
            (requested == WarpMode.XrealPlane && !measured) ||
            (requested == WarpMode.Focus || requested == WarpMode.Depth) && !measured && strength == 0
                ? WarpMode.Rotation : requested;
    }
}
