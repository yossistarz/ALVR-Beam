using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Avtl;

[SupportedOSPlatform("windows")]
internal sealed class DirectPacer(int hz) : IDisposable
{
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(nint security,nint name,uint flags,uint access);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer,ref long due,int period,nint callback,nint state,bool resume);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern uint WaitForSingleObject(SafeWaitHandle timer,uint timeout);

    // A private high-resolution timer avoids changing the system timer period.
    private readonly SafeWaitHandle timer = CreateWaitableTimerExW(0,0,2,0x100002);
    private readonly long interval = Stopwatch.Frequency / hz;
    private long previous;

    internal static long Delay(long interval,long elapsed) =>
        Math.Clamp(interval - elapsed,0,Math.Min(interval / 2,Stopwatch.Frequency * 6 / 1000));

    internal void Pace(bool enabled)
    {
        if (!enabled || timer.IsInvalid)
        {
            previous = 0;
            return;
        }
        long now = Stopwatch.GetTimestamp();
        long delay = previous == 0 ? 0 : Delay(interval,now - previous);
        // Leave half a millisecond for Windows to dispatch the wake-up;
        // a sub-millisecond timer request can otherwise add jitter of its own.
        long wait = delay - Stopwatch.Frequency / 2000;
        if (wait > 0)
        {
            long due = -(wait * TimeSpan.TicksPerSecond / Stopwatch.Frequency);
            if (SetWaitableTimer(timer,ref due,0,0,0,false)) WaitForSingleObject(timer,6);
        }
        // Anchor to the actual release, not an accumulating schedule after a stall.
        previous = Stopwatch.GetTimestamp();
    }

    public void Dispose() => timer.Dispose();
}

internal sealed class DirectFrameClock
{
    private long newest, lastSubmission;

    // H.264 user_data_unregistered, stripped before MediaCodec by waiting.rs.
    internal static byte[] MarkWaiting(byte[] frame) =>
        [0,0,0,1,6,5,16,.."ALVRBeamIdleV001"u8,0x80,..frame];

    // The first real image can be older than the last waiting card. Stop advancing
    // the card immediately so even a multi-frame GPU readback can catch up.
    internal bool CanShowCard(long pose,long lastSent,long submitted,long now)
    {
        if (submitted > newest)
        {
            newest = submitted;
            lastSubmission = now;
        }
        return pose > lastSent && (newest == 0 || now - lastSubmission > 350);
    }
}

