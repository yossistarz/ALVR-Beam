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

        async Task<int> Exchange(byte mode, byte[] identity, bool press = false)
        {
            using var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, stop);
            using var remote = await listener.AcceptTcpClientAsync(stop);
            var serve = server.Serve(remote, IPAddress.Loopback, cert, stop);
            using var tls = new SslStream(client.GetStream(), false, (_, presented, _, _) =>
                presented != null && presented.GetRawCertData().SequenceEqual(cert.RawData));
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {TargetHost = "localhost"}, stop);
            byte[] hello = [mode, ..identity];
            await tls.WriteAsync(hello, stop);
            if (mode == 1 && approve) await tls.WriteAsync(new byte[] {1}, stop);
            var ack = new byte[1];
            await tls.ReadExactlyAsync(ack, stop);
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
            Assert.Equal(0, await Exchange(2, RandomNumberGenerator.GetBytes(32)));
            Assert.Empty(events);
            Assert.Equal(1, await Exchange(2, secret, true));
            Assert.Equal(new[] {new InputEvent(1, 'A', 1), new InputEvent(1, 'A', 0)}, events);
            server.Forget();
            Assert.Equal(0, await Exchange(2, secret));
        }
        finally { File.Delete(path); }
    }
}
