using System.IO.MemoryMappedFiles;
using System.Diagnostics;
using System.Numerics;
using Xunit;

namespace Avtl;

public class DirectTests
{
    [Theory]
    [InlineData("auto")]
    [InlineData("native")]
    [InlineData("h264_nvenc")]
    public void ArmDirectUsesMediaFoundationInsteadOfLoadingNvenc(string saved)
    {
        Assert.Equal(("h264_mf",true),DirectEncoder.ArmBackend(saved));
    }

    [Theory]
    [InlineData("h264_mf")]
    [InlineData("libx264")]
    public void ArmDirectRespectsExplicitEncoderWithoutProbing(string encoder)
    {
        Assert.Equal((encoder,false),DirectEncoder.ArmBackend(encoder));
    }

    [Fact]
    public void ArmAutoRetriesTheLiveFrameOnCpuAfterHardwarePipeExits()
    {
        string? exe = Environment.GetEnvironmentVariable("BEAM_TEST_FFMPEG");
        if (string.IsNullOrEmpty(exe) || !OperatingSystem.IsWindows()) return;
        var frames = new List<(long stamp,bool key,int config)>();
        var diagnostics = new List<string>();
        var pixels = new byte[1280*720*4];
        using (var pipe = new DirectEncoder.FixedRate(exe,1280,720,60,"h264_mf",
            (stamp,_,key,config) => frames.Add((stamp,key,config?.Length ?? 0)),-1,true,diagnostics.Add))
        {
            pipe.Submit(1,pixels,CancellationToken.None,10_000_000);
            if (pipe.Codec == "h264_mf")
            {
                // EOF makes only this test's FFmpeg process exit, without killing a live Streamer.
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic;
                var worker = typeof(DirectEncoder.FixedRate).GetField("current",flags)!.GetValue(pipe);
                var child = (Process)typeof(DirectEncoder).GetField("process",flags)!.GetValue(worker)!;
                child.StandardInput.Close();
                Assert.True(child.WaitForExit(5000));
            }
            for (int i=2;i<=10;i++) pipe.Submit(i,pixels,CancellationToken.None,10_000_000);
            Assert.Equal("libx264",pipe.Codec);
        }
        Assert.Single(diagnostics,s => s.StartsWith("Starting libx264"));
        Assert.Contains(diagnostics,s => s.StartsWith("libx264 first IDR"));
        Assert.DoesNotContain(diagnostics,s => s.Contains(exe));
        Assert.Equal(Enumerable.Range(2,9).Select(i => (long)i),frames.Where(f => f.stamp>=2).Select(f => f.stamp));
        Assert.True(frames.First().key && frames.First().config>0);
    }

    [Fact]
    public void PositionValidityIsScopedToTheExactHeadSample()
    {
        if (!OperatingSystem.IsWindows()) return;
        const long stamp = 0x123456789abcdef;
        float[] motion = [0,0,0,1,0x60,0xabcdef,0x456789];
        Assert.Equal(0x60,DirectServer.TrackingFlags(stamp,motion));
        Assert.Equal(0,DirectServer.TrackingFlags(stamp+1,motion));
        Assert.Equal(0,DirectServer.TrackingFlags(stamp+(1L<<24),motion));
        motion[4] = 0x20;
        Assert.Equal(0x20,DirectServer.TrackingFlags(stamp,motion));
        motion[4] = 0x10;
        Assert.Equal(0x10,DirectServer.TrackingFlags(stamp,motion));
        motion[4] = 0x50;
        Assert.Equal(0,DirectServer.TrackingFlags(stamp,motion));
    }

    [Fact]
    public void AutomaticPacketSizeRetestsEachConnectionAndRespectsTheSavedCeiling()
    {
        var sizing = new PacketSizing();
        var beam = System.Net.IPAddress.Parse("192.0.2.4");
        int limit = 1248, outliers = 0;
        Task<bool> Probe(System.Net.IPAddress peer, int size)
        {
            Assert.Equal(beam, peer);
            return Task.FromResult(size <= limit || size == 1400 && ++outliers == 1);
        }
        Assert.Equal(1248, sizing.Select(beam, 1400, Probe));
        limit = 1400;
        Assert.Equal(1400, sizing.Select(beam, 1400, Probe));
        Assert.Equal(1152, sizing.Select(beam, 1152, Probe));
        limit = 0;
        Assert.Equal(1200, sizing.Select(beam, 1400, Probe));
        sizing.Automatic = false;
        Assert.Equal(1400, sizing.Select(beam, 1400, (_, _) => throw new Exception("Unexpected probe")));
    }

