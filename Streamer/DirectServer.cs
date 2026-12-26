using System.ComponentModel;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Avtl;

internal sealed class DirectFrameClock
{
    private long newest, lastSubmission;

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
internal sealed class DirectServer(BeamExchange exchange, string ffmpeg, string encoder, Action<string> notice,
    Func<int,int,byte[]> waitingImage,Func<int> adapterChoice)
{
    private const string Lib = "beam_server_core";
    [StructLayout(LayoutKind.Sequential)]
    private struct Target { public uint renderWidth, renderHeight, width, height; }
    [DllImport(Lib)] private static extern void alvr_initialize_environment(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string settings,[MarshalAs(UnmanagedType.LPUTF8Str)] string logs);
    [DllImport(Lib)] private static extern void alvr_initialize_logging(nint log,nint crash);
    [DllImport(Lib)] private static extern Target alvr_initialize();
    [DllImport(Lib)] private static extern void alvr_start_connection();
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
    [DllImport(Lib)] private static extern void alvr_report_present(long stamp,long offset);
    [DllImport(Lib)] private static extern void alvr_report_composed(long stamp,long offset);
    private readonly float[] data = new float[416], sample = new float[26*7];
    private readonly ulong[] ids = new ulong[3];
    private readonly Dictionary<ulong,int> buttons = new();
    private int width,height,hz,mbps,requestIdr;
    private long latest;
    private bool connected, calibrated;

    public static void Initialize(string directory)
    {
        Directory.CreateDirectory(directory);
        alvr_initialize_environment(directory,directory);
        alvr_initialize_logging(0,0);
        alvr_initialize();
    }

    public static void Shutdown() => alvr_shutdown();

    public void Run(CancellationToken stop)
    {
        ids[0] = alvr_path_to_id("/user/head");
        ids[1] = alvr_path_to_id("/user/hand/left");
        ids[2] = alvr_path_to_id("/user/hand/right");
        void Button(string path,int offset) => buttons[alvr_path_to_id("/user/hand/"+path)] = offset;
        Button("left/input/trigger/value",407);
        Button("right/input/trigger/value",408);
        Button("right/input/thumbstick/x",409);
        Button("right/input/thumbstick/y",410);
        Button("right/input/thumbstick/touch",411);
        Button("left/input/menu/click",412);
        Button("left/input/system/click",412);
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

    private void Track(long stamp)
    {
        if (!alvr_get_device_motion(ids[0],stamp,sample)) return;
        Array.Copy(sample,data,7);
        int mask = 0;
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

    private void Encode(CancellationToken token)
    {
        byte[] image = new byte[width*height*8], idle = waitingImage(width,height);
        long last = 0;
        var clock = new DirectFrameClock();
        bool waiting = true;
        notice("Direct connected. Waiting for a stereo application.");
        void Send(long stamp,byte[] bytes,bool idr,byte[]? config)
        {
            if (token.IsCancellationRequested) return;
            if (config != null) alvr_set_video_config_nals(0,config,config.Length);
            alvr_send_video_nal(stamp,bytes,bytes.Length,idr);
        }
        DirectNvenc? opened = null;
        DirectGpu? adapter = null;
        int choice = adapterChoice();
        if (encoder == "auto" || choice != 0)
        {
            try
            {
                adapter = DirectGpu.Select(DirectGpu.Available(),choice,card => {
                    if (card.Codec != "NVENC") return DirectEncoder.Probe(ffmpeg,card,width*2,height,hz,mbps);
                    opened = DirectNvenc.TryOpen(width*2,height,hz,mbps,card.Index);
                    return opened != null;
                });
            }
            catch (IOException ex) { notice(ex.Message); return; }
        }
        using var native = opened;
        string codec = adapter?.Codec ?? (encoder == "auto" ? "h264_mf" : encoder);
        using var process = native == null ? new DirectEncoder(ffmpeg,width*2,height,hz,codec,Send,mbps,adapter?.Index ?? -1) : null;
        exchange.Share(native?.Share() ?? 0);
        bool wasWaiting = true, wasGpu = false;
        int target = mbps*1_000_000, encoderFps = hz;
        bool rateFailed = false;
        void Report() => notice($"Direct stereo · {width*2}×{height} · {hz} Hz · {codec}{(wasGpu ? " GPU" : "")} " +
            $"{adapter?.Name} · {target/1e6:0.#} Mbps target" + (rateFailed ? " (rate change rejected)" : ""));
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
            alvr_report_composed(stamp,0);
            bool report = !waiting && (wasWaiting || gpu != wasGpu);
            var pixels = waiting ? idle : image;
            if (native != null)
            {
                if (!waiting && alvr_get_dynamic_encoder_params(out var update) &&
                    float.IsFinite(update.bitrate) && float.IsFinite(update.framerate))
                {
                    int requested = (int)Math.Clamp(update.bitrate,5_000_000f,200_000_000f);
                    int fps = (int)Math.Clamp(MathF.Round(update.framerate),1,hz);
                    if (requested != target || fps != encoderFps)
                    {
                        rateFailed = !native.SetRate(requested,fps);
                        if (!rateFailed) { target = requested; encoderFps = fps; }
                        report = true;
                    }
                }
                bool idr = Interlocked.Exchange(ref requestIdr,0) != 0 || waiting != wasWaiting;
                native.Submit(stamp,gpu ? null : pixels,idr,Send);
            }
            else process!.Submit(stamp,pixels,token);
            exchange.Fallback.Frame(waiting,Environment.TickCount64);
            wasWaiting = waiting;
            wasGpu = gpu;
            if (report) Report();
        }
    }
}
