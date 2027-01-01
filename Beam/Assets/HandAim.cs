using UnityEngine;

namespace Avtl
{
    public enum HandMethod { Native, Ergonomic, HeadAssisted }

    // Filter motion relative to the wearer; publish the ray in recentered Unity space.
    public sealed class AimHistory
    {
        readonly Pose[] recent = new Pose[16];
        readonly double[] times = new double[16];
        int count, next;
        double lastTime;
        bool closed, holding;
        Pose pressPose, filtered;
        public bool Valid { get; private set; }
        public Pose Ray { get; private set; }
        public float Jitter { get; private set; }
        public float PinchShift { get; private set; }
        public int HistorySamples { get; private set; }

        public void Clear()
        {
            Valid = closed = holding = false;
            count = next = HistorySamples = 0;
        }

        static Vector3 Forward(Pose p) => p.rotation * Vector3.forward;

        Pose BeforePinch(Pose current, double now)
        {
            Vector3 start = Vector3.zero, direction = Vector3.zero;
            float weight = 0;
            HistorySamples = 0;
            for (int i = 0; i < count; i++)
            {
                double age = now - times[i];
                if (age > .12 || age < .015) continue;
                float w = 1f - Mathf.Abs((float)age - .065f) * 8f;
                start += recent[i].position * w;
                direction += Forward(recent[i]) * w;
                weight += w;
                HistorySamples++;
            }
            Jitter = PinchShift = 0;
            if (weight == 0 || direction.sqrMagnitude < .0001f) return current;
            var previous = new Pose(start / weight, Quaternion.LookRotation(direction));
            PinchShift = Vector3.Angle(Forward(previous), Forward(current));
            for (int i = 0; i < count; i++)
            {
                double age = now - times[i];
                if (age <= .12 && age >= .015) Jitter += Vector3.Angle(direction, Forward(recent[i]));
            }
            Jitter /= HistorySamples;
            // A deliberate sweep should not jump back to an earlier target.
            return PinchShift <= 6 && Vector3.Distance(start / weight,current.position) < .05f ? previous : current;
        }

        public void Step(Pose sample, bool pinching, double now) => Step(sample,pinching,now,Pose.identity);

        public void Step(Pose sample, bool pinching, double now, Pose head)
        {
            var inverse = Quaternion.Inverse(head.rotation);
            sample = new Pose(inverse*(sample.position-head.position),inverse*sample.rotation);
            float dt = (float)(now - lastTime);
            if (dt < 0 || dt > .15f) Clear();
            lastTime = now;
            if (pinching && !closed)
            {
                pressPose = sample;
                holding = true;
                filtered = BeforePinch(sample, now);
            }
            else
            {
                if (holding && (!pinching || Vector3.Distance(pressPose.position,sample.position) > .015f ||
                    Vector3.Angle(Forward(pressPose),Forward(sample)) > 2f)) holding = false;
                if (!holding)
                {
                    var direction = Forward(sample);
                    if (Valid)
                    {
                        var previous = Forward(filtered);
                        float motion = Mathf.Max(Vector3.Angle(previous,direction) / 5f,
                            Vector3.Distance(filtered.position,sample.position) / .04f);
                        float blend = Mathf.Lerp(1 - Mathf.Exp(-dt / (pinching ? .030f : .015f)),1,motion);
                        direction = Vector3.Lerp(previous,direction,blend);
                        sample.position = Vector3.Lerp(filtered.position,sample.position,blend);
                    }
                    filtered = new Pose(sample.position, Quaternion.LookRotation(direction));
                }
            }
            if (!pinching)
            {
                if (closed) count = next = 0;
                recent[next] = sample;
                times[next] = now;
                next = (next + 1) % recent.Length;
                count = Mathf.Min(count + 1,recent.Length);
            }
            closed = pinching;
            Ray = new Pose(head.position + head.rotation*filtered.position,head.rotation*filtered.rotation);
            Valid = true;
        }
    }

    public sealed class HandAim
    {
        public readonly AimHistory[] Rays = {new AimHistory(), new AimHistory(), new AimHistory()};
        readonly Vector2[] offsets = new Vector2[3];
        public HandMethod Method { get; private set; }
        public HandMethod Active => Method == HandMethod.Native && !Rays[0].Valid ? HandMethod.Ergonomic : Method;
        public bool Pinched { get; private set; }

        public void Clear()
        {
            foreach (var ray in Rays) ray.Clear();
            Pinched = false;
        }

        public void Select(HandMethod method, Vector2 offset)
        {
            Method = method;
            offsets[(int)method] = offset;
        }

        public static Vector2 Angles(Vector3 direction) => new Vector2(
            Mathf.Atan2(direction.x,direction.z) * Mathf.Rad2Deg,
            Mathf.Atan2(direction.y,new Vector2(direction.x,direction.z).magnitude) * Mathf.Rad2Deg);

        public Pose Corrected(Quaternion headRotation)
        {
            var pose = Rays[(int)Active].Ray;
            var offset = offsets[(int)Active];
            if (offset == Vector2.zero) return pose;
            var angles = Angles(Quaternion.Inverse(headRotation) * (pose.rotation * Vector3.forward)) + offset;
            var direction = headRotation * Quaternion.Euler(-angles.y,angles.x,0) * Vector3.forward;
            return new Pose(pose.position,Quaternion.LookRotation(direction));
        }

        public void Sample(int side, Vector3 head, Quaternion rotation, Vector3 wrist, Vector3 knuckles,
            Pose? native, bool pinch, double now)
        {
            Pinched = pinch;
            var reference = new Pose(head,rotation);
            if (native.HasValue) Rays[0].Step(native.Value,pinch,now,reference);
            else Rays[0].Clear();
            var yaw = Quaternion.Euler(0,rotation.eulerAngles.y,0);
            var shoulder = head + yaw * new Vector3(side == 0 ? -.16f : .16f,-.23f,-.04f);
            var arm = knuckles - shoulder;
            var hand = knuckles - wrist;
            if (arm.sqrMagnitude < .0001f) arm = rotation * Vector3.forward;
            if (hand.sqrMagnitude < .0001f) hand = arm;
            // An estimated shoulder supplies broad movement; the wrist fine-tunes it.
            var ergonomic = Vector3.Slerp(arm.normalized,hand.normalized,.35f);
            var assisted = Vector3.Slerp(ergonomic,rotation * Vector3.forward,.45f);
            Rays[1].Step(new Pose(knuckles,Quaternion.LookRotation(ergonomic)),pinch,now,reference);
            Rays[2].Step(new Pose(knuckles,Quaternion.LookRotation(assisted)),pinch,now,reference);
        }
    }
}
