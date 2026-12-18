using System.IO;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Avtl;

public sealed record Client(string Id, string? Address, bool Trusted, string State, string? Name = null);
public sealed record Performance(int Fps, double Latency, double Mbps);

public sealed class Host : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly ConcurrentDictionary<string, (IPEndPoint Peer, long Time)> waiting = new();
    private UdpClient? advertiser;
    private volatile IPAddress? streamingPeer;
    public bool IsStreaming(IPAddress ip) => ip.Equals(streamingPeer);
    public volatile bool GameActive;

    public event Action<Client[]>? Clients;
    public event Action<Performance>? Metrics;

    public Host() : this(8082) { }

    internal Host(int port)
    {
        http.BaseAddress = new Uri($"http://127.0.0.1:{port}/api/");
        http.Timeout = TimeSpan.FromSeconds(3);
        http.DefaultRequestHeaders.Add("X-ALVR", "true");
    }

    // Only a streaming peer can request the dashboard/game flag.
    public async Task Advertise(CancellationToken stop)
    {
        using var udp = new UdpClient(Discovery.Port);
        await Advertise(udp, stop);
    }

    internal async Task Advertise(UdpClient udp, CancellationToken stop)
    {
        advertiser = udp;
        var query = Encoding.ASCII.GetBytes(Discovery.Query);
        var view = Encoding.ASCII.GetBytes(Discovery.View);
        var reply = Encoding.UTF8.GetBytes(Discovery.Prefix + Environment.MachineName);
        while (!stop.IsCancellationRequested)
        {
            var request = await udp.ReceiveAsync(stop).ConfigureAwait(false);
            if (request.Buffer.AsSpan().SequenceEqual(query))
                await udp.SendAsync(reply, request.RemoteEndPoint, stop).ConfigureAwait(false);
            else if (request.Buffer.AsSpan().SequenceEqual(view) && IsStreaming(request.RemoteEndPoint.Address))
                await udp.SendAsync(Encoding.ASCII.GetBytes(GameActive ? Discovery.Game : Discovery.Desktop),
                    request.RemoteEndPoint, stop).ConfigureAwait(false);
            else if (Discovery.WaitingClient(request.Buffer) is string id)
                waiting[id] = (request.RemoteEndPoint, Environment.TickCount64);
        }
    }

    public async Task Decline(Client client, CancellationToken stop)
    {
        if (advertiser != null && waiting.TryRemove(client.Id, out var entry)
            && Environment.TickCount64 - entry.Time < 6000)
            await advertiser.SendAsync(Encoding.ASCII.GetBytes(Discovery.Declined + client.Id), entry.Peer, stop);
        await UpdateClient(client, false, stop);
    }

    public async Task Watch(CancellationToken stop)
    {
        try { await WatchSession(stop); }
        finally { streamingPeer = null; }
    }

    private async Task WatchSession(CancellationToken stop)
    {
        var version = await http.GetStringAsync("version", stop);
        if (version.Trim() != "20.14.1") throw new InvalidOperationException($"ALVR {version} detected. Use 20.14.1.");
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-ALVR", "true");
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{http.BaseAddress!.Port}/api/events"), stop);
        await Send("GetSession", stop);
        byte[] buffer = new byte[1024 * 512];
        while (socket.State == WebSocketState.Open)
        {
            int length = 0;
            ValueWebSocketReceiveResult result;
            do
            {
                if (length == buffer.Length) throw new InvalidDataException("ALVR event too large.");
                result = await socket.ReceiveAsync(buffer.AsMemory(length), stop);
                if (result.MessageType == WebSocketMessageType.Close) return;
                length += result.Count;
            } while (!result.EndOfMessage);
            Handle(buffer.AsMemory(0, length));
        }
    }

    internal void Handle(ReadOnlyMemory<byte> message)
    {
        using var json = JsonDocument.Parse(message);
        var evt = json.RootElement.GetProperty("event_type");
        switch (evt.GetProperty("id").GetString())
        {
            case "Session":
                var clients = evt.GetProperty("data").GetProperty("client_connections");
                var list = clients.EnumerateObject().Select(c => new Client(c.Name,
                    c.Value.GetProperty("current_ip").GetString(), c.Value.GetProperty("trusted").GetBoolean(),
                    c.Value.GetProperty("connection_state").GetString()!,
                    c.Value.TryGetProperty("display_name", out var name) ? name.GetString() : null)).ToArray();
                IPAddress.TryParse(list.FirstOrDefault(c => c.Trusted && c.State == "Streaming")?.Address, out var address);
                streamingPeer = address;
                Clients?.Invoke(list);
                break;
            case "StatisticsSummary":
                var stats = evt.GetProperty("data");
                Metrics?.Invoke(new Performance(stats.GetProperty("client_fps").GetInt32(),
                    stats.GetProperty("total_latency_ms").GetDouble(), stats.GetProperty("video_mbits_per_sec").GetDouble()));
                break;
        }
    }

    public Task UpdateClient(Client client, bool trust, CancellationToken stop) =>
        Send(new { UpdateClientList = new { hostname = client.Id, action = trust ? "Trust" : "RemoveEntry" } }, stop);

    private async Task Send(object request, CancellationToken stop)
    {
        // Rust's externally tagged enum requires the exact variant name, not web camelCase.
        using var response = await http.PostAsJsonAsync("dashboard-request", request, JsonSerializerOptions.Default, stop);
        response.EnsureSuccessStatusCode();
    }

    public void Dispose() => http.Dispose();
}
