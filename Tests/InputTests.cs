using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace Avtl;

public class InputTests
{
    private static readonly Performance Timing = new(72, 76, 40);

    [Fact]
    public void RevokeOneSavedInputWithoutAffectingAnother()
    {
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var server = new InputServer(_ => false, () => throw new InvalidOperationException(), path, _ => {});
        try
        {
            byte[] other = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(path,[.. RandomNumberGenerator.GetBytes(32), .. other]);
            var ids = server.SavedIds();
            server.Forget(ids[0]);
            Assert.Equal(other,File.ReadAllBytes(path));
            Assert.Equal(ids[1],Assert.Single(server.SavedIds()));
            server.Forget(ids[1]);
            Assert.False(server.Paired);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void MeasureModeKeepsBatchesIntactAndScoresWithoutMovingAhead()
    {
        var events = new List<InputEvent>();
        var stats = new List<string>();
        using var receiver = new PcInput(events.Add,stats.Add);
        for (int t = 0; t < 180; t += 8)
        {
            receiver.Motion(0x10002,[.. Event(t,-2 << 16 | 2), .. Event(t+4,-4 << 16 | 3)],Timing);
            Assert.Equal(new InputEvent(-2,-6,5),events[^1]);
        }
        int count = events.Count;
        receiver.StopMotion(false);
        Assert.Equal(count,events.Count);
        Assert.Contains("Measure only",stats[0]);
        Assert.Throws<InvalidDataException>(() => receiver.Motion(0x10002, Event(1,1),Timing));
        foreach (int header in new[] {0x10000,0x10041,0x50001,0x2010001})
            Assert.Throws<InvalidDataException>(() => PcInput.MotionBytes(header));
    }

    [Fact]
    public void SteadyMovementGetsBoundedLeadAndStopsSettleTheOriginalCounts()
    {
        int Run(int mode, Performance? timing)
        {
            var prediction = new MousePrediction();
            var actual = new System.Numerics.Vector2(8,0);
            int total = 0, peak = 0;
            for (int n = 0; n < 60; n++)
            {
                prediction.Sample(unchecked((uint)(n*8-160)),actual);
                var move = prediction.Apply(actual,mode,timing);
                total += (int)move.X;
                Assert.Equal(0,move.Y);
                if (n < 3) Assert.Equal(actual,move);
                int lead = total - (n+1)*8;
                Assert.InRange(lead,0,12);
                peak = Math.Max(peak,lead);
            }
            Assert.Equal(480,total+prediction.Settle(24).X);
            Assert.Equal(System.Numerics.Vector2.Zero,prediction.Settle(24));
            return peak;
        }
        Assert.Equal(0,Run(MousePrediction.Strong,null));
        Assert.Equal(0,Run(MousePrediction.Measure,Timing));
        int light = Run(MousePrediction.Light,Timing);
        int balanced = Run(MousePrediction.Balanced,Timing);
        int strong = Run(MousePrediction.Strong,Timing);
        Assert.True(light > 0 && light < balanced && balanced < strong);
        Assert.True(Run(MousePrediction.Strong,new(72,20,40)) < strong);
    }

    [Fact]
    public void ReversalsClicksAndDragNeverKeepAnOutstandingPrediction()
    {
        var history = new List<InputEvent>();
        using var pc = new PcInput(history.Add);
        int X() => history.Where(e => e.Kind == -2).Sum(e => e.Code);
        void Move(int t, int dx) => pc.Motion(0x40001,Event(t,dx << 16),Timing);
        for (int i = 0; i < 40; i++) Move(i*8,6);
        Assert.True(X() > 240);
        Move(320,-5);
        Assert.Equal(235,X());
        for (int i = 1; i <= 40; i++) Move(320+i*8,-6);
        Assert.True(X() < -5);
        pc.Receive(Event(-5,1));
        Assert.Equal(-5,X());
        Assert.Equal(new InputEvent(1,-5,1),history[^1]);
        for (int i = 1; i <= 40; i++) {
            Move(640+i*8,7);
            Assert.Equal(-5+i*7,X());
        }
        pc.Receive(Event(-5,0));
        for (int i = 1; i <= 40; i++) Move(960+i*8,7);
        Assert.True(X() > 555);
        int before = X();
        pc.Receive(Event(-1,0));
        pc.StopMotion(false);
        Assert.Equal(before,X());
    }

    static byte[] Event(int kind, int value)
    {
        var packet = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(packet, kind);
        BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(4), value);
        return packet;
    }

    [Fact]
    public void CommittedTextPreservesRtlAndSurrogatePairsWithoutHoldingKeys()
    {
        var events = new List<InputEvent>();
        using var receiver = new PcInput(events.Add);
        receiver.Receive(Event(-8, 0x05e9));
        receiver.Receive(Event(-8, 0x1f600));
        receiver.Receive(Event(-1, 0));
        Assert.Equal(new InputEvent[] {
            new(-8, 0x05e9, 1), new(-8, 0x05e9, 0),
            new(-8, 0xd83d, 1), new(-8, 0xd83d, 0), new(-8, 0xde00, 1), new(-8, 0xde00, 0)
        }, events);
        foreach (int invalid in new[] { -1, 0, 0xd800, 0x110000 })
            Assert.Throws<InvalidDataException>(() => receiver.Receive(Event(-8, invalid)));
    }

    [Fact]
    public void WinShortcutReleasesOnBackgroundAndDoesNotStickOnResume()
    {
        var events = new List<InputEvent>();
        using var receiver = new PcInput(events.Add);
        receiver.Receive(Event(117, 1));
        receiver.Receive(Event(33, 1));
        receiver.Receive(Event(33, 0));
        receiver.Receive(Event(-1, 0));
        receiver.Receive(Event(117, 0));
        receiver.Receive(Event(118, 1));
        receiver.Receive(Event(118, 0));
        Assert.Equal(new InputEvent[] {
            new(1, 0x5b, 1), new(1, 'E', 1), new(1, 'E', 0), new(1, 0x5b, 0),
            new(1, 0x5c, 1), new(1, 0x5c, 0)
        }, events);
    }

    [Fact]
    public void MouseMovementAndFocusLossReleaseOnlyForwardedControls()
    {
        var input = new List<InputEvent>();
        using var receiver = new PcInput(input.Add);
        receiver.Receive(Event(-2, (-9 << 16) | 17));
        receiver.Receive(Event(-3, -120));
        receiver.Receive(Event(113, 1));
        receiver.Receive(Event(-5, 1));
        receiver.Receive(Event(29, 0)); // no matching press
        receiver.Receive(Event(-1, 0));
        receiver.Receive(Event(-1, 0));
        Assert.Equal(new InputEvent(-2, -9, 17), input[0]);
        Assert.Equal(new InputEvent(-3, 0, -120), input[1]);
        Assert.Contains(new InputEvent(1, 0xa2, 0), input);
        Assert.Contains(new InputEvent(1, -5, 0), input);
        Assert.Equal(6, input.Count);
        Assert.Throws<InvalidDataException>(() => receiver.Receive(Event(-9, 1)));
    }

    [Fact]
    public void ZoomEndsOnFocusLossAndDoesNotConsumeHeldCtrl()
    {
        var events = new List<InputEvent>();
        using var pc = new PcInput(events.Add);
        pc.Receive(Event(113,1));
        pc.Pinch(12000);
        pc.Pinch(0);
        pc.Pinch(0);
        pc.Receive(Event(21,1));
        pc.Receive(Event(21,0));
        pc.Receive(Event(113,0));
        pc.Pinch(8000);
        pc.Receive(Event(-1,0));
        Assert.Equal(new InputEvent[] {
            new(1,0xa2,1), new(-12,1,12000), new(-12,1,0),
            new(1,0x25,1), new(1,0x25,0), new(1,0xa2,0),
            new(-12,0,8000), new(-12,0,0)
        },events);
        foreach (int scale in new[] {-1,1,1249,40001,int.MaxValue})
            Assert.Throws<InvalidDataException>(() => pc.Pinch(scale));
        Assert.Throws<InvalidDataException>(() => pc.Receive(Event(-12,12000)));
    }

    [Fact]
    public void ZoomFallbackAccumulatesSmallChangesWithoutRepeatedWheelTicks()
    {
        double anchor = 10000;
        Assert.Equal(0,TouchpadZoom.WheelDelta(ref anchor,10500));
        Assert.Equal(120,TouchpadZoom.WheelDelta(ref anchor,11500));
        Assert.Equal(0,TouchpadZoom.WheelDelta(ref anchor,11500));
        Assert.Equal(-120,TouchpadZoom.WheelDelta(ref anchor,9800));
        Assert.Equal(-240,TouchpadZoom.WheelDelta(ref anchor,7900));
    }

    [Fact]
    public async Task MenuRequiresConsentOrSavedPairingButCannotEnableInput()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stop = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Menu test",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        using var temporary = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddDays(1));
        using var cert = X509CertificateLoader.LoadPkcs12(temporary.Export(X509ContentType.Pfx),"");
        var path = Path.Combine(Path.GetTempPath(),Path.GetRandomFileName());
        var server = new InputServer(_ => false, () => cert, path, _ => Assert.Fail("Input before streaming"));
        var secret = RandomNumberGenerator.GetBytes(32);
        var commands = new List<byte>();
        bool allow = false, defer = false;
        int prompts = 0;
        server.Menu.Approval += code =>
        {
            if (code == null) return;
            prompts++;
            Assert.Equal(Convert.ToHexString(SHA256.HashData([.. cert.RawData, .. secret]))[..12], code.Replace(" ",""));
            if (!defer) server.Menu.Decide(allow);
        };
        server.Menu.Request = (command, _) =>
        {
            commands.Add(command);
            return Task.FromResult(new PcMenuState { pc = "Office", direct = true, start = command });
        };
        var gate = new List<bool>();
        server.Menu.DirectGate = open => { gate.Add(open); return true; };
        async Task<int> Try(byte mode, byte[] identity, bool exercise = false, bool secure = false)
        {
            using var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint,stop);
            using var remote = await listener.AcceptTcpClientAsync(stop);
            var serve = server.Serve(remote,secure ? DirectLink.Proxy : IPAddress.Loopback,cert,stop);
            using var tls = new SslStream(client.GetStream(),false,(_,presented,_,_) =>
                presented != null && presented.GetRawCertData().SequenceEqual(cert.RawData));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost="localhost", ApplicationProtocols=[PcMenuServer.Protocol]
            },stop);
            Assert.Equal(PcMenuServer.Protocol,tls.NegotiatedApplicationProtocol);
            await tls.WriteAsync(new byte[] {mode}.Concat(identity).ToArray(),stop);
            if (mode == 1 && allow) await tls.WriteAsync(new byte[]{1},stop);
            if (defer)
            {
                await tls.ShutdownAsync();
                await serve.WaitAsync(TimeSpan.FromSeconds(2));
                return -1;
            }
            var ack = new byte[1];
            await tls.ReadExactlyAsync(ack,stop);
            if (exercise)
            {
                Assert.Equal(1,ack[0]);
                foreach (byte action in new byte[]{0,1,0,2})
                {
                    await tls.WriteAsync(new[]{action},stop);
                    var length = new byte[2];
                    await tls.ReadExactlyAsync(length,stop);
                    byte[] bytes = new byte[BinaryPrimitives.ReadUInt16BigEndian(length)];
                    await tls.ReadExactlyAsync(bytes,stop);
                    using var json = System.Text.Json.JsonDocument.Parse(bytes);
                    Assert.Equal(action,json.RootElement.GetProperty("reply").GetByte());
                    Assert.Equal("Office",json.RootElement.GetProperty("pc").GetString());
                }
                await tls.WriteAsync(new byte[]{255},stop);
            }
            await serve;
            return ack[0];
        }
        try
        {
            Assert.Equal(0,await Try(2,secret));
            Assert.Equal(0,await Try(1,secret));
            Assert.Empty(commands);
            allow = true;
            defer = true;
            Assert.Equal(-1,await Try(1,secret));
            defer = false;
            Assert.Empty(commands);
            Assert.Equal(1,await Try(1,secret,true));
            Assert.False(server.Paired);
            Assert.Equal(new byte[]{0,1,0,2},commands);
            File.WriteAllBytes(path,SHA256.HashData(secret));
            Assert.Equal(0,await Try(2,RandomNumberGenerator.GetBytes(32)));
            Assert.Equal(1,await Try(2,secret,true));
            Assert.Equal(3,prompts);
            Assert.Empty(gate);
            commands.Clear();
            Assert.Equal(0,await Try(2,RandomNumberGenerator.GetBytes(32),secure:true));
            Assert.Empty(gate);
            Assert.Equal(1,await Try(2,secret,true,true));
            Assert.Equal(new byte[]{0,1,0,0},commands);
            Assert.Equal(new[]{true,false},gate);
            if (Environment.GetEnvironmentVariable("AVTL_MENU_JAVA") is string java)
            {
                var folder = Directory.CreateTempSubdirectory();
                var saved = Path.Combine(folder.FullName, "avtl-input-" + Host.Identity(cert.RawData));
                try
                {
                    File.WriteAllBytes(saved, SHA256.HashData(cert.RawData).Concat(secret).ToArray());
                    var info = new System.Diagnostics.ProcessStartInfo(java) { UseShellExecute = false };
                    foreach (string arg in new[] { "-cp", Environment.GetEnvironmentVariable("AVTL_MENU_CLASSES")!,
                        "com.avtl.beam.PointerSources", "menu", folder.FullName, ((IPEndPoint)listener.LocalEndpoint).Port.ToString() })
                        info.ArgumentList.Add(arg);
                    commands.Clear();
                    using var peer = System.Diagnostics.Process.Start(info)!;
                    using var socket = await listener.AcceptTcpClientAsync(stop);
                    await server.Serve(socket,IPAddress.Loopback,cert,stop);
                    await peer.WaitForExitAsync(stop);
                    Assert.Equal(0,peer.ExitCode);
                    Assert.Equal(new byte[]{0,1}, commands);
                    Assert.Equal(3,prompts);
                }
                finally { File.Delete(saved); folder.Delete(); }
            }
            server.Forget();
            Assert.Equal(0,await Try(2,secret));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task TlsRequiresPairingAndReleasesInputOnConnectionLoss()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var stop = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=AVTL test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var temp = req.CreateSelfSigned(DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddDays(1));
        using var cert = X509CertificateLoader.LoadPkcs12(temp.Export(X509ContentType.Pfx), "");
        var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var events = new List<InputEvent>();
        var server = new InputServer(ip => ip.Equals(IPAddress.Loopback), () => cert, path, events.Add);
        var secret = RandomNumberGenerator.GetBytes(32);
        var expected = Convert.ToHexString(SHA256.HashData([.. cert.RawData, .. secret]))[..12];
        bool approve = false;
        server.Status += (message, pending) =>
        {
            if (!pending) return;
            Assert.Contains(expected, message.Replace(" ", ""));
            server.Decide(approve);
        };

        async Task<int> Exchange(byte mode, byte[] identity, bool press = false, bool history = false, bool zoom = false, bool wear = false, bool air = false, bool spatial = false, bool ray = false)
        {
            using var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, stop);
            using var remote = await listener.AcceptTcpClientAsync(stop);
            var serve = server.Serve(remote, IPAddress.Loopback, cert, stop);
            using var tls = new SslStream(client.GetStream(), false, (_, presented, _, _) =>
                presented != null && presented.GetRawCertData().SequenceEqual(cert.RawData));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost = "localhost", ApplicationProtocols = ray ? [InputServer.RayProtocol,InputServer.SpatialProtocol] :
                    spatial ? [InputServer.SpatialProtocol,InputServer.AirProtocol] :
                    air ? [InputServer.AirProtocol,InputServer.PresenceProtocol] :
                    wear ? [InputServer.PresenceProtocol,InputServer.ZoomProtocol] :
                    zoom ? [InputServer.ZoomProtocol,InputServer.MotionProtocol] :
                    history ? [InputServer.MotionProtocol] : null
            }, stop);
            byte[] hello = [mode, ..identity];
            await tls.WriteAsync(hello, stop);
            if (mode == 1 && approve) await tls.WriteAsync(new byte[] {1}, stop);
            var ack = new byte[1];
            await tls.ReadExactlyAsync(ack, stop);
            if (ray && ack[0] == 1)
            {
                Assert.Equal(InputServer.RayProtocol,tls.NegotiatedApplicationProtocol);
                await tls.WriteAsync(Event(-16,0x40000000),stop);
                await tls.WriteAsync(Event(-18,24),stop);
                await tls.WriteAsync(Event(-16,unchecked((int)0xc0000000)),stop);
                await tls.WriteAsync(Event(-17,0),stop);
                await tls.WriteAsync(Event(-16,1234),stop);
            }
            if (spatial && ack[0] == 1)
            {
                Assert.Equal(InputServer.SpatialProtocol,tls.NegotiatedApplicationProtocol);
                await tls.WriteAsync(Event(-15,(-96 << 16) | 48),stop);
            }
            if (air && ack[0] == 1)
            {
                Assert.Equal(InputServer.AirProtocol,tls.NegotiatedApplicationProtocol);
                await tls.WriteAsync(Event(-14,unchecked((int)0x80008000)),stop);
                await tls.WriteAsync(Event(-5,1),stop);
                await tls.WriteAsync(Event(-14,unchecked((int)0xffff0000)),stop);
            }
            if (wear && ack[0] == 1)
            {
                Assert.Equal(InputServer.PresenceProtocol,tls.NegotiatedApplicationProtocol);
                await tls.WriteAsync(Event(-13,1),stop);
                await tls.WriteAsync(Event(-13,2),stop);
                await tls.WriteAsync(Event(-13,0),stop);
                await tls.WriteAsync(Event(-13,1),stop);
            }
            if (history && ack[0] == 1)
            {
                Assert.Equal(zoom ? InputServer.ZoomProtocol : InputServer.MotionProtocol,tls.NegotiatedApplicationProtocol);
                byte[] data = [.. Event(-10,0x1010002), .. Event(55,3 << 16), .. Event(63,5 << 16),
                    .. Event(-11,0), .. Event(-2,0xffff)];
                await tls.WriteAsync(data.AsMemory(0,13),stop);
                await tls.WriteAsync(data.AsMemory(13),stop);
            }
            if (zoom && ack[0] == 1)
            {
                await tls.WriteAsync(Event(-12,13000),stop);
                await tls.WriteAsync(Event(-12,9000),stop);
                // Disconnect with both contacts still down.
            }
            if (press && ack[0] == 1)
            {
                var packet = Event(29, 1);
                await tls.WriteAsync(packet.AsMemory(0, 3), stop);
                await tls.WriteAsync(packet.AsMemory(3), stop);
            }
            await tls.ShutdownAsync();
            await serve;
            return ack[0];
        }

        try
        {
            Assert.Equal(0, await Exchange(2, secret));
            Assert.Equal(0, await Exchange(1, secret));
            Assert.False(server.Paired);
            approve = true;
            Assert.Equal(1, await Exchange(1, secret));
            var second = RandomNumberGenerator.GetBytes(32);
            expected = Convert.ToHexString(SHA256.HashData([.. cert.RawData, .. second]))[..12];
            approve = false;
            Assert.Equal(0, await Exchange(1, second));
            Assert.Equal(0, await Exchange(2, second));
            Assert.Equal(1, await Exchange(2, secret));
            approve = true;
            Assert.Equal(1, await Exchange(1, second));
            Assert.Equal(1, await Exchange(2, second));
            Assert.Equal(0, await Exchange(2, RandomNumberGenerator.GetBytes(32)));
            Assert.Empty(events);
            Assert.Equal(1, await Exchange(2, secret, true));
            Assert.Equal(new[] {new InputEvent(1, 'A', 1), new InputEvent(1, 'A', 0)}, events);
            events.Clear();
            Assert.Equal(1, await Exchange(2, secret, history:true));
            Assert.Equal(new[] {new InputEvent(-2,8,0), new InputEvent(-2,0,-1)},events);
            events.Clear();
            Assert.Equal(1, await Exchange(2, secret, history:true, zoom:true));
            Assert.Equal(new InputEvent[] {new(-2,8,0),new(-2,0,-1),new(-12,0,13000),
                new(-12,0,9000),new(-12,0,0)},events);
            var presence = new List<bool?>();
            server.Wearing += presence.Add;
            events.Clear();
            Assert.Equal(1, await Exchange(2,secret,wear:true));
            Assert.Equal(new bool?[] {true,false,null,true,null},presence);
            Assert.Empty(events);
            Assert.Equal(1, await Exchange(2,secret,air:true));
            Assert.Equal(new InputEvent[] {new(-14,32768,32768),new(1,-5,1),new(-14,65535,0),new(1,-5,0)},events);
            events.Clear();
            Assert.Equal(1, await Exchange(2,secret,spatial:true));
            Assert.Equal(new InputEvent(-2,-12,6),Assert.Single(events));
            events.Clear();
            server.SpatialAim = (x,y) => { events.Add(new(-15,x,y)); return true; };
            Assert.Equal(1, await Exchange(2,secret,spatial:true));
            Assert.Equal(new InputEvent(-15,-96,48),Assert.Single(events));
            events.Clear();
            var rays = new List<int?>();
            server.DirectActive = () => true;
            server.AirRay = rays.Add;
            Assert.Equal(1, await Exchange(2,secret,ray:true));
            Assert.Equal(new int?[]{0x40000000,unchecked((int)0xc0000000),null,1234,null},rays);
            Assert.Equal(new InputEvent(-18,0,24),Assert.Single(events));
            server.Forget();
            Assert.Equal(0, await Exchange(2, secret));
            Assert.Equal(0, await Exchange(2, second));
        }
        finally { File.Delete(path); }
    }
}