    [Fact]
    public void PortableFFmpegWorksWithoutPathAndRespectsExplicitOverride()
    {
        var folder = Directory.CreateTempSubdirectory();
        var bin = folder.CreateSubdirectory(Path.Combine("FFmpeg", "bin"));
        var bundled = Path.Combine(bin.FullName, "ffmpeg.exe");
        var configured = Path.Combine(folder.FullName, "custom.exe");
        try
        {
            File.WriteAllBytes(bundled, Array.Empty<byte>());
            Assert.Equal(bundled, DirectEncoder.FindFFmpeg(folder.FullName, null, null));
            Assert.Null(DirectEncoder.FindFFmpeg(folder.FullName, configured, null));
            File.WriteAllBytes(configured, Array.Empty<byte>());
            Assert.Equal(configured, DirectEncoder.FindFFmpeg(folder.FullName, configured, null));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(1_500_000,5_000_000)]
    [InlineData(24_750_000,24_750_000)]
    [InlineData(240_000_000,200_000_000)]
    public void AdaptiveImageRateStaysInsideDirectNvencLimits(int requested,int expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected,DirectServer.ImageRate(requested));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(72)]
    [InlineData(90)]
    public void FramePacingSmoothsBurstsWithoutAccumulatingDelayAfterStalls(int hz)
    {
        if (!OperatingSystem.IsWindows()) return;
        long ms = Stopwatch.Frequency / 1000, period = Stopwatch.Frequency / hz;
        long previous = 0;
        long Release(long arrival)
        {
            previous = arrival + DirectPacer.Delay(period,arrival - previous);
            return previous;
        }
        Assert.Equal(period,Release(period - 2*ms));
        Assert.Equal(2*period,Release(2*period - ms));
        Assert.Equal(5*period,Release(5*period));
        Assert.Equal(5*period + ms + Math.Min(6*ms,period/2),Release(5*period + ms));
        Assert.Equal(7*period,Release(7*period));
    }

