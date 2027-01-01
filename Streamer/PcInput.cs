using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Avtl;

internal readonly record struct InputEvent(int Kind, int Code, int Value);

internal sealed class PcInput(Action<InputEvent> deliver, Action<string>? report = null) : IDisposable
{
    // Wire format: two big-endian signed integers. Positive codes are Android
    // hardware keys. -8 carries one committed Unicode scalar, not a virtual key.
    private readonly HashSet<int> down = new();
    private MousePrediction? mouse;
    private int source = -1, strength;
    private bool zooming;

    private void Move(Vector2 delta)
    {
        if (delta != Vector2.Zero) deliver(new(-2, (int)delta.X, (int)delta.Y));
    }

    // Negotiated TLS motion record: -10, source:u8, strength:u8, count:u16,
    // then count * (uptime_ms:u32, dx:i16, dy:i16), all big endian.
    internal static int MotionBytes(int header)
    {
        int count = header & 0xffff;
        if ((header >> 24) is not (0 or 1) || ((header >> 16) & 255) is < 1 or > 4 ||
            count is < 1 or > 64) throw new InvalidDataException("Invalid mouse history header");
        return count * 8;
    }

    internal void Motion(int header, ReadOnlySpan<byte> samples, Performance? timing)
    {
        if (samples.Length != MotionBytes(header)) throw new InvalidDataException("Incomplete mouse history");
        int nextSource = header >> 24, nextStrength = (header >> 16) & 255;
        if (source != nextSource || strength != nextStrength)
        {
            if (mouse != null) Move(mouse.Settle());
            if (source != nextSource) mouse = null;
            source = nextSource;
            strength = nextStrength;
        }
        mouse ??= new MousePrediction();
        bool dragging = down.Contains(-5) || down.Contains(-6) || down.Contains(-7);
        Vector2 total = default;
        for (int i = 0; i < samples.Length;)
        {
            uint time = BinaryPrimitives.ReadUInt32BigEndian(samples[i..]);
            Vector2 delta = default;
            do
            {
                delta += new Vector2(BinaryPrimitives.ReadInt16BigEndian(samples[(i+4)..]),
                    BinaryPrimitives.ReadInt16BigEndian(samples[(i+6)..]));
                i += 8;
            } while (i < samples.Length && BinaryPrimitives.ReadUInt32BigEndian(samples[i..]) == time);
            total += delta;
            if (!dragging) mouse.Sample(time,delta);
        }
        Move(dragging ? total : mouse.Apply(total,strength,timing));
        if (mouse.Report(Environment.TickCount64) is string stats) report?.Invoke(stats);
    }

    internal void StopMotion(bool disabled)
    {
        if (mouse == null) return;
        Move(mouse.Settle(disabled ? 0u : strength == MousePrediction.Measure ? 52u : 24u));
        if (disabled)
        {
            mouse = null;
            source = -1;
            report?.Invoke("");
        }
        else if (mouse.Report(Environment.TickCount64, idle:true) is string stats) report?.Invoke(stats);
    }

    // Protocol 5: normalized primary-display coordinates, two unsigned 16-bit axes.
    internal void Aim(int position)
    {
        if (mouse != null) StopMotion(true);
        deliver(new(-14, position >>> 16, position & 0xffff));
    }

    internal void Turn(int angles, Func<int,int,bool>? project)
    {
        if (mouse != null) StopMotion(true);
        int x = angles >> 16, y = (short)angles;
        if (project?.Invoke(x,y) != true)
            Move(new Vector2(MathF.Round(x/8f),MathF.Round(y/8f)));
    }

    internal void ZoomWheel(int delta)
    {
        if (delta is < -12000 or > 12000) throw new InvalidDataException("Invalid zoom delta");
        if (delta != 0) deliver(new(-18,down.Contains(0xa2) || down.Contains(0xa3) ? 1 : 0,delta));
    }

    // Protocol 3: -12 carries the finger separation in 1/10000 of the starting span.
    internal void Pinch(int scale)
    {
        if (scale != 0 && scale is < 1250 or > 40000)
            throw new InvalidDataException("Invalid touchpad zoom scale");
        if (scale == 0 && !zooming) return;
        if (!zooming && mouse != null) Move(mouse.Settle());
        zooming = scale != 0;
        bool ctrl = down.Contains(0xa2) || down.Contains(0xa3);
        deliver(new(-12,ctrl ? 1 : 0,scale));
    }

    internal static int VirtualKey(int key) => key switch
    {
        >= 29 and <= 54 => key - 29 + 'A',
        >= 7 and <= 16 => key - 7 + '0',
        >= 131 and <= 142 => key - 131 + 0x70,
        >= 144 and <= 153 => key - 144 + 0x60,
        19 => 0x26, 20 => 0x28, 21 => 0x25, 22 => 0x27,
        55 => 0xbc, 56 => 0xbe, 57 => 0xa4, 58 => 0xa5, 59 => 0xa0, 60 => 0xa1,
        61 => 9, 62 => 32, 66 or 160 => 13, 67 => 8, 68 => 0xc0, 69 => 0xbd,
        70 => 0xbb, 71 => 0xdb, 72 => 0xdd, 73 => 0xdc, 74 => 0xba, 75 => 0xde, 76 => 0xbf,
        92 => 0x21, 93 => 0x22, 111 => 27, 112 => 0x2e, 113 => 0xa2, 114 => 0xa3,
        115 => 0x14, 116 => 0x91, 117 => 0x5b, 118 => 0x5c, 121 => 0x13,
        122 => 0x24, 123 => 0x23, 124 => 0x2d, 143 => 0x90, 154 => 0x6f,
        155 => 0x6a, 156 => 0x6d, 157 => 0x6b, 158 => 0x6e,
        _ => 0
    };

