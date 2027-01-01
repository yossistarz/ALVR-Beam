using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Avtl;

// H.264 Annex B with access-unit delimiters. A pipe read can span multiple frames
// or split a start code. Only complete access units receive a pose timestamp.
internal sealed class AccessUnits(Action<byte[],bool,byte[]?> output)
{
    private readonly MemoryStream frame = new();
    private int zeros, headerStart = -1, configEnd;
    private bool idr, picture, started;

    internal void Feed(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            if (frame.Length >= 16 * 1024 * 1024) throw new InvalidDataException("Oversized Direct access unit.");
            if (headerStart >= 0)
            {
                int type = value & 31;
                if (type == 9)
                {
                    if (started)
                    {
                        int prefixSize = (int)frame.Length-headerStart;
                        frame.SetLength(headerStart);
                        Emit();
                        if (prefixSize == 4) frame.WriteByte(0);
                        frame.Write([0,0,1]);
                    }
                    started = true;
                }
                else if (type == 1 || type == 5)
                {
                    if (!picture) configEnd = headerStart;
                    picture = true;
                    idr |= type == 5;
                }
                headerStart = -1;
            }
            if (value == 1 && zeros >= 2) headerStart = (int)frame.Length - Math.Min(zeros,3);
            zeros = value == 0 ? zeros+1 : 0;
            frame.WriteByte(value);
        }
    }

    internal void Emit()
    {
        if (picture)
        {
            var bytes = frame.ToArray();
            byte[]? config = null;
            if (idr)
            {
                int first = Find(bytes,7,0), last = Find(bytes,8,first+1);
                if (first >= 0 && last > first && last < configEnd)
                {
                    int end = Find(bytes,-1,last+5);
                    config = bytes[first..(end > last ? end : configEnd)];
                }
            }
            output(bytes,idr,config);
        }
        frame.SetLength(0);
        idr = picture = false;
        configEnd = 0;
    }

    internal static int Find(byte[] bytes, int type, int start)
    {
        for (int i = Math.Max(2,start); i < bytes.Length-1; ++i)
            if (bytes[i] == 1 && bytes[i-1] == 0 && bytes[i-2] == 0 &&
                (type < 0 || (bytes[i+1] & 31) == type))
                return i >= 3 && bytes[i-3] == 0 ? i-3 : i-2;
        return -1;
    }
}

internal sealed record DirectGpu(int Index,int Vendor,string Name)
{
    [DllImport("beam_nvenc",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int beam_adapter(int rank,out int vendor,[Out] char[] name);

    // Direct reserves zero for Auto. Hardware indices are DXGI ordinals plus one.
    internal int Setting => Index+1;
    internal string Codec => Vendor switch { 0x10de => "NVENC", 0x1002 => "h264_amf", 0x8086 => "h264_qsv",
        _ => throw new NotSupportedException() };

    internal static List<DirectGpu> Available()
    {
        var result = new List<DirectGpu>();
        try
        {
            for (int rank=0; rank<64; rank++)
            {
                char[] name = new char[128];
                int index = beam_adapter(rank,out int vendor,name);
                if (index == -1) break;
                if (index >= 0 && vendor is 0x10de or 0x1002 or 0x8086)
                    result.Add(new DirectGpu(index,vendor,new string(name).TrimEnd('\0')));
            }
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException) { }
        return result;
    }

    internal static DirectGpu? Select(IEnumerable<DirectGpu> ranked,int choice,Func<DirectGpu,bool> usable)
    {
        foreach (var gpu in ranked)
            if ((choice == 0 || gpu.Setting == choice) && usable(gpu)) return gpu;
        if (choice != 0) throw new IOException("Selected encoding GPU unavailable. Choose Auto in Open ALVR and reconnect.");
        return null;
    }
}

internal sealed record DirectEncoderSettings(string Backend = "auto", int Preset = 1, int SpatialAQ = 0)
{
    internal static DirectEncoderSettings Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                var settings = JsonSerializer.Deserialize<DirectEncoderSettings>(File.ReadAllText(file));
                if (settings is { Backend: "auto" or "native" or "h264_mf" or "h264_nvenc" or "libx264",
                                  Preset: >= 1 and <= 7, SpatialAQ: >= 0 and <= 15 })
                    return settings;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return new();
    }
}

// The driver returns one complete access unit per call, including when the producer pauses.
internal sealed class DirectNvenc : IDisposable
{
    private const string Lib = "beam_nvenc";
    [DllImport(Lib)] private static extern nint beam_open(int width,int height,int fps,int mbps,int ordinal);
    [DllImport(Lib)] private static extern nint beam_open_configured(int width,int height,int fps,int mbps,
        int ordinal,int preset,int spatialAQ);
    [DllImport(Lib)] private static extern int beam_rate(nint handle,int bps,int fps);
    [DllImport(Lib)] private static extern nint beam_share(nint handle);
    [DllImport(Lib)] private static extern int beam_receive(nint handle,long stamp);
    [DllImport(Lib)] private static extern int beam_capture_depth_v2(nint handle,int width,int height);
    [DllImport(Lib)] private static extern int beam_read_depth(nint handle,[Out] byte[] bytes,int size);
    [DllImport(Lib)] private static extern void beam_close(nint handle);
    [DllImport(Lib)] private static extern int beam_encode(nint handle,byte[]? image,int size,int idr,
        [Out] byte[] packet,int capacity);
    private nint handle;
    private readonly byte[] buffer = new byte[4*1024*1024];

