using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Avtl;

internal sealed class TouchpadZoom(Action<string> notice)
{
    private const uint Touchpad = 5, NoFeedback = 3, PhysicalSize = 1, GestureOnly = 2;
    private const uint InRange = 2, InContact = 4, Confidence = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceParameters
    {
        public uint type, contacts, feedback;
        public nint monitor;
        public uint width, height, options;
    }

    // x64 POINTER_TYPE_INFO: the POINTER_TOUCH_INFO union starts at byte 8.
    // Physical-size devices take ptHimetricLocation in hundredths of a millimetre.
    [StructLayout(LayoutKind.Explicit, Size = 152)]
    private struct Contact
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(12)] public uint id;
        [FieldOffset(20)] public uint flags;
        [FieldOffset(48)] public int x;
        [FieldOffset(52)] public int y;
        [FieldOffset(72)] public uint time;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CreateSyntheticPointerDevice2(in DeviceParameters parameters);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool InjectSyntheticPointerInput(nint device, [In] Contact[] contacts, uint count);
    [DllImport("user32.dll")]
    private static extern void DestroySyntheticPointerDevice(nint device);

    private readonly Contact[] contacts = new Contact[2];
    private nint device;
    private bool fallback;
    private int lastScale;
    private uint time;
    private long start;
    private double wheelAnchor = 10000;

    internal int Update(int scale)
    {
        if (scale == 0)
        {
            if (device != 0)
            {
                try { Frame(lastScale,false); }
                catch (Win32Exception ex) { notice("Could not finish pinch; resetting the touchpad. " + ex.Message); }
                finally { Close(); }
            }
            lastScale = 0;
            wheelAnchor = 10000;
            fallback = false;
            return 0;
        }
        if (!fallback)
        {
            try
            {
                if (device == 0)
                {
                    var parameters = new DeviceParameters {
                        type = Touchpad, contacts = 2, feedback = NoFeedback,
                        width = 12000, height = 6500, options = PhysicalSize | GestureOnly
                    };
                    device = CreateSyntheticPointerDevice2(in parameters);
                    if (device == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                    start = Environment.TickCount64;
                    time = 0;
                    Frame(10000,true);
                }
                Frame(scale,true);
                lastScale = scale;
                return 0;
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or Win32Exception)
            {
                Close();
                fallback = true;
                if (lastScale != 0) wheelAnchor = lastScale;
                notice("Native pinch unavailable. Using Ctrl + wheel for zoom. " + ex.Message);
            }
        }
        return WheelDelta(ref wheelAnchor,scale);
    }

    internal static int WheelDelta(ref double anchor, int scale)
    {
        // One wheel notch per ~12% change, keeping fractional travel across packets.
        int steps = (int)Math.Truncate(Math.Log(scale / anchor) / Math.Log(1.12));
        anchor *= Math.Pow(1.12,steps);
        return steps * 120;
    }

    private void Frame(int scale, bool touching)
    {
        time = Math.Max(time+1,(uint)(Environment.TickCount64-start+1));
        int radius = (int)Math.Round(1200 * scale / 10000.0);
        for (int i = 0; i < 2; i++)
        {
            contacts[i] = new Contact {
                type = Touchpad, id = (uint)i, time = time,
                flags = touching ? Confidence | InRange | InContact : Confidence,
                x = 6000 + (i == 0 ? -radius : radius), y = 3250
            };
        }
        if (!InjectSyntheticPointerInput(device,contacts,2))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private void Close()
    {
        if (device != 0) DestroySyntheticPointerDevice(device);
        device = 0;
    }
}
