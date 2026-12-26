using System;
using System.Runtime.InteropServices;

namespace Avtl
{
    // XREAL's experimental display controls use zero-based hardware levels.
    // Query each independently: a model can support brightness but not lens tint.
    public sealed class GlassesLevel
    {
        public delegate bool Read(ref int value);
        readonly Read count, current;
        readonly Func<int,bool> set;
        public int Count { get; private set; }
        public int Value { get; private set; } = -1;
        public int Requested { get; private set; } = -1;

        public GlassesLevel(Read count, Read current, Func<int,bool> set)
        {
            this.count = count;
            this.current = current;
            this.set = set;
        }

        public bool Refresh()
        {
            int levels = 0, value = -1;
            int expected = Requested;
            Requested = -1;
            Count = 0;
            Value = -1;
            try
            {
                if (!count(ref levels) || levels < 2 || !current(ref value) || value < 0 || value >= levels)
                    return false;
            }
            catch (EntryPointNotFoundException) { return false; }
            Count = levels;
            Value = value;
            return expected < 0 || value == expected;
        }

        public bool Cycle()
        {
            return Requested < 0 && Refresh() && Request((Value + 1) % Count);
        }

        public bool Request(int value)
        {
            if (Requested >= 0 || value < 0 || value >= Count) return false;
            try { if (!set(value)) return false; }
            catch (EntryPointNotFoundException) { return false; }
            Requested = value;
            return true;
        }
    }

    internal static class GlassesDisplay
    {
        const string Plugin = "XREALXRPlugin";
        [DllImport(Plugin)] static extern bool GetDisplayBrightnessLevelCount(ref int count);
        [DllImport(Plugin)] static extern bool GetDisplayBrightnessLevel(ref int value);
        [DllImport(Plugin)] static extern bool SetDisplayBrightnessLevel(int value);
        [DllImport(Plugin)] static extern bool GetEcLevelCount(ref int count);
        [DllImport(Plugin)] static extern bool GetEcLevel(ref int value);
        [DllImport(Plugin)] static extern bool SetEcLevel(int value);

        public static GlassesLevel Brightness() => new GlassesLevel(
            GetDisplayBrightnessLevelCount,GetDisplayBrightnessLevel,SetDisplayBrightnessLevel);
        public static GlassesLevel Dimming() => new GlassesLevel(GetEcLevelCount,GetEcLevel,SetEcLevel);
    }
}
