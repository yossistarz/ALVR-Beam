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
    internal PcMenuServer Menu { get; } = new();
    private CancellationTokenSource? active;
    private string? activeId;
    internal event Action<string,IPAddress>? Authorized;
    private TaskCompletionSource<bool>? decision;
    public event Action<string, bool>? Status;
    public event Action<string>? MouseStats;
    public event Action<bool?>? Wearing;
    public Func<int,int,bool>? SpatialAim;
    public Func<bool>? DirectActive;
    public Action<int?>? AirRay;
    internal static readonly SslApplicationProtocol RayProtocol = new("alvr-beam-input/7");
    internal static readonly SslApplicationProtocol SpatialProtocol = new("alvr-beam-input/6");
    internal static readonly SslApplicationProtocol AirProtocol = new("alvr-beam-input/5");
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

    private static string RecordId(byte[] digest) => Convert.ToHexStringLower(SHA256.HashData(digest));

    private IEnumerable<byte[]> Records()
    {
        var bytes = ReadPairings();
        for (int i = 0; i < bytes.Length; i += SHA256.HashSizeInBytes)
            yield return bytes[i..(i+SHA256.HashSizeInBytes)];
    }

    internal string[] SavedIds()
    {
        lock (gate) return Records().Select(RecordId).ToArray();
    }

    internal void Forget(string id)
    {
        byte[]? removed;
        lock (gate)
        {
            var records = Records().ToList();
            removed = records.Find(d => RecordId(d) == id);
            if (removed == null) return;
            records.RemoveAll(d => RecordId(d) == id);
            if (records.Count == 0) File.Delete(pairingFile);
            else WritePairings(records.SelectMany(d => d).ToArray());
            if (activeId == id) active?.Cancel();
        }
        Menu.Disconnect(removed);
    }

    private void Remember(byte[] digest)
    {
        var entries = ReadPairings();
        if (Contains(entries, digest)) return;
        WritePairings(entries.Concat(digest).ToArray());
    }

    private void WritePairings(byte[] entries)
    {
        var pending = pairingFile + ".new";
        try
        {
            File.WriteAllBytes(pending, entries);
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
        Menu.Disconnect();
        Status?.Invoke("PC input unpaired", false);
    }

    public async Task Listen(CancellationToken stop)
    {
        using var listener = new TcpListener(IPAddress.Any, Discovery.Port);
        listener.Start();
        var pending = new List<Task>();
        // The PC menu stays connected while the independent input link starts and stops.
        using var certificate = identity();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop);
                pending.RemoveAll(task => task.IsCompleted);
                if (pending.Count >= 8) { client.Dispose(); continue; }
                pending.Add(Handle(client, certificate, stop));
            }
        }
        finally { await Task.WhenAll(pending); }
    }

    private async Task Handle(TcpClient client, X509Certificate2 cert, CancellationToken stop)
    {
        using (client)
        {
            var address = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            client.NoDelay = true;
            try
            {
                await Serve(client, address, cert, stop);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException
                or CryptographicException or UnauthorizedAccessException or Win32Exception or InvalidDataException)
            {
                System.Diagnostics.Trace.TraceWarning("Beam TLS session ended: " + ex.GetType().Name);
            }
        }
    }

    internal async Task Serve(TcpClient client, IPAddress address, X509Certificate2 cert, CancellationToken stop)
    {
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var token = session.Token;
        session.CancelAfter(8000);
        using var tls = new SslStream(client.GetStream());
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
            ServerCertificate = cert,
            ApplicationProtocols = DirectActive?.Invoke() == true && AirRay != null
                ? [PcMenuServer.Protocol, RayProtocol, SpatialProtocol, AirProtocol, PresenceProtocol, ZoomProtocol, MotionProtocol]
                : [PcMenuServer.Protocol, SpatialProtocol, AirProtocol, PresenceProtocol, ZoomProtocol, MotionProtocol],
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, token);
        if (tls.NegotiatedApplicationProtocol == PcMenuServer.Protocol)
        {
            await Menu.Serve(tls, cert, digest => Contains(ReadPairings(), digest), session,
                address.Equals(DirectLink.Proxy));
            return;
        }
        lock (gate)
        {
            if (active != null || !streaming(address)) return;
            active = session;
        }
        try
        {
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
            lock (gate)
            {
                allowed &= streaming(address) && Contains(ReadPairings(),digest);
                if (allowed) activeId = RecordId(digest);
            }
            await tls.WriteAsync(new byte[] { allowed ? (byte)1 : (byte)0 }, token);
            if (!allowed) return;
            Authorized?.Invoke(RecordId(digest),address);
            Status?.Invoke($"PC input enabled · {address}", false);
            using var input = new PcInput(deliver, message => MouseStats?.Invoke(message));
            bool ray = tls.NegotiatedApplicationProtocol == RayProtocol;
            bool spatial = ray || tls.NegotiatedApplicationProtocol == SpatialProtocol;
            bool supportsAir = spatial || tls.NegotiatedApplicationProtocol == AirProtocol;
            bool supportsPresence = supportsAir || tls.NegotiatedApplicationProtocol == PresenceProtocol;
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
                else if (supportsAir && code == -14) input.Aim(value);
                else if (spatial && code == -15) input.Turn(value,SpatialAim);
                else if (ray && code == -16) AirRay?.Invoke(value);
                else if (ray && code == -17 && value == 0) AirRay?.Invoke(null);
                else if (ray && code == -18) input.ZoomWheel(value);
                else if (supportsPresence && code == -13 && value is >= 0 and <= 2)
                    Wearing?.Invoke(value == 0 ? null : value == 1);
                else input.Receive(packet);
            }
        }
        finally
        {
            AirRay?.Invoke(null);
            Wearing?.Invoke(null);
            MouseStats?.Invoke("");
            lock (gate) { active = null; activeId = null; decision = null; }
            if (!stop.IsCancellationRequested)
                Status?.Invoke(Paired ? "PC input paired · idle" : "PC input off", false);
        }
    }
}
