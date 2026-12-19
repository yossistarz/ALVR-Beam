using System.Numerics;

namespace Avtl;

// All times are Android monotonic milliseconds. Positions here are accumulated
// relative input counts, not Windows pixels or coordinates in a VR scene.
internal sealed class MousePrediction
{
    internal const int Measure = 1, Light = 2, Balanced = 3, Strong = 4;
    private static readonly string[] Modes = ["Off", "Measure only", "Light", "Balanced", "Strong"];
    private readonly Horizon[] horizons = [new(8), new(16), new(24), new(32), new(48)];
    private readonly VelocityFilter filter = new();
    private Vector2 position, velocity, acceleration, credit;
    private uint time;
    private int samples, duration, mode;
    private float confidence;
    private int leadMs, recommended;
    private long lastReport;

    // Each forecast is evaluated against later real samples, never against our
    // injected motion. Include zero lead as the baseline a predictor must beat.
    private readonly record struct Forecast(uint Time, Vector2 Origin, Vector2 Linear,
        Vector2 Accelerated, Vector2 Filtered, Vector2 Braking, Vector2 Blend);

    private sealed class Horizon(int ms)
    {
        internal readonly int Ms = ms;
        private readonly Queue<Forecast> pending = new(ms + 1);
        private readonly float[] loss = new float[4];
        private readonly float[] errors = new float[256];
        private float baseline, blendLoss;
        private int count, cursor;
        internal Vector2 Estimate { get; private set; }
        internal float Skill => count < 6 || baseline < 1 ? 0 :
            Math.Clamp(1 - blendLoss / baseline, 0, 1);

        internal void Predict(uint now, Vector2 origin, Vector2 speed, Vector2 accel,
            Vector2 filtered, float remaining)
        {
            Vector2 linear = speed * Ms;
            Vector2 accelerated = linear + Vector2.Clamp(accel * (.5f * Ms * Ms),
                -Vector2.Abs(linear) * .5f, Vector2.Abs(linear) * .5f);
            // Integrate the descending half of a minimum-jerk reach. The
            // estimated stop time is a hypothesis, not a known destination.
            float u = Math.Min(1, Ms / remaining);
            float u2 = u * u;
            Vector2 braking = speed * (remaining * u * (1 - 2f/3 * u2 + .2f * u2 * u2));
            float w0 = Weight(0), w1 = Weight(1), w2 = Weight(2), w3 = Weight(3);
            Estimate = (w0 * linear + w1 * accelerated + w2 * filtered + w3 * braking) / (w0 + w1 + w2 + w3);
            pending.Enqueue(new(now, origin, linear, accelerated, filtered, braking, Estimate));
        }

        private float Weight(int i) => 1 / (.25f + loss[i] * loss[i]);

        internal void Observe(uint now, Vector2 previous, Vector2 motion, uint elapsed)
        {
            while (pending.TryPeek(out var f) && unchecked(now - f.Time) >= Ms)
            {
                pending.Dequeue();
                float after = unchecked(now - f.Time) - Ms;
                var actual = previous + motion * Math.Clamp(1 - after / elapsed, 0, 1) - f.Origin;
                float rate = count == 0 ? 1 : .08f;
                baseline += rate * (actual.Length() - baseline);
                loss[0] += rate * (Vector2.Distance(actual, f.Linear) - loss[0]);
                loss[1] += rate * (Vector2.Distance(actual, f.Accelerated) - loss[1]);
                loss[2] += rate * (Vector2.Distance(actual, f.Filtered) - loss[2]);
                loss[3] += rate * (Vector2.Distance(actual, f.Braking) - loss[3]);
                errors[cursor] = Vector2.Distance(actual, f.Blend);
                blendLoss += rate * (errors[cursor] - blendLoss);
                cursor = (cursor + 1) % errors.Length;
                count = Math.Min(errors.Length, count + 1);
            }
        }

        internal void EndStroke() => pending.Clear();

        public override string ToString()
        {
            if (count == 0) return $"{Ms} ms: —";
            Span<float> sorted = stackalloc float[count];
            errors.AsSpan(0, count).CopyTo(sorted);
            sorted.Sort();
            return $"{Ms} ms: {sorted[(count - 1)/2]:F1}/{sorted[(int)Math.Ceiling(.95*count)-1]:F1}";
        }
    }

    // Constant-acceleration Kalman model with two independent axes sharing
    // the same velocity/acceleration covariance.
    private sealed class VelocityFilter
    {
        private float vv, va, aa;
        private Vector2 speed, accel;

        internal void Start(Vector2 v)
        {
            speed = v;
            accel = default;
            vv = .1f;
            va = 0;
            aa = .002f;
        }