    private DirectNvenc(nint handle) => this.handle = handle;

    internal static DirectNvenc? TryOpen(int width,int height,int fps,int mbps = 30,int ordinal = -1,
        int preset = 1,int spatialAQ = 0)
    {
        try
        {
            nint handle = preset == 1 && spatialAQ == 0 ? beam_open(width,height,fps,mbps,ordinal) :
                beam_open_configured(width,height,fps,mbps,ordinal,preset,spatialAQ);
            return handle == 0 ? null : new DirectNvenc(handle);
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    internal nint Share() => beam_share(handle);
    internal bool Receive(long stamp) => beam_receive(handle,stamp) == 1;
    internal bool CaptureDepth(int width,int height) => beam_capture_depth_v2(handle,width,height) == 1;
    internal bool ReadDepth(byte[] bytes) => beam_read_depth(handle,bytes,bytes.Length) == 1;
    internal bool SetRate(int bps,int fps) => beam_rate(handle,bps,fps) == 1;

    internal void Submit(long stamp,byte[]? image,bool keyframe,Action<long,byte[],bool,byte[]?> output)
    {
        ObjectDisposedException.ThrowIf(handle == 0,this);
        int size = beam_encode(handle,image,image?.Length ?? 0,keyframe ? 1 : 0,buffer,buffer.Length);
        if (size <= 0) throw new IOException($"NVENC failed ({size}).");
        var packet = buffer[..size];
        int idr = AccessUnits.Find(packet,5,0);
        byte[]? config = null;
        if (idr >= 0)
        {
            int start = AccessUnits.Find(packet,7,0), pps = AccessUnits.Find(packet,8,start+1);
            if (start < 0 || pps <= start || pps >= idr) throw new InvalidDataException("Missing NVENC configuration.");
            config = packet[start..AccessUnits.Find(packet,-1,pps+5)];
        }
        output(stamp,packet,idr >= 0,config);
    }

    public void Dispose()
    {
        if (handle != 0) beam_close(handle);
        handle = 0;
    }
}

internal sealed class DirectEncoder : IDisposable
{
    internal static string? FindFFmpeg(string folder, string? configured, string? path)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.IsPathFullyQualified(configured) && File.Exists(configured) ? configured : null;
        return new[] { folder, Path.Combine(folder, "FFmpeg", "bin") }
            .Concat((path ?? "").Split(Path.PathSeparator)).Where(Path.IsPathFullyQualified)
            .Select(p => Path.Combine(p, "ffmpeg.exe")).FirstOrDefault(File.Exists);
    }

    // A pipe encoder cannot be reconfigured in place. Drain the old stream
    // before the next IDR so queued stamps and their depth remain paired.
    internal sealed class FixedRate(string executable,int width,int height,int fps,string encoder,
        Action<long,byte[],bool,byte[]?> output,int adapter, bool allowCpuFallback=false,
        Action<string>? diagnostic=null) : IDisposable
    {
        private DirectEncoder? current;
        private int bitrate;
        internal string Codec { get; private set; } = encoder;

        public void Submit(long stamp,byte[] rgba,CancellationToken token,int bps,bool waiting=false)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (current == null || bitrate != bps)
                    {
                        current?.Dispose();
                        current = null;
                        diagnostic?.Invoke($"Starting {Codec}, {width}x{height}, {fps} Hz, {bps} bps");
                        current = new DirectEncoder(executable,width,height,fps,Codec,output,bps,adapter,diagnostic);
                        bitrate = bps;
                    }
                    current.Submit(stamp,rgba,token,waiting);
                    return;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or System.ComponentModel.Win32Exception)
                {
                    var failed = current;
                    current = null;
                    failed?.Abort();
                    token.ThrowIfCancellationRequested();
                    diagnostic?.Invoke($"{Codec} failed: {failed?.Failure ?? "launch error"} (0x{ex.HResult:X8})");
                    if (!allowCpuFallback || Codec != "h264_mf") throw;
                    // The new encoder starts with its own SPS, PPS and IDR. Never
                    // replay queued stamps from a failed asynchronous hardware pipe.
                    Codec = "libx264";
                }
            }
        }

