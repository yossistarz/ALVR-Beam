using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Avtl;

internal sealed class PacketSizing
{
    internal volatile bool Automatic = true;
    private volatile string? result;
    public string Status => result ?? (Automatic ? "Test on next connection" : "Use saved ALVR size");

    // ALVR adds four bytes above its configured size. IPv4 ICMP echo and UDP
    // both add 28 bytes, so the probe exercises the same inner packet size.
    private static async Task<bool> Probe(IPAddress address, int size, int attempt)
    {
        try
        {
            if (attempt > 0) await Task.Delay(50 * attempt).ConfigureAwait(false);
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(address, 500, new byte[size + 4],
                new PingOptions(64, true)).ConfigureAwait(false);
            return reply.Status == IPStatus.Success && reply.Buffer.Length == size + 4;
        }
        catch (Exception ex) when (ex is PingException or SocketException or InvalidOperationException
            or NotSupportedException or UnauthorizedAccessException) { return false; }
    }

    internal int Select(IPAddress address, int configured,
        Func<IPAddress, int, Task<bool>>? probe = null)
    {
        if (!Automatic || configured <= 1024 || IPAddress.IsLoopback(address))
        {
            result = $"Saved size: {configured} B";
            return configured;
        }
        result = "Testing packet size...";
        int ceiling = Math.Min(configured, 1468);
        int[] sizes = [ceiling, 1400, 1360, 1248, 1200, 1100, 1024];
        var attempts = sizes.Where(size => size <= ceiling).Distinct().Select(size =>
            (size, replies: Enumerable.Range(0, 3).Select(i =>
                probe == null ? Probe(address, size, i) : probe(address, size)).ToArray())).ToArray();
        // The Beam waits two seconds for the stream configuration. Keep all
        // probes parallel and leave most of the handshake budget for ALVR.
        var all = Task.WhenAll(attempts.SelectMany(a => a.replies));
        Task.WhenAny(all, Task.Delay(700)).GetAwaiter().GetResult();
        foreach (var (size, replies) in attempts)
        {
            if (replies.Count(r => r.IsCompletedSuccessfully && r.Result) < 2) continue;
            result = $"Tested: {size} B";
            return size;
        }
        int fallback = Math.Min(configured, 1200);
        result = $"No reliable probe reply · fallback: {fallback} B";
        return fallback;
    }
}