[SupportedOSPlatform("windows")]
internal sealed class DirectServer(BeamExchange exchange, string? ffmpeg, string encoder, Action<string> notice,
    Func<int,int,byte[]> waitingImage,Func<int> adapterChoice,Func<bool> pacingEnabled,string encoderFile)
{
    private const string Lib = "beam_server_core";
    [StructLayout(LayoutKind.Sequential)]
    private struct Target { public uint renderWidth, renderHeight, width, height; }
    [DllImport(Lib)] private static extern void alvr_initialize_environment(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string settings,[MarshalAs(UnmanagedType.LPUTF8Str)] string logs);
    [DllImport(Lib)] private static extern void alvr_initialize_logging(nint log,nint crash);
    [DllImport(Lib)] private static extern Target alvr_initialize();
    [DllImport(Lib)] private static extern void alvr_start_connection();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte PacketSelector(uint address, int configured, byte udp, out int selected);
    [DllImport(Lib)] private static extern void beam_set_packet_selector(PacketSelector? selector);
    private static readonly PacketSelector SelectPacket = ChoosePacket;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte LinkPort(ushort previous, ushort next);
    [DllImport(Lib)] private static extern void beam_set_link_port(LinkPort? callback);
    private static readonly LinkPort SetLinkPort = RegisterMedia;
    private static Host? companion;

    private static byte RegisterMedia(ushort previous, ushort next)
    {
        try { return companion?.RegisterMedia?.Invoke(previous, next) == true ? (byte)1 : (byte)0; }
        catch (Exception) { return 0; } // Never unwind through the native connection thread.
    }

    private static byte ChoosePacket(uint address, int configured, byte udp, out int selected)
    {
        selected = configured;
        try
        {
            var peer = new System.Net.IPAddress(new byte[] {
                (byte)(address >> 24), (byte)(address >> 16), (byte)(address >> 8), (byte)address });
            var host = companion;
            if (host == null) return 0;
            bool tunnel = host.IsTailnetPeer(peer);
            if (udp != 0) selected = host.Packets.Select(peer, configured);
            return tunnel ? (byte)1 : (byte)0;
        }
        catch (Exception) { return 0; } // Never unwind a managed exception into ALVR.
    }
    [DllImport(Lib)] private static extern void alvr_shutdown();
    [DllImport(Lib)] private static extern ulong beam_dimensions();
    [StructLayout(LayoutKind.Sequential)]
    private struct EncoderParams { public float bitrate,framerate; }
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool alvr_get_dynamic_encoder_params(out EncoderParams parameters);
    [DllImport(Lib)] private static extern ulong alvr_path_to_id([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool alvr_poll_event([Out] byte[] record,ulong timeout);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool alvr_get_device_motion(ulong id,long timestamp,[Out] float[] pose);
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool alvr_get_hand_skeleton(byte side,long timestamp,[Out] float[] joints);
    [DllImport(Lib)] private static extern ulong alvr_get_buttons(nint entries);
    [DllImport(Lib)] private static extern void alvr_set_video_config_nals(byte codec,byte[] data,int length);
    [DllImport(Lib)] private static extern void alvr_send_video_nal(long stamp,byte[] data,int length,[MarshalAs(UnmanagedType.I1)] bool idr);
    [DllImport(Lib)] private static extern void beam_store_depth_v2(long stamp,byte[] data,nuint size,ushort eyeWidth,ushort rows);
    [DllImport(Lib)] private static extern int beam_depth_percent();
    [DllImport(Lib)] [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool beam_depth_enabled();
    [DllImport(Lib)] private static extern void alvr_report_present(long stamp,long offset);
    [DllImport(Lib)] private static extern void alvr_report_composed(long stamp,long offset);
    private readonly float[] data = new float[416], sample = new float[26*7];
    private readonly ulong[] ids = new ulong[3];
    private ulong trackingId;
    private readonly Dictionary<ulong,int> buttons = new();
    private int width,height,hz,mbps,requestIdr;
    private long latest;
    private bool connected, calibrated;

    private static bool environmentReady;
    public static void Initialize(string directory)
    {
        // ALVR's process-wide filesystem layout and logger are write-once.
        if (!environmentReady)
        {
            Directory.CreateDirectory(directory);
            alvr_initialize_environment(directory,directory);
            alvr_initialize_logging(0,0);
            environmentReady = true;
        }
        alvr_initialize();
    }

    public static void Shutdown()
    {
        beam_set_packet_selector(null);
        beam_set_link_port(null);
        alvr_shutdown();
        companion = null;
    }

    public void Run(CancellationToken stop, Host host)
    {
        ids[0] = alvr_path_to_id("/user/head");
        ids[1] = alvr_path_to_id("/user/hand/left");
        ids[2] = alvr_path_to_id("/user/hand/right");
        trackingId = alvr_path_to_id("/avtl/head/tracking/v1");
        void Button(string path,int offset) => buttons[alvr_path_to_id("/user/hand/"+path)] = offset;
        Button("left/input/trigger/value",407);
        Button("right/input/trigger/value",408);
        Button("right/input/thumbstick/x",409);
        Button("right/input/thumbstick/y",410);
        Button("right/input/thumbstick/touch",411);
        Button("left/input/menu/click",412);
        Button("left/input/system/click",412);
        companion = host;
        beam_set_packet_selector(SelectPacket);
        beam_set_link_port(SetLinkPort);
        alvr_start_connection();
        byte[] record = new byte[128];
        CancellationTokenSource? stream = null;
        Task? video = null;
        void End()
        {
            connected = calibrated = false;
            stream?.Cancel();
            try { video?.GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException && stream?.IsCancellationRequested == true) { }
            stream?.Dispose();
            stream = null;
            video = null;
            Array.Clear(data);
            Interlocked.Exchange(ref latest,0);
            exchange.BeginSession();
        }
        try
        {
            while (!stop.IsCancellationRequested)
            {
                if (video?.IsFaulted == true) video.GetAwaiter().GetResult();
                if (!alvr_poll_event(record,10_000_000)) continue;
                // ALVR 20.14.1 AlvrEvent is repr(u8); variant payloads are naturally aligned.
                switch (record[0])
                {
                    case 0: // ClientConnected
                        End();
                        ulong size = beam_dimensions();
                        width = (ushort)size;
                        height = (ushort)(size >> 16);
                        hz = (ushort)(size >> 32);
                        mbps = (ushort)(size >> 48);
                        if (mbps is < 5 or > 200) mbps = 30;
                        if (width is < 32 or > 1920 || height is < 32 or > 2160 || hz is < 1 or > 240)
                            throw new InvalidDataException("Unsupported Direct video format.");
                        connected = true;
                        break;
                    case 1: End(); break;
                    case 4: // Two local eye poses and two signed FOVs
                        Buffer.BlockCopy(record,4,data,7*4,22*4);
                        calibrated = true;
                        break;
                    case 5 when connected && calibrated:
                        Track(BitConverter.ToInt64(record,8));
                        if (video == null && Interlocked.Read(ref latest) > 0)
                        {
                            stream = CancellationTokenSource.CreateLinkedTokenSource(stop);
                            var token = stream.Token;
                            video = Task.Run(() => Encode(token));
                        }
                        break;
                    case 6: ReadButtons(); break;
                    case 7: Interlocked.Exchange(ref requestIdr,1); break;
                    case 9 or 10: return;
                }
            }
        }
        finally { End(); }
    }

    private void ReadButtons()
    {
        int count = checked((int)alvr_get_buttons(0));
        if (count == 0) return;
        nint buffer = Marshal.AllocHGlobal(checked(count*16));
        try
        {
            alvr_get_buttons(buffer);
            for (int i=0; i<count; i++)
            {
                if (!buttons.TryGetValue((ulong)Marshal.ReadInt64(buffer,i*16),out int offset)) continue;
                data[offset] = offset >= 411 ? Marshal.ReadByte(buffer,i*16+8) :
                    BitConverter.Int32BitsToSingle(Marshal.ReadInt32(buffer,i*16+8));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static int TrackingFlags(long stamp, ReadOnlySpan<float> motion)
    {
        // ALVR's lookup may return a newer sample if the requested one expired.
        if (motion[5] != (stamp & 0xffffff) || motion[6] != ((stamp >> 24) & 0xffffff)) return 0;
        return motion[4] is 0x10 or 0x20 or 0x60 ? (int)motion[4] : 0;
    }

    private void Track(long stamp)
    {
        if (!alvr_get_device_motion(ids[0],stamp,sample)) return;
        Array.Copy(sample,data,7);
        int mask = alvr_get_device_motion(trackingId,stamp,sample) ? TrackingFlags(stamp,sample) : 0;
        for (byte i=0; i<2; i++)
        {
            if (alvr_get_hand_skeleton(i,stamp,sample))
            {
                CorrectAim(sample,i == 1);
                Array.Copy(sample,0,data,43+i*182,182);
                mask |= 4 << i;
            }
            else if (alvr_get_device_motion(ids[i+1],stamp,sample))
            {
                Array.Copy(sample,0,data,29+i*7,7);
                mask |= 1 << i;
            }
        }
        exchange.RequestDepth(beam_depth_enabled());
        exchange.Pose(stamp,width,height,hz,mask,data);
        Interlocked.Exchange(ref latest,stamp);
    }

    // The Beam sends a tracker root compensated for ALVR's default OpenVR hand offsets.
    internal static void CorrectAim(float[] hand,bool right)
    {
        float sign = right ? -1 : 1;
        var aim = new Quaternion(hand[0],hand[1],hand[2],hand[3]) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitY,-sign*MathF.PI/4) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ,-sign*MathF.PI/2);
        var delta = Vector3.Transform(new Vector3(sign*.04f,-.02f,-.13f),aim);
        hand[0]=aim.X; hand[1]=aim.Y; hand[2]=aim.Z; hand[3]=aim.W;
        hand[4]+=delta.X; hand[5]+=delta.Y; hand[6]+=delta.Z;
    }

    internal static int DepthDimension(int pixels,int percent) => (pixels*Math.Clamp(percent,5,100)+99)/100;

    // beam_rate rejects values outside the native Direct encoder's supported range.
    internal static int ImageRate(float requested) =>
        (int)Math.Clamp(MathF.Round(requested),5_000_000f,200_000_000f);

    internal static void SampleDepth(byte[] rgba,int width,int height,byte[] grid,int cols,int rows)
    {
        // Same nearest-surface reduction as the GPU, with the flip applied by
        // FFmpeg and NVENC to bottom-up CPU colour frames.
        for (int y=0;y<rows;y++)
        {
            int row0 = (height - 1 - (4*y+1)*height/(4*rows))*width*4;
            int row1 = (height - 1 - (4*y+3)*height/(4*rows))*width*4;
            for (int x=0;x<cols;x++)
            {
                int a = ((4*x+1)*width/(4*cols))*4+3;
                int b = ((4*x+3)*width/(4*cols))*4+3;
                grid[y*cols+x] = Math.Max(Math.Max(rgba[row0+a],rgba[row0+b]),
                    Math.Max(rgba[row1+a],rgba[row1+b]));
            }
        }
    }

    private void Encode(CancellationToken token)
    {
        byte[] image = new byte[width*height*8], idle = waitingImage(width,height);
        long last = 0;
        var clock = new DirectFrameClock();
        bool waiting = true;
        byte[] depth = [];
        int depthWidth = 0, depthHeight = 0;
        void Store(long stamp) => beam_store_depth_v2(stamp,depth,(nuint)depth.Length,(ushort)depthWidth,(ushort)depthHeight);
        DirectNvenc? depthReader = null;
        notice("Direct connected. Waiting for a stereo application.");
        void Send(long stamp,byte[] bytes,bool idr,byte[]? config)
        {
            if (token.IsCancellationRequested) return;
            if (depthReader != null && depthReader.ReadDepth(depth))
                Store(stamp);
            if (config != null) alvr_set_video_config_nals(0,config,config.Length);
            alvr_send_video_nal(stamp,bytes,bytes.Length,idr);
        }
        void SendWaiting(long stamp,byte[] bytes,bool idr,byte[]? config) =>
            Send(stamp,DirectFrameClock.MarkWaiting(bytes),idr,config);
        DirectNvenc? opened = null;
        DirectGpu? adapter = null;
        bool arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        string encoderLog = Path.ChangeExtension(encoderFile,"log");
        void Diagnostic(string status,bool start=false)
        {
            if (!arm) return;
            try
            {
                using var log = new StreamWriter(encoderLog,append:!start);
                log.WriteLine($"{DateTime.UtcNow:O} {status}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        int choice = arm ? 0 : adapterChoice();
        var settings = DirectEncoderSettings.Load(encoderFile);
        // Explicit DXGI selections take precedence over unpinned FFmpeg backends.
        string backend = choice != 0 ? "auto" : encoder == "auto" ? settings.Backend : encoder;
        bool armAuto = false;
        if (arm)
        {
            // Probe the live pipe: a short lavfi test can flush successfully
            // on exit while the actual encoder buffers more than six frames.
            (backend,armAuto) = DirectEncoder.ArmBackend(backend);
            Diagnostic($"ARM64 Direct, {(armAuto ? "Auto" : backend)}, {width*2}x{height}, {hz} Hz",true);
        }
        if (backend is "auto" or "native")
        {
            try
            {
                adapter = DirectGpu.Select(DirectGpu.Available(),choice,card => {
                    if (card.Codec != "NVENC")
                        return backend != "native" && ffmpeg != null && DirectEncoder.Probe(ffmpeg,card,width*2,height,hz,mbps);
                    opened = DirectNvenc.TryOpen(width*2,height,hz,mbps,card.Index,settings.Preset,settings.SpatialAQ);
                    return opened != null;
                });
                if (backend == "native" && opened == null)
                    throw new IOException("Native NVENC unavailable. Choose Auto or lower the encoder preset and reconnect.");
            }
            catch (IOException ex) { notice(ex.Message); return; }
        }
        using var native = opened;
        using var pacer = new DirectPacer(hz);
        string codec = adapter?.Codec ?? (backend == "auto" ? "h264_mf" : backend);
        if (native == null && ffmpeg == null)
        {
            notice("This encoder needs FFmpeg. Choose native NVENC or put ffmpeg.exe beside the Streamer and restart.");
            return;
        }
        using var process = native == null ? new DirectEncoder.FixedRate(ffmpeg!,width*2,height,hz,codec,Send,
            adapter?.Index ?? -1,armAuto,arm ? message => Diagnostic(message) : null) : null;
        exchange.Share(native?.Share() ?? 0);
        bool wasWaiting = true, wasGpu = false;
        int target = mbps*1_000_000, encoderFps = hz;
        bool rateFailed = false;
        string quality = native == null ? "" : $" P{settings.Preset} AQ {settings.SpatialAQ}";
        void Report() => notice($"Direct stereo · {width*2}×{height} · {hz} Hz · {codec}{quality}{(wasGpu ? " GPU" : "")} " +
            $"{adapter?.Name} · {target/1e6:0.#} Mbps colour" + (rateFailed ? " (rate change rejected)" : ""));
        long consumed = 0;
        while (!token.IsCancellationRequested)
        {
            // Always release a submitted texture, even when a newer idle frame won the race.
            long key = exchange.GpuStamp;
            if (key > consumed && native != null && native.Receive(key)) consumed = key;
            long pose = Interlocked.Read(ref latest);
            bool showCard = clock.CanShowCard(pose,last,Math.Max(key,exchange.ImageStamp),Environment.TickCount64);
            bool gpu = consumed > last;
            long stamp = gpu ? consumed : exchange.ReadImage(image,last);
            if (stamp > 0)
            {
                waiting = false;
            }
            else if (showCard)
            {
                if (!waiting) notice("Direct connected. Waiting for a stereo application.");
                waiting = true;
                stamp = pose;
            }
            if (stamp <= last) { exchange.WaitForFrame(wasGpu); continue; }
            last = stamp;
            alvr_report_present(stamp,0);
            // NVENC emits one complete frame synchronously; the GPU readback can
            // run during encoding. FFmpeg can emit later, so cache by stamp now.
            depthReader = null;
            if (!waiting && exchange.HasDepth(stamp))
            {
                int percent = beam_depth_percent();
                depthWidth = DepthDimension(width,percent);
                depthHeight = DepthDimension(height,percent);
                if (depth.Length != 2*depthWidth*depthHeight)
                    depth = new byte[2*depthWidth*depthHeight];
                if (gpu)
                {
                    if (native!.CaptureDepth(depthWidth,depthHeight)) depthReader = native;
                }
                else
                {
                    SampleDepth(image,width*2,height,depth,2*depthWidth,depthHeight);
                    Store(stamp);
                }
            }
            // Receive has released the shared texture. Never hold Unity's GPU mutex while pacing.
            pacer.Pace(!waiting && pacingEnabled());
            if (token.IsCancellationRequested) break;
            alvr_report_composed(stamp,0);
            bool report = !waiting && (wasWaiting || gpu != wasGpu);
            var pixels = waiting ? idle : image;
            if (native != null)
            {
                if (!waiting && alvr_get_dynamic_encoder_params(out var update) &&
                    float.IsFinite(update.bitrate) && float.IsFinite(update.framerate))
                {
                    int requested = ImageRate(update.bitrate);
                    int fps = (int)Math.Clamp(MathF.Round(update.framerate),1,hz);
                    if (requested != target || fps != encoderFps)
                    {
                        rateFailed = !native.SetRate(requested,fps);
                        if (!rateFailed) { target = requested; encoderFps = fps; }
                        report = true;
                    }
                }
                bool idr = Interlocked.Exchange(ref requestIdr,0) != 0 || waiting != wasWaiting;
                native.Submit(stamp,gpu ? null : pixels,idr,waiting ? SendWaiting : Send);
            }
            else
            {
                process!.Submit(stamp,pixels,token,target,waiting);
                if (codec != process.Codec)
                {
                    codec = process.Codec;
                    notice("Hardware H.264 stopped. Switched to x264 CPU encoding.");
                    report = true;
                }
            }
            exchange.Fallback.Frame(waiting,Environment.TickCount64);
            wasWaiting = waiting;
            wasGpu = gpu;
            if (report) Report();
        }
    }
}
