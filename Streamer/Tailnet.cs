using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Avtl;

internal sealed class Tailnet
{
    internal sealed record Snapshot(IPAddress Local, Dictionary<IPAddress, string> Android);
    private volatile Snapshot? current;
    internal Snapshot? Current => current;

    public string? Route(IPAddress peer) => current?.Android.GetValueOrDefault(peer);

    internal static Snapshot? Parse(JsonElement status)
    {
        static IPAddress? Address(JsonElement node)
        {
            if (!node.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) return null;
            foreach (var value in ips.EnumerateArray())
                if (Discovery.TryAddress(value.GetString() ?? "", out var ip) && Discovery.IsTailAddress(ip)) return ip;
            return null;
        }
        static bool Present(JsonElement node, string key) =>
            node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
            !string.IsNullOrEmpty(value.GetString());

        if (!status.TryGetProperty("BackendState", out var state) || state.GetString() != "Running" ||
            !status.TryGetProperty("Self", out var self) || Address(self) is not IPAddress local ||
            !status.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object) return null;
        var android = new Dictionary<IPAddress, string>();
        foreach (var item in peers.EnumerateObject())
        {
            var peer = item.Value;
            if (!peer.TryGetProperty("Online", out var online) || online.ValueKind != JsonValueKind.True ||
                !peer.TryGetProperty("OS", out var os) || os.GetString() != "android" ||
                Address(peer) is not IPAddress ip || ip.Equals(local)) continue;
            // Relay is also populated for idle and directly connected peers.
            bool active = peer.TryGetProperty("Active", out var flag) && flag.ValueKind == JsonValueKind.True;
            android[ip] = !active ? Discovery.UnknownRoute :
                Present(peer, "CurAddr") ? Discovery.DirectRoute :
                Present(peer, "PeerRelay") || Present(peer, "Relay") ? Discovery.RelayRoute : Discovery.UnknownRoute;
        }
        return new Snapshot(local, android);
    }

    private static async Task<Snapshot?> Read(string executable, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var process = new Process { StartInfo = new ProcessStartInfo(executable, "status --json") {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        }};
        if (!process.Start()) return null;
        try
        {
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            using var json = await JsonDocument.ParseAsync(process.StandardOutput.BaseStream, cancellationToken: timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            await errors;
            return process.ExitCode == 0 ? Parse(json.RootElement) : null;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    internal static async Task Announce(UdpClient socket, Snapshot snapshot, CancellationToken stop)
    {
        foreach (var (ip, route) in snapshot.Android)
        {
            // No hostname or ID until an active scanner asks the usual discovery port.
            var bytes = Encoding.ASCII.GetBytes(Discovery.Announcement + route);
            try { await socket.SendAsync(bytes, new IPEndPoint(ip, Discovery.Port), stop); }
            catch (SocketException) { }
        }
    }

    public async Task Run(CancellationToken stop)
    {
        string executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "Tailscale", "tailscale.exe");
        if (!File.Exists(executable)) return;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                current = await Read(executable, stop);
                if (current is { Android.Count: > 0 } snapshot)
                {
                    using var socket = new UdpClient(new IPEndPoint(snapshot.Local, 0));
                    for (int i = 0; i < 3; i++)
                    {
                        await Announce(socket, snapshot, stop);
                        await Task.Delay(1500, stop);
                    }
                    continue;
                }
            }
            catch (Exception e) when (e is IOException or SocketException or JsonException or
                InvalidOperationException or Win32Exception or OperationCanceledException)
            {
                current = null;
            }
            await Task.Delay(5000, stop);
        }
    }
}