        public void Dispose() => current?.Dispose();
    }

    private readonly Process process;
    private readonly ConcurrentQueue<(long stamp,bool waiting)> stamps = new();
    private readonly SemaphoreSlim slots = new(6,6);
    private readonly Task reader;
    private readonly Task<string> errors;
    private readonly int startupTimeout;
    private bool closed;
    private string failure = "pipe failure";
    private volatile bool aborted;
    internal string Failure => failure;

    internal static (string Device,string Filter,string Codec) Options(string encoder,int adapter)
    {
        return encoder switch {
            "h264_amf" when adapter >= 0 => ($"-init_hw_device d3d11va=gpu:{adapter} -filter_hw_device gpu",
                "vflip,format=nv12,hwupload","h264_amf -usage ultralowlatency -quality speed"),
            "h264_qsv" when adapter >= 0 => ($"-init_hw_device qsv=gpu:hw,child_device={adapter},child_device_type=d3d11va -filter_hw_device gpu",
                "vflip,format=nv12,hwupload=extra_hw_frames=8","h264_qsv -preset veryfast -async_depth 1 -look_ahead 0"),
            "h264_mf" => ("","vflip","h264_mf -hw_encoding 1 -scenario display_remoting -pix_fmt nv12"),
            "h264_nvenc" => ("","vflip","h264_nvenc -preset p1 -tune ull -zerolatency 1 -pix_fmt nv12"),
            "libx264" => ("","vflip","libx264 -preset ultrafast -tune zerolatency -pix_fmt yuv420p"),
            _ => throw new ArgumentException("Unknown Direct encoder.")
        };
    }

    internal static (string Codec,bool RetryOnCpu) ArmBackend(string requested)
    {
        // A profile carried over from an NVIDIA PC must not select an x64 plug-in.
        return requested is "h264_mf" or "libx264" ? (requested,false) : ("h264_mf",true);
    }

    internal static bool Probe(string executable,DirectGpu gpu,int width,int height,int fps,int mbps)
    {
        var (device,filter,codec) = Options(gpu.Codec,gpu.Index);
        using var probe = Process.Start(new ProcessStartInfo(executable,
            $"-nostdin -loglevel error {device} -f lavfi -i color=s={width}x{height}:r={fps} " +
            $"-frames:v 3 -vf {filter} -c:v {codec} -bf 0 -b:v {mbps}M -bsf:v h264_metadata=aud=insert -f null -") {
            UseShellExecute = false, CreateNoWindow = true
        });
        if (probe == null) return false;
        if (probe.WaitForExit(4000)) return probe.ExitCode == 0;
        probe.Kill();
        return false;
    }

    public DirectEncoder(string executable, int width, int height, int fps, string encoder,
        Action<long,byte[],bool,byte[]?> output,int bps = 30_000_000,int adapter = -1,Action<string>? diagnostic=null)
    {
        var (device,filter,codec) = Options(encoder,adapter);
        startupTimeout = diagnostic != null && encoder == "h264_mf" ? 1000 : 3000;
        if (encoder == "h264_mf" && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            codec += " -flags +low_delay";
        var info = new ProcessStartInfo(executable,
            $"-nostdin -loglevel error {device} -probesize 32 -analyzeduration 0 -filter_threads 2 -f rawvideo -pixel_format rgba -video_size {width}x{height} -framerate {fps} " +
            $"-i pipe:0 -an -vf {filter} -c:v {codec} -bf 0 -g {Math.Max(1,fps/2)} -b:v {bps} " +
            "-bsf:v h264_metadata=aud=insert -flush_packets 1 -f h264 pipe:1") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        process = Process.Start(info) ?? throw new IOException("Cannot start FFmpeg.");
        errors = process.StandardError.ReadToEndAsync();
        reader = Task.Run(async () => {
            bool first = true;
            var parser = new AccessUnits((bytes,idr,config) => {
                if (aborted) return;
                if (!stamps.TryDequeue(out var submitted)) throw new InvalidDataException("Direct frame timing mismatch.");
                slots.Release();
                if (first && diagnostic != null)
                {
                    first = false;
                    if (!idr || config == null)
                    {
                        failure = "missing initial IDR or decoder configuration";
                        throw new InvalidDataException("Encoder did not provide an initial H.264 keyframe and configuration.");
                    }
                    diagnostic($"{encoder} first IDR and decoder configuration received");
                }
                output(submitted.stamp,submitted.waiting ? DirectFrameClock.MarkWaiting(bytes) : bytes,idr,config);
            });
            byte[] buffer = new byte[64 * 1024];
            int count;
            while ((count = await process.StandardOutput.BaseStream.ReadAsync(buffer)) > 0)
                parser.Feed(buffer.AsSpan(0,count));
            parser.Emit();
        });
    }

    public void Submit(long stamp, byte[] rgba, CancellationToken token, bool waiting=false)
    {
        if (reader.IsFaulted) reader.GetAwaiter().GetResult();
        if (process.HasExited) throw new IOException($"Direct encoder exited ({process.ExitCode}).");
        // Backpressure the producer instead of building a queue of obsolete desktop frames.
        if (!slots.Wait(startupTimeout,token))
        {
            failure = "no low-latency H.264 output";
            throw new IOException("Encoder is not emitting low-latency H.264 frames.");
        }
        stamps.Enqueue((stamp,waiting));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancel.CancelAfter(startupTimeout);
        using var timeout = cancel.Token.Register(() => { failure = "input write timeout"; Stop(); });
        process.StandardInput.BaseStream.Write(rgba);
    }

    private void Abort()
    {
        if (closed) return;
        aborted = true;
        if (process.HasExited) failure = $"exit {process.ExitCode}";
        Stop();
        try { Dispose(); }
        catch (Exception e) when (e is IOException or InvalidDataException) { }
        // FFmpeg can include local paths and command arguments. Report only
        // recognized categories, not its stderr or the source exception text.
        if (errors.IsCompletedSuccessfully)
            foreach (var reason in new[] { "unknown encoder", "not supported", "invalid argument",
                "error initializing", "error while opening encoder", "no device", "invalid data" })
                if (errors.Result.Contains(reason,StringComparison.OrdinalIgnoreCase))
                {
                    failure += ", " + reason;
                    break;
                }
    }

    private void Stop()
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        try
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(2000)) Stop();
            reader.GetAwaiter().GetResult();
        }
        finally { Stop(); process.Dispose(); slots.Dispose(); }
    }
}
