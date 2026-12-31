using System.Buffers.Binary;
using System.IO;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Avtl;

internal sealed class PcMenuServer
{
    internal static readonly SslApplicationProtocol Protocol = new("alvr-beam-menu/1");
    private static readonly JsonSerializerOptions Wire = new() { IncludeFields = true };
    private readonly object gate = new();
    private CancellationTokenSource? session;
    private byte[]? sessionDigest;
    private TaskCompletionSource<bool>? decision;
    internal event Action<string?>? Approval;
    internal event Action<string>? DirectInputRecognized;
    internal Func<byte, CancellationToken, Task<PcMenuState>>? Request { get; set; }
    internal Func<bool,bool>? DirectGate { get; set; }

    internal void Decide(bool allow)
    {
        lock (gate)
        {
            if (decision?.TrySetResult(allow) != true && !allow) session?.Cancel();
        }
    }

    internal void Disconnect(byte[]? digest = null)
    {
        lock (gate)
            if (digest == null || sessionDigest != null && CryptographicOperations.FixedTimeEquals(digest,sessionDigest))
                session?.Cancel();
    }

    internal async Task Serve(SslStream tls, X509Certificate2 certificate, Func<byte[],bool> recognized,
        CancellationTokenSource lifetime, bool secureDirect = false)
    {
        var request = Request;
        if (request == null) return;
        var stop = lifetime.Token;
        byte[] hello = new byte[33];
        await tls.ReadExactlyAsync(hello, stop);
        byte[]? digest = hello[0] == 2 ? SHA256.HashData(hello.AsSpan(1)) : null;
        bool temporary = hello[0] == 1;
        string? code = temporary
            ? Convert.ToHexString(SHA256.HashData([.. certificate.RawData, .. hello[1..]]))[..12] : null;
        CryptographicOperations.ZeroMemory(hello);
        lock (gate)
        {
            if (session != null) return;
            session = lifetime;
            sessionDigest = digest;
        }
        Task<int>? pending = null;
        bool enabled = false;
        try
        {
            var command = new byte[1];
            if (!temporary && (digest == null || !recognized(digest)))
            {
                await tls.WriteAsync(new byte[] { 0 }, stop);
                return;
            }
            if (code != null)
            {
                // This consent lasts for this TLS connection only. It never creates an input pairing.
                lifetime.CancelAfter(90000);
                var consent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                lock (gate) decision = consent;
                Approval?.Invoke($"{code[..4]} {code[4..8]} {code[8..]}");
                var confirm = new byte[1];
                var beam = tls.ReadExactlyAsync(confirm, stop).AsTask();
                try
                {
                    if (await Task.WhenAny(beam, consent.Task).WaitAsync(stop) == beam)
                    {
                        await beam;
                        if (confirm[0] != 1) return;
                        // A Beam that confirmed first can still close the menu before PC consent.
                        pending = tls.ReadAsync(command.AsMemory(), stop).AsTask();
                        if (await Task.WhenAny(pending, consent.Task).WaitAsync(stop) == pending)
                        {
                            await pending;
                            return;
                        }
                    }
                    if (!await consent.Task.WaitAsync(stop))
                    {
                        await tls.WriteAsync(new byte[] { 0 }, stop);
                        return;
                    }
                    await beam;
                    if (confirm[0] != 1) return;
                }
                finally
                {
                    if (!beam.IsCompleted) lifetime.Cancel();
                    try { await beam; } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                }
                lock (gate) decision = null;
                Approval?.Invoke(null);
            }
            if (secureDirect && digest != null)
                DirectInputRecognized?.Invoke(Convert.ToHexStringLower(SHA256.HashData(digest)));
            await tls.WriteAsync(new byte[] { 1 }, stop);
            while (!stop.IsCancellationRequested)
            {
                lifetime.CancelAfter(30000);
                int count = pending != null ? await pending : await tls.ReadAsync(command, stop);
                pending = null;
                if (count == 0 || command[0] > PcMenuState.Resume) return;
                byte action = command[0];
                if (secureDirect && action == PcMenuState.Resume)
                {
                    var current = await request(PcMenuState.Status, stop);
                    action = current.active == PcMenuState.Direct ? PcMenuState.Direct : PcMenuState.Status;
                }
                if (secureDirect && action == PcMenuState.Steam) action = PcMenuState.Status;
                var state = await request(action, stop);
                if (secureDirect)
                {
                    state.steam = false;
                    if (state.start == PcMenuState.Direct && action == PcMenuState.Direct)
                    {
                        stop.ThrowIfCancellationRequested();
                        if (DirectGate?.Invoke(true) != true) return;
                        enabled = true;
                    }
                }
                state.reply = command[0];
                var bytes = JsonSerializer.SerializeToUtf8Bytes(state, Wire);
                if (bytes.Length > 4096) throw new InvalidDataException("PC menu too large.");
                var length = new byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)bytes.Length);
                await tls.WriteAsync(length, stop);
                await tls.WriteAsync(bytes, stop);
            }
        }
        finally
        {
            if (enabled) DirectGate?.Invoke(false);
            if (pending != null)
            {
                lifetime.Cancel();
                try { await pending; } catch (Exception e) when (e is OperationCanceledException or IOException) { }
            }
            lock (gate)
            {
                if (decision != null) Approval?.Invoke(null);
                session = null;
                sessionDigest = null;
                decision = null;
            }
        }
    }
}
