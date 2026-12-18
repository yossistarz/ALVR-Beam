using System.ComponentModel;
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
    public bool Paired => File.Exists(pairingFile);

    public bool Decide(bool allow)
    {
        lock (gate) return decision?.TrySetResult(allow) == true;
    }

    public void Disconnect()
    {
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
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, token);

            // One byte for pair/resume followed by a random 256-bit capability.
            // Never log input or the capability; only its digest is kept on the PC.
            var hello = new byte[33];
            await tls.ReadExactlyAsync(hello, token);
            var digest = SHA256.HashData(hello.AsSpan(1));
            bool allowed = false;
            if (hello[0] == 1 && !Paired)
            {
                session.CancelAfter(90000);
                var consent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (gate) decision = consent;
                string code = Convert.ToHexString(SHA256.HashData([.. cert.RawData, .. hello[1..]]))[..12];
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
                        File.WriteAllBytes(pairingFile, digest);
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
            else if (hello[0] == 2 && Paired)
                allowed = CryptographicOperations.FixedTimeEquals(File.ReadAllBytes(pairingFile), digest);
            CryptographicOperations.ZeroMemory(hello);
            allowed &= streaming(address);
            await tls.WriteAsync(new byte[] { allowed ? (byte)1 : (byte)0 }, token);
            if (!allowed) return;
            Status?.Invoke($"PC input enabled · {address}", false);
            using var input = new PcInput(deliver);
            var packet = new byte[8];
            while (streaming(address))
            {
                session.CancelAfter(2000);
                if (await tls.ReadAsync(packet.AsMemory(0, 1), token) == 0) break;
                await tls.ReadExactlyAsync(packet.AsMemory(1), token);
                if (!streaming(address)) break;
                token.ThrowIfCancellationRequested();
                input.Receive(packet);
            }
        }
        finally
        {
            lock (gate) { active = null; decision = null; }
        }
    }
}