        internal void Update(Vector2 v, float dt)
        {
            speed += accel * dt;
            vv += 2 * dt * va + dt * dt * aa + .0005f * dt;
            va += dt * aa;
            aa += .000002f * dt;
            float variance = vv + .01f + .25f / (dt * dt);
            float kv = vv / variance, ka = va / variance;
            var residual = v - speed;
            speed += kv * residual;
            accel += ka * residual;
            aa -= ka * va;
            va *= 1 - kv;
            vv *= 1 - kv;
        }

        internal Vector2 Forecast(int ms) => speed * ms + accel * (.5f * ms * ms);
    }

    internal void Sample(uint timestamp, Vector2 delta)
    {
        uint dt = unchecked(timestamp - time);
        if (samples > 0 && dt > 32) EndStroke(Math.Min(48u,dt));
        if (samples == 0 || dt == 0)
        {
            position += delta;
            time = timestamp;
            samples = 1;
            confidence = 0;
            return;
        }
        foreach (var horizon in horizons) horizon.Observe(timestamp, position, delta, dt);
        position += delta;
        time = timestamp;
        duration += (int)dt;
        samples++;
        var next = delta / dt;
        if (samples == 2) filter.Start(next);
        else filter.Update(next, dt);
        float speed = next.Length(), prior = velocity.Length();
        float alignment = Vector2.Dot(next,velocity) / Math.Max(.0001f, speed * prior);
        bool steady = samples > 2 && speed >= .18f && alignment > .88f &&
            speed >= prior * .72f && speed <= prior * 1.6f;
        confidence = steady ? Math.Min(1, confidence + dt / 24f) : 0;
        acceleration = samples == 2 ? default : Vector2.Lerp(acceleration, (next - velocity) / dt, .3f);
        velocity = next;
        float brake = -Vector2.Dot(velocity, acceleration) / Math.Max(speed, .01f);
        float remaining = Math.Clamp(brake > .001f ? speed / brake : duration, 12, 100);
        foreach (var h in horizons)
            h.Predict(time, position, velocity, acceleration, filter.Forecast(h.Ms), remaining);
    }

    internal Vector2 Apply(Vector2 actual, int strength, Performance? timing)
    {
        mode = strength;
        leadMs = recommended = 0;
        Vector2 ahead = default;
        if (timing is { Fps: > 0, Latency: > 0 and < 500 })
        {
            // ALVR latency is a ceiling proxy, not a measured mouse-to-photon delay.
            double budget = Math.Min(timing.Latency * .5, 2000.0 / timing.Fps);
            int limit = mode switch { Light => 8, Balanced => 16, Strong => 24, _ => 0 };
            foreach (var h in horizons)
            {
                if (h.Ms > 24 || h.Ms > budget) break;
                if (h.Skill < .45f) break;
                recommended = h.Ms;
                if (h.Ms > limit || confidence == 0 || duration < 16 || Vector2.Dot(h.Estimate, actual) <= 0) continue;
                leadMs = h.Ms;
                ahead = h.Estimate * (confidence * h.Skill);
            }
            float cap = Math.Min(limit * .5f, actual.Length() * 2);
            if (ahead.Length() > cap) ahead = Vector2.Normalize(ahead) * cap;
            ahead = new(MathF.Round(ahead.X),MathF.Round(ahead.Y));
        }
        // Send only the CHANGE in predicted lead. A steady lead never adds
        // continuous gain, and settling it restores the original count total.
        if (Vector2.Dot(actual,credit) > 0)
        {
            // While slowing down, pay back lead out of real movement rather
            // than visibly reversing a still-forward stroke.
            if (actual.X > 0) ahead.X = Math.Max(ahead.X, credit.X - actual.X);
            if (actual.X < 0) ahead.X = Math.Min(ahead.X, credit.X - actual.X);
            if (actual.Y > 0) ahead.Y = Math.Max(ahead.Y, credit.Y - actual.Y);
            if (actual.Y < 0) ahead.Y = Math.Min(ahead.Y, credit.Y - actual.Y);
        }
        Vector2 output = actual + ahead - credit;
        credit = ahead;
        return output;
    }

    private void EndStroke(uint idle)
    {
        foreach (var h in horizons)
        {
            if (idle > 0) h.Observe(unchecked(time + idle),position,Vector2.Zero,idle);
            h.EndStroke();
        }
        position = velocity = acceleration = default;
        confidence = duration = samples = leadMs = 0;
    }

    internal Vector2 Settle(uint idle = 0)
    {
        EndStroke(idle);
        Vector2 correction = -credit;
        credit = default;
        return correction;
    }

    internal string? Report(long now, bool idle = false)
    {
        if (mode == 0 || now - lastReport < (idle ? 200 : 1000) && lastReport != 0) return null;
        lastReport = now;
        var horizon = mode == Measure ? $"{recommended} ms suggested" : $"{leadMs} ms horizon";
        return $"Mouse: {Modes[mode]} · {horizon} · median/P95 error (counts)\n" +
            string.Join("   ", horizons.Select(h => h.ToString()));
    }
}