    public void Receive(ReadOnlySpan<byte> packet)
    {
        int code = BinaryPrimitives.ReadInt32BigEndian(packet);
        int value = BinaryPrimitives.ReadInt32BigEndian(packet[4..]);
        // Never move the pointer after losing focus, or carry a lead through a click.
        if (code == -1)
        {
            mouse = null;
            source = -1;
            report?.Invoke("");
        }
        else if (mouse != null && code != 0) Move(mouse.Settle());
        switch (code)
        {
            case 0: return; // heartbeat
            case -1: Release(); return;
            case -2: deliver(new(-2, value >> 16, (short)value)); return;
            case -3 or -4 when value is >= -12000 and <= 12000:
                deliver(new(code, 0, value));
                return;
            case -5 or -6 or -7: break;
            case -8 when Rune.IsValid(value) && !Rune.IsControl(new Rune(value)):
                Span<char> units = stackalloc char[2];
                int length = new Rune(value).EncodeToUtf16(units);
                foreach (char unit in units[..length])
                {
                    deliver(new(-8, unit, 1));
                    deliver(new(-8, unit, 0));
                }
                return;
            case > 0:
                code = VirtualKey(code);
                if (code == 0) return; // Android-specific keys have no Windows equivalent.
                break;
            default: throw new InvalidDataException("Unsupported PC input packet");
        }
        if (value is not (0 or 1)) throw new InvalidDataException("Invalid input state");
        if (value == 1)
        {
            down.Add(code);
            deliver(new(1, code, 1));
        }
        else if (down.Contains(code))
        {
            deliver(new(1, code, 0));
            down.Remove(code);
        }
    }

    private void Release()
    {
        Pinch(0);
        foreach (int code in down.ToArray())
        {
            deliver(new(1, code, 0));
            down.Remove(code);
        }
    }
    public void Dispose() => Release();
}

internal sealed class WindowsInput(Action<string> notice)
{
    private readonly TouchpadZoom zoom = new(notice);
    // x64 Win32 INPUT: a 4-byte tag followed by an aligned MOUSEINPUT/KEYBDINPUT union.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct NativeInput
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public int x;
        [FieldOffset(12)] public int y;
        [FieldOffset(16)] public int data;
        [FieldOffset(20)] public uint mouseFlags;
        [FieldOffset(8)] public ushort vk;
        [FieldOffset(10)] public ushort scan;
        [FieldOffset(12)] public uint keyFlags;
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint count, ref NativeInput input, int size);
    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    static extern uint MapVirtualKeyW(uint code, uint type);

    private static void ZoomWheel(int delta, bool remoteCtrl)
    {
        // Keep the modifier local to this batch and never release the user's own Ctrl.
        var wheel = new NativeInput { mouseFlags = 0x0800, data = delta };
        if (remoteCtrl || GetAsyncKeyState(0x11) < 0)
        {
            if (SendInput(1,ref wheel,Marshal.SizeOf<NativeInput>()) != 1)
                throw new Win32Exception(Marshal.GetLastWin32Error(),"Windows refused zoom input.");
            return;
        }
        Span<NativeInput> batch = stackalloc NativeInput[3];
        batch[0] = new NativeInput { type = 1, vk = 0xa2, scan = 0x1d };
        batch[1] = wheel;
        batch[2] = batch[0];
        batch[2].keyFlags = 2;
        uint sent = SendInput(3,ref batch[0],Marshal.SizeOf<NativeInput>());
        if (sent == 3) return;
        int error = Marshal.GetLastWin32Error();
        if (sent != 0 && SendInput(1,ref batch[2],Marshal.SizeOf<NativeInput>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(),"Windows refused to release Ctrl after zoom.");
        throw new Win32Exception(error,"Windows refused zoom input.");
    }

    public void Send(InputEvent ev)
    {
        if (ev.Kind == -18)
        {
            ZoomWheel(ev.Value,ev.Code != 0);
            return;
        }
        if (ev.Kind == -12)
        {
            int delta = zoom.Update(ev.Value);
            if (delta != 0) ZoomWheel(delta,ev.Code != 0);
            return;
        }
        var n = new NativeInput();
        if (ev.Kind == -8)
        {
            n.type = 1;
            n.scan = checked((ushort)ev.Code);
            n.keyFlags = 0x0004u | (ev.Value == 0 ? 2u : 0); // KEYEVENTF_UNICODE
        }
        else if (ev.Kind is -2 or -14)
        {
            n.x = ev.Code;
            n.y = ev.Value;
            n.mouseFlags = ev.Kind == -14 ? 0x8001u : 1u; // ABSOLUTE | MOVE, or relative MOVE
        }
        else if (ev.Kind is -3 or -4)
        {
            n.data = ev.Value;
            n.mouseFlags = ev.Kind == -3 ? 0x0800u : 0x1000u;
        }
        else if (ev.Code < 0)
        {
            n.mouseFlags = (ev.Code switch { -5 => 2u, -6 => 8u, -7 => 32u, _ => throw new InvalidDataException() })
                << (ev.Value == 1 ? 0 : 1);
        }
        else
        {
            n.type = 1;
            n.vk = (ushort)ev.Code;
            uint scan = MapVirtualKeyW(n.vk, 4);
            n.scan = (ushort)(scan & 0xff);
            n.keyFlags = (ev.Value == 0 ? 2u : 0) | ((scan >> 8) == 0xe0 ? 1u : 0);
        }
        if (SendInput(1, ref n, Marshal.SizeOf<NativeInput>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows refused input. Check the target application's privilege level.");
    }
}
