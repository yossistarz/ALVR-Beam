using System.IO.MemoryMappedFiles;
using System.Numerics;
using Xunit;

namespace Avtl;

public class DirectTests
{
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
            directory.Delete();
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
            directory.Delete();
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
        host.BeginSession();
        host.Publish(true);
        Assert.Equal(3,view.ReadInt32(8));
        Assert.Equal(0,host.GpuStamp);
        Assert.Equal(0,view.ReadInt64(2080));
        Assert.Equal(0,host.ReadImage(buffer,0));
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
    public void NativeEncoderEmitsEachFrameImmediatelyAndHonorsKeyframeRequests()
    {
        if (Environment.GetEnvironmentVariable("BEAM_TEST_NVENC") != "1") return;
        var gpu = DirectGpu.Available().First(g => g.Codec == "NVENC");
        using var encoder = DirectNvenc.TryOpen(3840,1088,60,30,gpu.Index);
        Assert.NotNull(encoder);
        Assert.NotEqual(0,encoder.Share());
        Assert.False(encoder.Receive(1234));
        var image = new byte[3840*1088*4];
        long received = 0;
        for (int i = 1; i <= 12; i++)
        {
            if (i == 4) Assert.True(encoder.SetRate(15_000_000,60));
            if (i == 9) Assert.True(encoder.SetRate(30_000_000,60));
            encoder.Submit(i,image,i == 7,(stamp,data,key,config) => {
                received = stamp;
                Assert.True(data.Length > 10);
                Assert.Equal(i is 1 or 7,key);
                Assert.Equal(key,config?.Length > 8);
            });
            Assert.Equal(i,received);
        }
    }

    [Fact]
    public void DirectEncoderProducesDecodableConfigAndOrderedTimestamps()
    {
        string? exe = Environment.GetEnvironmentVariable("BEAM_TEST_FFMPEG");
        if (string.IsNullOrEmpty(exe)) return;
        var results = new List<(long stamp,bool key,int size,int config)>();
        var pixels = new byte[3840*1088*4];
        string codec = Environment.GetEnvironmentVariable("ALVR_BEAM_ENCODER") ?? "h264_mf";
        DirectGpu? gpu = null;
        if (codec is "h264_amf" or "h264_qsv")
        {
            gpu = DirectGpu.Available().First(card => card.Codec == codec);
            Assert.True(DirectEncoder.Probe(exe,gpu,3840,1088,60,30));
        }
        using (var encoder = new DirectEncoder(exe,3840,1088,60,codec,
            (t,data,key,config) => results.Add((t,key,data.Length,config?.Length ?? 0)),30,gpu?.Index ?? -1))
        {
            for (int i=1; i<=35; i++)
            {
                pixels[i*10] = 255;
                encoder.Submit(i,pixels,CancellationToken.None);
            }
        }
        Assert.Equal(Enumerable.Range(1,35).Select(i => (long)i),results.Select(r => r.stamp));
        Assert.True(results[0].key && results[0].config > 8);
        Assert.True(results.Count(r => r.key) >= 2);
        Assert.All(results,r => Assert.True(r.size > 10));
    }
}
