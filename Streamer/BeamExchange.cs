using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;

namespace Avtl;

// Same-user, local Windows session. The SDK reads status/pose and writes the latest stereo frame.
[SupportedOSPlatform("windows")]
internal sealed class BeamExchange : IDisposable
{
    internal const int Pixels = 4096, Capacity = Pixels + 3840 * 2160 * 4;
    private readonly MemoryMappedFile map;
    private readonly MemoryMappedViewAccessor view;
    private readonly EventWaitHandle? ready, poseReady;
    private long generation;
    private int sequence;
    private volatile bool streaming;
    private int worn;
    private readonly object turns = new();
    private bool disposed;
    internal DirectAppFallback Fallback { get; } = new();
    public bool Direct { get; }
    public string WearingText => Volatile.Read(ref worn) switch {
        4 => "Glasses off", 12 => "Glasses worn", _ => "Wear state unknown"
    };

    internal BeamExchange(bool direct, string name = @"Local\ALVRBeam.v1")
    {
        Direct = direct;
        map = MemoryMappedFile.CreateOrOpen(name,Capacity,MemoryMappedFileAccess.ReadWrite);
        view = map.CreateViewAccessor(0,Capacity);
        if (direct)
        {
            ready = new EventWaitHandle(false,EventResetMode.AutoReset,name + ".GpuReady");
            poseReady = new EventWaitHandle(false,EventResetMode.AutoReset,name + ".PoseReady");
        }
        BeginSession();
        Publish(false);
    }

    public void SetWearing(bool? state) => Volatile.Write(ref worn,state == null ? 0 : state.Value ? 12 : 4);

    public void Publish(bool live)
    {
        if (!live) Fallback.Reset();
        if (!live && streaming) SetWearing(null);
        streaming = live;
        view.Write(8,(live ? 1 : 0) | (Direct ? 2 : 0) | (live ? Volatile.Read(ref worn) : 0));
        view.Write(0,Environment.TickCount64);
    }

    public void BeginSession()
    {
        Fallback.Reset();
        generation = Random.Shared.NextInt64(1,long.MaxValue);
        view.Write(2240,0L);
        view.Write(2248,0L);
        view.Write(2256,0L);
        view.Write(2264,0L);
        view.Write(2080,0L);
        view.Write(2088,0L);
        for (int i=0;i<16;i++) view.Write(2104+i*8,0L);
        view.Write(2096,0L);
        view.Write(40,0L);
        view.Write(2056,0L);
        view.Write(16,generation);
    }

    internal void Share(nint texture) => view.Write(2080,(long)texture);

    // One atomic, expiring snapshot: uptime (ms) and the authenticated Air ray.
    internal void SetAirRay(int? sample)
    {
        lock (turns)
        {
            if (disposed || !Direct) return;
            view.Write(2264, streaming && sample.HasValue ?
                (Environment.TickCount64 << 32) | (uint)sample.Value : 0L);
        }
    }
    // An active producer leases angular deltas. Cumulative axes preserve
    // multiple TLS input samples between Unity frames, including wraparound.
    internal bool TryTurn(int x, int y)
    {
        lock (turns)
        {
            if (disposed || !Direct || !streaming || view.ReadInt64(2240) != generation ||
                Environment.TickCount64 - view.ReadInt64(2248) is < 0 or > 200) return false;
            long previous = view.ReadInt64(2256);
            view.Write(2256, unchecked(((long)((int)(previous >> 32) + x) << 32) | (uint)((int)previous + y)));
            return true;
        }
    }
    internal void RequestDepth(bool enabled) => view.Write(2096,Direct && enabled ? generation : 0L);
    internal long GpuStamp => view.ReadInt64(2088);
    internal bool HasDepth(long stamp)
    {
        if (!Direct || stamp <= 0) return false;
        for (int i=0;i<16;i++)
            if (view.ReadInt64(2104+i*8) == stamp) return true;
        return false;
    }
    internal long ImageStamp => view.ReadInt64(2064) == generation ? view.ReadInt64(2056) : 0;
    internal void WaitForFrame(bool gpu) => ready!.WaitOne(gpu ? 12 : 1);

    public void Pose(long stamp, int width, int height, int hz, int mask, float[] data)
    {
        view.Write(32,++sequence);
        Thread.MemoryBarrier();
        view.Write(40,stamp);
        view.Write(48,Environment.TickCount64);
        view.Write(56,width);
        view.Write(60,height);
        view.Write(64,hz);
        view.Write(68,mask);
        view.WriteArray(72,data,0,416);
        Thread.MemoryBarrier();
        view.Write(32,++sequence);
        poseReady?.Set();
    }

    public long ReadImage(byte[] image, long last)
    {
        int seq = view.ReadInt32(2048);
        if (!streaming || (seq & 1) != 0) return 0;
        Thread.MemoryBarrier();
        long stamp = view.ReadInt64(2056);
        if (stamp <= last || view.ReadInt64(2064) != generation || image.Length != view.ReadInt32(2072)) return 0;
        view.ReadArray(Pixels,image,0,image.Length);
        Thread.MemoryBarrier();
        return seq == view.ReadInt32(2048) ? stamp : 0;
    }

    public void Dispose()
    {
        lock (turns) disposed = true;
        Share(0);
        view.Write(2096,0L);
        ready?.Dispose();
        poseReady?.Dispose();
        view.Write(8,0);
        view.Write(0,0L);
        view.Dispose();
        map.Dispose();
    }
}
