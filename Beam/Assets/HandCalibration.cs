using System.Text;
using UnityEngine;

namespace Avtl
{
    // Nine known directions at three depths. No pointing feedback during collection:
    // otherwise the wearer would learn to compensate for whichever model was visible.
    public sealed class HandCalibration
    {
        public const int Count = 9;
        static readonly Vector3[] targets = {
            new Vector3(0,0,1.8f), new Vector3(-1,1,1.2f), new Vector3(1,-1,2.5f),
            new Vector3(1,0,1.2f), new Vector3(-1,-1,1.8f), new Vector3(0,1,2.5f),
            new Vector3(-1,0,2.5f), new Vector3(1,1,1.8f), new Vector3(0,-1,1.2f)
        };
        static readonly string[] names = {"XREAL native","Ergonomic","Head assisted"};
        readonly Vector2[,] errors = new Vector2[3,Count];
        readonly Vector2[] sums = new Vector2[3];
        readonly float[] jitter = new float[3], shift = new float[3], miss = new float[3];
        readonly int[] valid = new int[3];
        Pose reference;
        bool started, armed;
        double openedAt = -1;
        public int Side { get; }
        public int Step { get; private set; }
        public bool Done => Step == Count;
        public Vector3 Target { get; private set; }
        public string Message { get; private set; }
        public string Results { get; private set; } = "";
        public int Best { get; private set; } = -1;
        public Vector2 Offset(int method) => sums[method] / Count;

        public HandCalibration(int side)
        {
            Side = side;
            Message = side == 0 ? "Show your left hand" : "Show your right hand";
        }

        void PlaceTarget()
        {
            var point = targets[Step];
            Target = reference.position + reference.rotation *
                (new Vector3(point.x * .16f,point.y * .085f,1) * point.z);
        }

        public void Lost()
        {
            armed = false;
            openedAt = -1;
            if (!Done) Message = Side == 0 ? "Show your left hand" : "Show your right hand";
        }

        public void Observe(Pose head, HandAim hand, double now)
        {
            if (Done) return;
            if (!started)
            {
                reference = head;
                started = true;
                PlaceTarget();
            }
            if (!hand.Rays[1].Valid) { Lost(); return; }
            if (!hand.Pinched)
            {
                if (openedAt < 0) openedAt = now;
                if (!armed && now - openedAt >= .22)
                {
                    armed = true;
                    Message = $"{(Side == 0 ? "Left" : "Right")}  {Step+1}/{Count}  ·  Aim, then pinch";
                }
                else if (!armed) Message = "Hold your hand steady";
                return;
            }
            openedAt = -1;
            if (!armed) { Message = "Open your hand"; return; }
            armed = false;
            if (hand.Rays[1].HistorySamples == 0)
            {
                Message = "Release and try again";
                return;
            }
            var inverse = Quaternion.Inverse(head.rotation);
            for (int i = 0; i < hand.Rays.Length; i++)
            {
                var track = hand.Rays[i];
                if (!track.Valid || track.HistorySamples == 0) continue;
                var ray = track.Ray;
                var desired = Target - ray.position;
                var forward = ray.rotation * Vector3.forward;
                if (Vector3.Dot(forward,desired) <= 0) continue;
                var a = HandAim.Angles(inverse * forward);
                var b = HandAim.Angles(inverse * desired);
                var error = new Vector2(Mathf.DeltaAngle(a.x,b.x),b.y-a.y);
                errors[i,Step] = error;
                sums[i] += error;
                jitter[i] += track.Jitter;
                shift[i] += track.PinchShift;
                miss[i] += Vector3.Cross(forward,desired).magnitude;
                valid[i]++;
            }
            Step++;
            if (!Done) { PlaceTarget(); Message = "Release to continue"; return; }
            Summarize();
            Message = "Finished  ·  Review on Beam Pro";
        }

        void Summarize()
        {
            float bestScore = float.PositiveInfinity;
            var report = new StringBuilder();
            for (int i = 0; i < 3; i++)
            {
                if (valid[i] != Count)
                {
                    report.AppendLine($"{names[i]}: {valid[i]}/{Count} valid. Not scored.");
                    continue;
                }
                Vector2 bias = Offset(i);
                int hits = 0;
                float sum = 0;
                // Evaluate each target using the correction fitted to the other eight.
                for (int j = 0; j < Count; j++)
                {
                    var other = (sums[i] - errors[i,j]) / (Count - 1);
                    float residual = (errors[i,j] - other).magnitude;
                    if (residual <= 2) hits++;
                    sum += residual;
                }
                float score = (sum + .5f * jitter[i] + .25f * shift[i]) / Count;
                report.AppendLine($"{names[i]}: {hits}/{Count} within 2° · error {sum/Count:F1}°")
                    .AppendLine($"Raw miss {100*miss[i]/Count:F1} cm · yaw {bias.x:F1}° · pitch {bias.y:F1}°")
                    .AppendLine($"Jitter {jitter[i]/Count:F1}° · pinch shift {shift[i]/Count:F1}°").AppendLine();
                if (bias.magnitude <= 20 && hits >= 5 && score < bestScore)
                {
                    Best = i;
                    bestScore = score;
                }
            }
            report.Append(Best < 0 ? "No reliable fit. Retry with a relaxed arm." : "Recommended: " + names[Best]);
            Results = report.ToString();
        }
    }
}
