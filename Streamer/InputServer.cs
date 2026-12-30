using System.ComponentModel;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Avtl;

internal sealed class InputServer(
    Func<IPAddress, bool> streaming,
    Func<X509Certificate2> identity,
    string pairingFile,
    Action<InputEvent> deliver)
{
    private readonly object gate = new();
    private CancellationTokenSource? active;
    private TaskCompletionSource<bool>? decision;
    public event Action<string, bool>? Status;
    public event Action<string>? MouseStats;
    public event Action<bool?>? Wearing;
    internal static readonly SslApplicationProtocol PresenceProtocol = new("alvr-beam-input/4");
    internal static readonly SslApplicationProtocol MotionProtocol = new("alvr-beam-input/2");
    internal static readonly SslApplicationProtocol ZoomProtocol = new("alvr-beam-input/3");
    private volatile Performance? timing;
    private long measuredAt;
    public void SetTiming(Performance sample)
    {
        timing = sample;
        Interlocked.Exchange(ref measuredAt, Environment.TickCount64);
    }
    public bool Paired => File.Exists(pairingFile);

    private byte[] ReadPairings()
    {
        if (!Paired) return [];
        // The original file is a single SHA-256 digest, also a valid one-entry list.
        var entries = File.ReadAllBytes(pairingFile);
        if (entries.Length == 0 || entries.Length % SHA256.HashSizeInBytes != 0)
            throw new InvalidDataException("Invalid input pairings. Unpair input before pairing again.");
        return entries;
    }

    private static bool Contains(ReadOnlySpan<byte> entries, ReadOnlySpan<byte> digest)
    {
        bool found = false;
        for (int i = 0; i < entries.Length; i += SHA256.HashSizeInBytes)
            found |= CryptographicOperations.FixedTimeEquals(entries.Slice(i, SHA256.HashSizeInBytes), digest);
        return found;
    }

    private void Remember(byte[] digest)
    {
        var entries = ReadPairings();
        if (Contains(entries, digest)) return;
        var pending = pairingFile + ".new";
        try
        {
            File.WriteAllBytes(pending, entries.Concat(digest).ToArray());
            File.Move(pending, pairingFile, true);
        }
        finally { File.Delete(pending); }
    }

    public bool Decide(bool allow)
    {
        lock (gate) return decision?.TrySetResult(allow) == true;
    }

    public void Disconnect()
    {
        timing = null;
        lock (gate) active?.Cancel();
    }

    public void Forget()
    {
        lock (gate)
        {
            active?.Cancel();
            File.Delete(pairingFile);
        }
        Status?.Invoke("PC input unpaired", false);
    }

    public async Task Listen(CancellationToken stop)
    {
        using var listener = new TcpListener(IPAddress.Any, Discovery.Port);
        listener.Start();
        while (!stop.IsCancellationRequested)
        {
            using var client = await listener.AcceptTcpClientAsync(stop);
            var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            if (!streaming(address)) continue;
            client.NoDelay = true;
            try
            {
                using var cert = identity();
                await Serve(client, address, cert, stop);
                Status?.Invoke(Paired ? "PC input paired · idle" : "PC input off", false);
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                Status?.Invoke(Paired ? "PC input paused" : "Pairing cancelled or expired", false);
            }
            catch (EndOfStreamException)
            {
                Status?.Invoke(Paired ? "PC input disconnected" : "Pairing ended before both devices confirmed. Start again on Beam Pro.", false);
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException
                or CryptographicException or UnauthorizedAccessException or Win32Exception or InvalidDataException)
            {
                Status?.Invoke("PC input stopped: " + ex.Message, false);
            }
        }
    }

    internal async Task Serve(TcpClient client, IPAddress address, X509Certificate2 cert, CancellationToken stop)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token = session.Token;
        lock (gate) active = session;
        try
        {
            if (!streaming(address)) return;
            session.CancelAfter(8000);
            using var tls = new SslStream(client.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificate = cert,
                ApplicationProtocols = [PresenceProtocol, ZoomProtocol, MotionProtocol],
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, token);

            // One byte for pair/resume followed by a random 256-bit capability.
            // Never log input or the capability; only its digest is kept on the PC.
            var hello = new byte[33];
            await tls.ReadExactlyAsync(hello, token);
            var digest = SHA256.HashData(hello.AsSpan(1));
            bool allowed = false;
            if (hello[0] == 1)
            {
                session.CancelAfter(90000);
                var consent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (gate) decision = consent;
                string code = Convert.ToHexString(SHA256.HashData([.. cert.RawData, .. hello[1..]]))[..12];
                CryptographicOperations.ZeroMemory(hello);
                string prompt = $"Beam Pro {address}  ·  {code[..4]} {code[4..8]} {code[8..]}";
                Status?.Invoke($"{prompt}\nCompare the code and confirm on BOTH screens.", true);
                var confirmation = new byte[1];
                var beam = tls.ReadExactlyAsync(confirmation, token).AsTask();
                var first = await Task.WhenAny(beam, consent.Task).WaitAsync(token);
                if (first == beam)
                {
                    await beam;
                    if (confirmation[0] != 1) return;
                    Status?.Invoke($"{prompt}\nBeam confirmed. Click Allow here to finish.", true);
                }
                allowed = await consent.Task.WaitAsync(token);
                if (allowed)
                {
                    if (!beam.IsCompleted)
                        Status?.Invoke($"{prompt}\nPC confirmed. Tap Codes match on the Beam Pro.", true);
                    await beam;
                    if (!streaming(address) || confirmation[0] != 1) return;
                    lock (gate)
                    {
                        token.ThrowIfCancellationRequested();
                        Remember(digest);
                    }
                }
                else
                {
                    await tls.WriteAsync(new byte[] {0}, token);
                    session.Cancel();
                    try { await beam; }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    return;
                }
            }
            else
            {
                if (hello[0] == 2) allowed = Contains(ReadPairings(), digest);
                CryptographicOperations.ZeroMemory(hello);
            }
            allowed &= streaming(address);
            await tls.WriteAsync(new byte[] { allowed ? (byte)1 : (byte)0 }, token);
            if (!allowed) return;
            Status?.Invoke($"PC input enabled · {address}", false);
            using var input = new PcInput(deliver, message => MouseStats?.Invoke(message));
            bool supportsPresence = tls.NegotiatedApplicationProtocol == PresenceProtocol;
            bool supportsZoom = supportsPresence || tls.NegotiatedApplicationProtocol == ZoomProtocol;
            bool supportsMotion = supportsZoom || tls.NegotiatedApplicationProtocol == MotionProtocol;
            var history = new byte[64 * 8];
            var packet = new byte[8];
            while (streaming(address))
            {
                session.CancelAfter(2000);
                if (await tls.ReadAsync(packet.AsMemory(0, 1), token) == 0) break;
                await tls.ReadExactlyAsync(packet.AsMemory(1), token);
                int code = BinaryPrimitives.ReadInt32BigEndian(packet);
                int value = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(4));
                int bytes = supportsMotion && code == -10 ? PcInput.MotionBytes(value) : 0;
                if (bytes != 0) await tls.ReadExactlyAsync(history.AsMemory(0, bytes), token);
                if (!streaming(address)) break;
                token.ThrowIfCancellationRequested();
                if (bytes != 0)
                {
                    var recent = Environment.TickCount64 - Interlocked.Read(ref measuredAt) < 3000;
                    input.Motion(value,history.AsSpan(0,bytes),recent ? timing : null);
                }
                else if (supportsMotion && code == -11 && value is 0 or 1) input.StopMotion(value == 1);
                else if (supportsZoom && code == -12) input.Pinch(value);
                else if (supportsPresence && code == -13 && value is >= 0 and <= 2)
                    Wearing?.Invoke(value == 0 ? null : value == 1);
                else input.Receive(packet);
            }
        }
        finally
        {
            Wearing?.Invoke(null);
            MouseStats?.Invoke("");
            lock (gate) { active = null; decision = null; }
        }
    }
}
