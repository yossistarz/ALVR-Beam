using UnityEngine;

namespace Avtl
{
    public enum HeadPredictionMode { Off, Original, Gentle, Balanced, Strong }

    // ALVR integrates velocity over its own horizon. Never alter the measured
    // pose used by XREAL or the local reprojection shader.
    public sealed class HeadPrediction
    {
        struct Motion
        {
            Vector3 previous, observed;
            bool hasSensor;
            public bool Estimated { get; private set; }
            public float Gain { get; private set; }

            public Vector3 Adjust(Vector3 velocity, Vector3 displacement, float dt, float horizon, float noise,
                HeadPredictionMode mode, int limitMs, float maxSpeed)
            {
                float speed = velocity.magnitude;
                if (speed > noise && !float.IsInfinity(speed)) hasSensor = true;
                Estimated = false;
                if (mode == HeadPredictionMode.Original && speed > 0 && !float.IsInfinity(speed))
                {
                    Gain = horizon > 0 ? 1 : 0;
                    return velocity;
                }
                if (mode == HeadPredictionMode.Off || mode == HeadPredictionMode.Original ||
                    !(dt >= .001f && dt <= .1f) || !(horizon > 0))
                {
                    previous = observed = Vector3.zero;
                    Gain = 0;
                    return Vector3.zero;
                }
                // Some runtimes provide poses but always report zero velocity.
                // Require two agreeing samples; never coast through a stop or a tracking jump.
                if (!hasSensor)
                {
                    var sample = displacement / dt;
                    float rate = sample.magnitude;
                    if (!(rate > noise * 3 && rate < maxSpeed * 3)) sample = Vector3.zero;
                    float alignment = Vector3.Dot(sample.normalized,observed.normalized);
                    velocity = alignment > .8f
                        ? Vector3.ClampMagnitude((sample + observed) * .5f, Mathf.Min(rate,maxSpeed))
                        : Vector3.zero;
                    observed = sample;
                    speed = velocity.magnitude;
                    Estimated = speed > 0;
                }
                if (!(speed > noise) || float.IsInfinity(speed))
                {
                    previous = Vector3.zero;
                    Gain = 0;
                    return Vector3.zero;
                }
                float lead = limitMs > 0 ? Mathf.Min(horizon,limitMs * .001f) :
                    Estimated ? Mathf.Min(horizon,.030f) : horizon;
                var direction = velocity / speed;
                float prior = Vector3.Dot(previous,direction);
                float previousSpeed = previous.magnitude;
                previous = velocity;
                if (prior < 0)
                {
                    Gain = 0;
                    return Vector3.zero;
                }

                // Compare along the current direction, not across a steady curved turn.
                // Ignore small speed fluctuations before estimating braking distance.
                float drop = prior - speed - Mathf.Max(noise,prior * .03f);
                float wanted = Mathf.InverseLerp(noise,2 * noise,speed);
                if (drop > 0)
                {
                    float braking = mode == HeadPredictionMode.Gentle ? .5f :
                        mode == HeadPredictionMode.Strong ? 1.5f : 1;
                    float stopTime = speed * dt / (drop * braking);
                    // Integrate v - a*t only until the estimated stop, never past it.
                    wanted *= stopTime < lead ? .5f * stopTime / lead : 1 - .5f * lead / stopTime;
                }
                if (previousSpeed > noise) wanted *= Mathf.Clamp01(2 * prior / previousSpeed);

                // A lingering sensor velocity must not push a stationary pose forward.
                float travel = Vector3.Dot(displacement,direction);
                wanted = Mathf.Min(wanted,Mathf.Clamp01(2 * travel / (speed * dt)));
                Gain = Mathf.Min(wanted * (lead / horizon),Gain + dt / .035f);
                return velocity * Gain;
            }
        }

        Motion translation, rotation;
        Vector3 lastPosition;
        Quaternion lastOrientation;
        double lastTime;
        bool sampled;
        public HeadPredictionMode Mode { get; private set; } = HeadPredictionMode.Balanced;
        public int RotationPercent => Mathf.RoundToInt(rotation.Gain * 100);
        public int PositionPercent => Mathf.RoundToInt(translation.Gain * 100);
        public int HorizonMs { get; private set; }
        public int LimitMs { get; private set; }
        public int EstimateFlags => (rotation.Estimated ? 1 : 0) | (translation.Estimated ? 2 : 0);

        public void SetLimit(int ms)
        {
            LimitMs = ms == 15 || ms == 30 || ms == 45 ? ms : 0;
            Reset();
        }

        public void Select(HeadPredictionMode mode)
        {
            if (mode == Mode) return;
            Mode = mode;
            Reset();
        }

        public void Reset()
        {
            sampled = false;
            HorizonMs = 0;
            translation = rotation = default;
        }

        public void Adjust(double now, float horizon, Vector3 position, Quaternion orientation,
            ref Vector3 linear, ref Vector3 angular, bool positional = true)
        {
            float dt = sampled ? (float)(now - lastTime) : 0;
            var delta = sampled ? orientation * Quaternion.Inverse(lastOrientation) : Quaternion.identity;
            // Shortest quaternion arc, in radians for the small-angle stop check.
            var turn = new Vector3(delta.x,delta.y,delta.z) * (delta.w < 0 ? -2 : 2);
            HorizonMs = Mathf.RoundToInt(1000 * horizon);
            linear = positional ? translation.Adjust(linear,position - lastPosition,dt,horizon,.005f,Mode,LimitMs,1.2f)
                : Vector3.zero;
            angular = rotation.Adjust(angular,turn,dt,horizon,.01f,Mode,LimitMs,3f);
            lastPosition = position;
            lastOrientation = orientation;
            lastTime = now;
            sampled = true;
        }
    }
}