    [Fact]
    public void LiveDirectPacingFollowsTheVideoSettingWithoutAffectingSteamVr()
    {
        using var direct = new Host(direct:true);
        using var steam = new Host();
        foreach (bool enabled in new[] { true, false })
        {
            var data = new {
                client_connections = new { beam = new { current_ip = "127.0.0.1", trusted = true, connection_state = "Streaming" } },
                session_settings = new { video = new { enforce_server_frame_pacing = enabled } }
            };
            var message = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { event_type = new { id = "Session", data } });
            Assert.Null(direct.Handle(message));
            Assert.Equal(enabled,direct.DirectPacing);
            Assert.Null(steam.Handle(message));
            Assert.False(steam.DirectPacing);
        }
    }

    [Fact]
    public void FallbackOnlyLaunchesOncePerSustainedGapAndCancelsOnAppReturn()
    {
        var fallback = new DirectAppFallback();
        Assert.Equal(0,fallback.Claim(5000));
        fallback.Frame(true,5000);
        Assert.Equal(0,fallback.Claim(5000 + DirectAppFallback.GraceMs - 1));
        fallback.Frame(false,6000);
        Assert.Equal(0,fallback.Claim(10000));
        fallback.Frame(true,10100);
        fallback.Frame(true,11000);
        long ticket = fallback.Claim(10100 + DirectAppFallback.GraceMs);
        Assert.True(fallback.StillWaiting(ticket));
        Assert.Equal(0,fallback.Claim(30000));
        fallback.Frame(false,30100);
        Assert.False(fallback.StillWaiting(ticket));
        fallback.Frame(true,31000);
        Assert.NotEqual(0,fallback.Claim(35000));
        fallback.Reset();
        Assert.Equal(0,fallback.Claim(45000));
    }

    [Fact]
    public void ManualLaunchAndDisconnectSuppressPendingFallback()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var host = new BeamExchange(true,@"Local\BeamTest." + Guid.NewGuid().ToString("N"));
        host.Publish(true);
        host.Fallback.Frame(true,100);
        host.Fallback.ManualStart();
        Assert.Equal(0,host.Fallback.Claim(4000));
        host.BeginSession();
        host.Fallback.Frame(true,5000);
        long ticket = host.Fallback.Claim(9000);
        Assert.True(host.Fallback.StillWaiting(ticket));
        host.Publish(false);
        Assert.False(host.Fallback.StillWaiting(ticket));
        host.Publish(true);
        Assert.Equal(0,host.Fallback.Claim(15000));
    }

    [Fact]
    public void WaitingCardFollowsEachNewPoseUntilTheFirstDelayedApplicationFrame()
    {
        var clock = new DirectFrameClock();
        Assert.True(clock.CanShowCard(100,0,0,0));
        Assert.False(clock.CanShowCard(100,100,0,5));
        Assert.True(clock.CanShowCard(116,100,0,16));
        Assert.False(clock.CanShowCard(132,116,84,32));
        Assert.False(clock.CanShowCard(148,116,100,48));
        Assert.False(clock.CanShowCard(180,116,132,80));
        Assert.False(clock.CanShowCard(196,132,132,96));
        Assert.True(clock.CanShowCard(548,132,132,448));
        Assert.False(clock.CanShowCard(564,548,516,464));
    }

    [Fact]
    public void AutoUsesPerformanceOrderButManualNeverFallsThrough()
    {
        var intel = new DirectGpu(0,0x8086,"Intel");
        var amd = new DirectGpu(2,0x1002,"AMD");
        var nvidia = new DirectGpu(1,0x10de,"NVIDIA");
        DirectGpu[] ranked = [amd,nvidia,intel];
        Assert.Equal(amd,DirectGpu.Select(ranked,0,_ => true));
        Assert.Equal(nvidia,DirectGpu.Select(ranked,0,c => c != amd));
        Assert.Equal(intel,DirectGpu.Select(ranked,intel.Setting,_ => true));
        Assert.Throws<IOException>(() => DirectGpu.Select(ranked,amd.Setting,c => c != amd));
        Assert.Throws<IOException>(() => DirectGpu.Select(ranked,99,_ => true));
        Assert.Null(DirectGpu.Select(ranked,0,_ => false));
        Assert.Contains("child_device=0,",DirectEncoder.Options(intel.Codec,intel.Index).Device);
        Assert.Contains("d3d11va=gpu:2",DirectEncoder.Options(amd.Codec,amd.Index).Device);
    }

    private static void DeleteBatchDirectory(DirectoryInfo directory)
    {
        // cmd.exe can still own its working directory briefly after writing the completion marker.
        var wait = Stopwatch.StartNew();
        while (true)
        {
            try { directory.Delete(); return; }
            catch (IOException e) when ((e.HResult & 0xffff) == 32 && wait.ElapsedMilliseconds < 2000)
            {
                Thread.Sleep(20);
            }
        }
    }

    [Fact]
    public void ActiveBatchDoesNotKeepTheCompanionsHandlesOpen()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("Beam isolated ");
        var file = Path.Combine(directory.FullName,"wait.bat");
        var held = Path.Combine(directory.FullName,"session.lock");
        var ready = Path.Combine(directory.FullName,"ready");
        var done = Path.Combine(directory.FullName,"done");
        try
        {
            File.WriteAllText(file,"@echo off\r\n>ready echo ready\r\n" +
                "powershell.exe -NoProfile -NonInteractive -Command \"Start-Sleep -Milliseconds 750\"\r\n>done echo done\r\n");
            var app = new DirectAppSettings(file,true);
            using (File.Open(held,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Inheritable))
            {
                Assert.True(app.Start());
                Assert.True(SpinWait.SpinUntil(() => File.Exists(ready),5000));
            }
            Assert.False(app.Start());
            using var reopened = File.Open(held,FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        }
        finally
        {
            SpinWait.SpinUntil(() => File.Exists(done),5000);
            File.Delete(file);
            File.Delete(held);
            File.Delete(ready);
            File.Delete(done);
            DeleteBatchDirectory(directory);
        }
    }

    [Fact]
    public void DirectBatchUsesTheSelectedPathAndWorkingDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("Beam launch & test ");
        var file = Path.Combine(directory.FullName,"Start %PATH% ! test.BAT");
        var marker = Path.Combine(directory.FullName,"started.txt");
        var config = Path.Combine(directory.FullName,"config.json");
        try
        {
            File.WriteAllText(file,"@echo off\r\n>started.txt echo running\r\n");
            new DirectAppSettings(file,true).Save(config);
            var app = DirectAppSettings.Load(config);
            Assert.True(app.Enabled);
            Assert.False(app.Start(() => false));
            Assert.False(File.Exists(marker));
            Assert.True(app.Start());
            Assert.True(SpinWait.SpinUntil(() => File.Exists(marker) && new FileInfo(marker).Length > 0,5000));
            Assert.Equal("running",File.ReadAllText(marker).Trim());
        }
        finally
        {
            File.Delete(marker);
            File.Delete(config);
            File.Delete(file);
            DeleteBatchDirectory(directory);
        }
    }

    [Fact]
    public void LaunchRequiresAnExplicitLocalAppAndDoesNotDuplicateARunningProcess()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        try
        {
            Assert.False(DirectAppSettings.Load(path).Enabled);
            foreach (var file in new[] { "relative.exe", @"C:\app.cmd", @"\\host\share\app.exe", @"C:\AVTL.Streamer.exe" })
                Assert.Throws<InvalidDataException>(() => new DirectAppSettings(file,true).Save(path));
            var selected = new DirectAppSettings(Environment.ProcessPath);
            selected.Save(path);
            Assert.False(DirectAppSettings.Load(path).Enabled);
            var enabled = selected with { Enabled = true };
            enabled.Save(path);
            Assert.Equal(enabled,DirectAppSettings.Load(path));
            Assert.False(enabled.Start());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void PresenceAndImagesAreScopedToOneLiveSession()
    {
        if (!OperatingSystem.IsWindows()) return;
        string name = @"Local\BeamTest." + Guid.NewGuid().ToString("N");
        using var host = new BeamExchange(true,name);
        using var map = MemoryMappedFile.OpenExisting(name);
        using var view = map.CreateViewAccessor();
        host.Publish(true);
        Assert.Equal(3,view.ReadInt32(8));
        host.SetAirRay(unchecked((int)0xc0000010));
        Assert.Equal(unchecked((int)0xc0000010),view.ReadInt32(2264));
        host.SetAirRay(null);
        Assert.Equal(0L,view.ReadInt64(2264));
        Assert.False(host.TryTurn(96,-48));
        view.Write(2240,view.ReadInt64(16));
        view.Write(2248,Environment.TickCount64);
        Assert.True(host.TryTurn(96,-48));
        Assert.True(host.TryTurn(-24,-12));
        Assert.Equal(72,view.ReadInt32(2260));
        Assert.Equal(-60,view.ReadInt32(2256));
        view.Write(2248,Environment.TickCount64-201);
        Assert.False(host.TryTurn(10,20));
        host.SetWearing(true);
        host.Publish(true);
        Assert.Equal(15,view.ReadInt32(8));
        host.SetWearing(false);
        host.Publish(true);
        Assert.Equal(7,view.ReadInt32(8));
        var tracking = new float[416];
        using var poseReady = EventWaitHandle.OpenExisting(name + ".PoseReady");
        Assert.False(poseReady.WaitOne(0));
        tracking[3] = 1;
        tracking[408] = .75f;
        host.Pose(234,64,64,60,2,tracking);
        Assert.True(poseReady.WaitOne(0));
        Assert.Equal(234,view.ReadInt64(40));
        Assert.Equal(.75f,view.ReadSingle(72+408*4));
        var buffer = new byte[64*64*8];
        view.Write(2048,1);
        view.Write(2056,234L);
        view.Write(2064,view.ReadInt64(16));
        view.Write(2072,buffer.Length);
        view.Write(4096,(byte)42);
        Assert.Equal(0,host.ReadImage(buffer,0));
        view.Write(2048,2);
        Assert.Equal(234,host.ReadImage(buffer,0));
        Assert.Equal(42,buffer[0]);
        Assert.Equal(0,host.ReadImage(buffer,234));
        host.Publish(false);
        Assert.Equal(2,view.ReadInt32(8));
        Assert.Equal(0,host.ReadImage(buffer,0));
        host.Share(1234);
        view.Write(2088,235L);
        Assert.Equal(235,host.GpuStamp);
        Assert.Equal(0,view.ReadInt64(2096));
        host.RequestDepth(true);
        Assert.Equal(view.ReadInt64(16),view.ReadInt64(2096));
        Assert.False(host.HasDepth(235));
        view.Write(2104,235L);
        Assert.True(host.HasDepth(235));
        Assert.False(host.HasDepth(234));
        host.BeginSession();
        Assert.Equal(0,view.ReadInt64(2256));
        Assert.False(host.TryTurn(1,1));
        Assert.False(host.HasDepth(235));
        Assert.Equal(0,view.ReadInt64(2096));
        host.Publish(true);
        Assert.Equal(3,view.ReadInt32(8));
        Assert.Equal(0,host.GpuStamp);
        Assert.Equal(0,view.ReadInt64(2080));
        Assert.Equal(0,host.ReadImage(buffer,0));
    }

    [Fact]
    public void CpuDepthUsesBothEyesAndTheSameVerticalFlipAsVideo()
    {
        if (!OperatingSystem.IsWindows()) return;
        var rgba = new byte[384 * 108 * 4];
        for (int y=0;y<108;y++)
            for (int x=0;x<384;x++)
                rgba[(384*y+x)*4+3] = (byte)((x < 192 ? 10 : 100) + (y < 54 ? 1 : 2));
        var grid = new byte[192 * 54];
        DirectServer.SampleDepth(rgba,384,108,grid,192,54);
        Assert.Equal(12,grid[95]);
        Assert.Equal(102,grid[96]);
        Assert.Equal(11,grid[^192]);
        Assert.Equal(101,grid[^1]);
    }

    [Fact]
    public void PercentageDepthPreservesThinEdgesAndEyeSeparation()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(960,DirectServer.DepthDimension(1920,50));
        Assert.Equal(544,DirectServer.DepthDimension(1088,50));
        Assert.Equal(711,DirectServer.DepthDimension(1920,37));
        Assert.Equal(403,DirectServer.DepthDimension(1088,37));
        var rgba = new byte[4*2*4];
        rgba[3] = 64;
        rgba[^1] = 32;
        var half = new byte[2];
        DirectServer.SampleDepth(rgba,4,2,half,2,1);
        Assert.Equal(new byte[]{64,32},half);
        var full = new byte[8];
        DirectServer.SampleDepth(rgba,4,2,full,4,2);
        Assert.Equal(new byte[]{0,0,0,32,64,0,0,0},full);
    }

    [Fact]
    public void SplitAnnexBPacketsKeepConfigAndSlicesTogether()
    {
        var frames = new List<(byte[] data,bool idr,byte[]? config)>();
        var parser = new AccessUnits((d,i,c) => frames.Add((d,i,c)));
        byte[] config = [0,0,0,1,103,17,0,0,1,104,32];
        byte[] a = [0,0,0,1,9,16,..config,0,0,0,1,6,88,0,0,1,101,34,0,0,1,101,56];
        byte[] b = [0,0,1,9,48,0,0,1,65,123];
        foreach (byte x in a.Concat(b)) parser.Feed([x]);
        Assert.Single(frames);
        parser.Emit();
        Assert.Equal(config,frames[0].config);
        Assert.True(frames[0].idr);
        Assert.False(frames[1].idr);
        Assert.Equal(b,frames[1].data);
    }

    [Fact]
    public void BothHandOffsetsRoundTrip()
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (bool right in new[] {true,false})
        {
            float sign = right ? -1 : 1;
            var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ,sign*MathF.PI/2) *
                Quaternion.CreateFromAxisAngle(Vector3.UnitY,sign*MathF.PI/4);
            float[] root = [q.X,q.Y,q.Z,q.W,-sign*.04f,.02f,.13f];
            DirectServer.CorrectAim(root,right);
            Assert.True(root.Take(3).Concat(root.Skip(4)).All(v => Math.Abs(v)<.00001f));
            Assert.True(Math.Abs(root[3]-1) < .00001f);
        }
    }

    [Fact]
    public void DirectEncoderPreferencesApplyOnReloadAndRejectUnknownOptions()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file,"""{"Backend":"native","Preset":4,"SpatialAQ":8}""");
            Assert.Equal(new DirectEncoderSettings("native",4,8),DirectEncoderSettings.Load(file));
            File.WriteAllText(file,"""{"Backend":"libx264","Preset":1,"SpatialAQ":0}""");
            Assert.Equal("libx264",DirectEncoderSettings.Load(file).Backend);
            foreach (string invalid in new[] {
                """{"Backend":"unknown","Preset":4,"SpatialAQ":8}""",
                """{"Backend":"auto","Preset":8,"SpatialAQ":8}""",
                """{"Backend":"native","Preset":4,"SpatialAQ":16}""",
                "{"
            })
            {
                File.WriteAllText(file,invalid);
                Assert.Equal(new DirectEncoderSettings(),DirectEncoderSettings.Load(file));
            }
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(1,0)]
    [InlineData(1,8)]
    [InlineData(4,8)]
    [InlineData(7,15)]
    public async Task NativeEncoderEmitsEachFrameImmediatelyAndHonorsKeyframeRequests(int preset,int aq)
    {
        if (Environment.GetEnvironmentVariable("BEAM_TEST_NVENC") != "1") return;
        var gpu = DirectGpu.Available().First(g => g.Codec == "NVENC");
        using var encoder = DirectNvenc.TryOpen(3840,1088,60,30,gpu.Index,preset,aq);
        Assert.NotNull(encoder);
        Assert.NotEqual(0,encoder.Share());
        Assert.False(encoder.Receive(1234));
        var image = new byte[3840*1088*4];
        long received = 0;
        using var stream = new MemoryStream();
        for (int i = 1; i <= 12; i++)
        {
            if (i == 4) Assert.True(encoder.SetRate(15_000_000,60));
            if (i == 9) Assert.True(encoder.SetRate(30_000_000,60));
            encoder.Submit(i,image,i == 7,(stamp,data,key,config) => {
                received = stamp;
                Assert.True(data.Length > 10);
                Assert.Equal(i is 1 or 7,key);
                Assert.Equal(key,config?.Length > 8);
                stream.Write(data);
            });
            Assert.Equal(i,received);
        }
        string? ffmpeg = Environment.GetEnvironmentVariable("BEAM_TEST_FFMPEG");
        if (string.IsNullOrEmpty(ffmpeg) || aq == 0) return;
        using var trace = Process.Start(new ProcessStartInfo(ffmpeg,
            "-nostdin -hide_banner -f h264 -i pipe:0 -c:v copy -bsf:v trace_headers -f null -")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardError = true
        });
        Assert.NotNull(trace);
        var output = trace.StandardError.ReadToEndAsync();
        stream.Position = 0;
        stream.CopyTo(trace.StandardInput.BaseStream);
        trace.StandardInput.Close();
        Assert.True(trace.WaitForExit(10000));
        Assert.Equal(0,trace.ExitCode);
        var headers = await output;
        // Check the actual PPS both before and after the live rate change.
        foreach (var field in new[] { "chroma_qp_index_offset", "second_chroma_qp_index_offset" })
        {
            var values = System.Text.RegularExpressions.Regex.Matches(headers, $@"\b{field}\s+\S+\s+= (-?\d+)");
            Assert.True(values.Count >= 2);
            Assert.All(values, value => Assert.Equal(field.StartsWith("second") ? "-6" : "-12", value.Groups[1].Value));
        }
    }

    [Fact]
    public void DirectEncoderProducesDecodableConfigAndOrderedTimestamps()
    {
        string? exe = Environment.GetEnvironmentVariable("BEAM_TEST_FFMPEG");
        if (string.IsNullOrEmpty(exe)) return;
        var results = new List<(long stamp,bool key,int size,int config,bool waiting)>();
        var pixels = new byte[3840*1088*4];
        string codec = Environment.GetEnvironmentVariable("ALVR_BEAM_ENCODER") ?? "h264_mf";
        DirectGpu? gpu = null;
        if (codec is "h264_amf" or "h264_qsv")
        {
            gpu = DirectGpu.Available().First(card => card.Codec == codec);
            Assert.True(DirectEncoder.Probe(exe,gpu,3840,1088,60,30));
        }
        using (var encoder = new DirectEncoder(exe,3840,1088,60,codec,
            (t,data,key,config) => results.Add((t,key,data.Length,config?.Length ?? 0,
                data.AsSpan().StartsWith("\0\0\0\u0001\u0006\u0005\u0010ALVRBeamIdleV001"u8))),30_000_000,gpu?.Index ?? -1))
        {
            for (int i=1; i<=35; i++)
            {
                pixels[i*10] = 255;
                encoder.Submit(i,pixels,CancellationToken.None,waiting:i<=3 || i==29);
            }
        }
        Assert.Equal(Enumerable.Range(1,35).Select(i => (long)i),results.Select(r => r.stamp));
        Assert.Equal(new long[]{1,2,3,29},results.Where(r=>r.waiting).Select(r=>r.stamp));
        Assert.True(results[0].key && results[0].config > 8);
        Assert.True(results.Count(r => r.key) >= 2);
        Assert.All(results,r => Assert.True(r.size > 10));
    }
}
