using System.IO;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Avtl;

public sealed record Client(string Id, string? Address, bool Trusted, string State, string? Name = null);
public sealed record Performance(int Fps, double Latency, double Mbps);

public sealed class Host : IDisposable
{
    private readonly HttpClient http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly ConcurrentDictionary<string, (IPEndPoint Peer, long Time)> waiting = new();
    private readonly ConcurrentDictionary<IPAddress,long> visible = new();
    internal IPAddress[] Nearby()
    {
        foreach (var entry in visible)
            if (Environment.TickCount64 - entry.Value > 24000) visible.TryRemove(entry);
        return visible.Keys.ToArray();
    }
    private UdpClient? advertiser;
    private readonly Tailnet tailnet = new();
    internal readonly PacketSizing Packets = new();
    internal bool IsTailnetPeer(IPAddress address) => tailnet.Route(address) != null;
    internal Tailnet.Snapshot? TailnetSnapshot => tailnet.Current;
    internal string? LinkRoute { get; set; }
    internal Func<ushort,ushort,bool>? RegisterMedia { get; set; }
    public string? StreamRoute => streamingPeer is not { } peer ? null :
        peer.Equals(DirectLink.Proxy) ? LinkRoute ?? "Direct QUIC" :
        tailnet.Route(peer) is string path ? Discovery.RouteLabel(path) :
        Discovery.IsTailAddress(peer) ? "Route unknown" : "Local";
    private volatile IPAddress? streamingPeer;
    private volatile bool beamLive;
    private volatile bool direct;
    private volatile Uri api;
    public bool BeamLive => beamLive;
    internal volatile int DirectAdapter;
    internal volatile bool DirectPacing;
    private sealed record VideoReply(string Status, long ReceivedAt);
    private volatile VideoReply video = new(VideoProbe.Waiting,0);
    private string server = Guid.NewGuid().ToString("N");
    private bool verifying, restarting;
    public bool AutomaticCompatibility { get; private set; } = true;
    public event Action<string>? VideoStatus;
    public bool IsStreaming(IPAddress ip) => ip.Equals(streamingPeer);
    public volatile bool GameActive;
    public string? ServerId { get; set; }
    internal volatile string? LinkTag;
    internal volatile int ActiveMode;
    internal static string Identity(byte[] certificate) =>
        Convert.ToHexStringLower(SHA256.HashData(SHA256.HashData(certificate)).AsSpan(0, 16));
    public void DirectUnavailable() => SetVideoStatus(VideoProbe.Unavailable, "Direct is not running.");

    public event Action<Client[]>? Clients;
    public event Action<Performance>? Metrics;

    public Host(bool automaticCompatibility = true, bool direct = false) : this(direct ? 18082 : 8082)
    {
        this.direct = direct;
        AutomaticCompatibility = automaticCompatibility;
    }

    internal Host(int port)
    {
        api = new Uri($"http://127.0.0.1:{port}/api/");
        http.Timeout = TimeSpan.FromSeconds(3);
        http.DefaultRequestHeaders.Add("X-ALVR", "true");
    }

    internal void SelectBackend(int mode, bool automatic)
    {
        ActiveMode = 0;
        direct = mode == PcMenuState.Direct;
        api = new Uri($"http://127.0.0.1:{(direct ? 18082 : 8082)}/api/");
        AutomaticCompatibility = automatic;
        restarting = verifying = false;
        DirectAdapter = 0;
        DirectPacing = false;
        waiting.Clear();
        streamingPeer = null;
        beamLive = false;
        SetVideoStatus(mode == 0 ? VideoProbe.Menu : VideoProbe.Waiting,
            mode == 0 ? "Select a mode on the Beam or this PC." : "Waiting for ALVR video settings.");
    }

    // Only a streaming peer can request the dashboard/game flag.
    public async Task Advertise(CancellationToken stop)
    {
        using var udp = new UdpClient(Discovery.Port);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var announce = ServerId == null ? Task.CompletedTask : Task.Run(() => tailnet.Run(lifetime.Token));
        try { await Advertise(udp, stop); }
        finally
        {
            lifetime.Cancel();
            try { await announce; }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
    }

    internal async Task Advertise(UdpClient udp, CancellationToken stop)
    {
        advertiser = udp;
        var query = Encoding.ASCII.GetBytes(Discovery.Query);
        var identify = Encoding.ASCII.GetBytes(Discovery.IdentityQuery);
        var catalog = Encoding.ASCII.GetBytes(Discovery.CatalogQuery);
        var identity = Encoding.UTF8.GetBytes(Discovery.IdentityPrefix + ServerId + " " + Environment.MachineName);
        var view = Encoding.ASCII.GetBytes(Discovery.View);
        var reply = Encoding.UTF8.GetBytes(Discovery.Prefix + Environment.MachineName);
        long nextRefresh = 0;
        while (!stop.IsCancellationRequested)
        {
            var request = await udp.ReceiveAsync(stop).ConfigureAwait(false);
            if (request.Buffer.AsSpan().SequenceEqual(query))
                await udp.SendAsync(reply, request.RemoteEndPoint, stop).ConfigureAwait(false);
            else if (ServerId != null && request.Buffer.AsSpan().SequenceEqual(identify))
                await udp.SendAsync(identity, request.RemoteEndPoint, stop).ConfigureAwait(false);
            else if (ServerId != null && request.Buffer.AsSpan().SequenceEqual(catalog))
            {
                var address = request.RemoteEndPoint.Address;
                if (!IPAddress.IsLoopback(address) && (visible.Count < 64 || visible.ContainsKey(address)))
                    visible[address] = Environment.TickCount64;
                var row = $"{Discovery.CatalogPrefix}{ServerId} {LinkTag ?? "-"} {ActiveMode} {Environment.MachineName}";
                await udp.SendAsync(Encoding.UTF8.GetBytes(row), request.RemoteEndPoint, stop).ConfigureAwait(false);
            }
            else if (VideoProbe.Request(request.Buffer) is string probe)
            {
                var snapshot = video;
                long now = Environment.TickCount64;
                // A reconnect can precede ALVR's disconnect notification. Wait for
                // teardown instead of rejecting the same Beam or admitting a second peer.
                bool returning = direct && snapshot.Status == VideoProbe.Busy && IsStreaming(request.RemoteEndPoint.Address);
                bool stale = snapshot.Status != VideoProbe.Unavailable && snapshot.Status != VideoProbe.Menu &&
                    now - snapshot.ReceivedAt > 2500 &&
                    (snapshot.Status == VideoProbe.Busy ? returning : snapshot.Status != VideoProbe.Waiting || direct);
                string status = stale || returning ? VideoProbe.Waiting : snapshot.Status;
                await udp.SendAsync(Encoding.ASCII.GetBytes(probe + " " + status),request.RemoteEndPoint,stop)
                    .ConfigureAwait(false);
                if (stale && now >= nextRefresh)
                {
                    nextRefresh = now + 1000;
                    try { await Send("GetSession",stop).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                    {
                        // Never advertise a stale success when the local driver has gone away.
                        System.Diagnostics.Trace.TraceWarning("ALVR session refresh failed: " + ex.Message);
                    }
                }
            }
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
        finally
        {
            streamingPeer = null;
            beamLive = false;
            SetVideoStatus(VideoProbe.Waiting,"Waiting for ALVR video settings.");
        }
    }

    private async Task WatchSession(CancellationToken stop)
    {
        var version = await http.GetStringAsync(new Uri(api, "version"), stop);
        if (version.Trim() != "20.14.1") throw new InvalidOperationException($"ALVR {version} detected. Use 20.14.1.");
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-ALVR", "true");
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{api.Port}/api/events"), stop);
        server = Guid.NewGuid().ToString("N");
        restarting = false;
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
            var changes = Handle(buffer.AsMemory(0, length));
            if (changes != null)
            {
                await Send(new { SetValues = changes.Select(change => change.ToRequest()) },stop);
                // SetValues can return HTTP 200 even when ALVR rejects the path.
                await Send("GetSession",stop);
            }
        }
    }

    public async Task SetAutomaticCompatibility(bool enabled, CancellationToken stop)
    {
        AutomaticCompatibility = enabled;
        verifying = false;
        SetVideoStatus(VideoProbe.Waiting,"Checking ALVR video settings.");
        await Send("GetSession",stop);
    }

    private void SetVideoStatus(string status, string message)
    {
        video = new(status,Environment.TickCount64);
        VideoStatus?.Invoke(message);
    }

    private VideoSetting[]? CheckVideo(JsonElement session, Client[] clients)
    {
        if (restarting) return null;
        if (clients.Any(c => c.State != "Disconnected"))
        {
            bool closing = direct && clients.All(c => c.State is "Disconnected" or "Disconnecting");
            SetVideoStatus(closing ? VideoProbe.Waiting : VideoProbe.Busy,"Video settings locked during a connection.");
            return null;
        }
        VideoCompatibility plan;
        try { plan = VideoCompatibility.Inspect(session); }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or
            FormatException or InvalidDataException)
        {
            SetVideoStatus(VideoProbe.Blocked,"Cannot verify ALVR video settings: " + ex.Message);
            return null;
        }
        if (plan.Changes.Length == 0)
        {
            string message = verifying ? "Beam video settings applied and verified." : "Beam video settings verified.";
            verifying = false;
            if (plan.NeedsRestart) message += " ALVR may restart SteamVR once on connection.";
            SetVideoStatus(VideoProbe.Ready(server,plan.SourceLimit,plan.NeedsRestart),message);
            return null;
        }
        if (!AutomaticCompatibility || verifying)
        {
            SetVideoStatus(VideoProbe.Blocked,verifying
                ? "ALVR did not confirm the changes. Check the active Dashboard, then toggle compatibility to retry."
                : "Set encoded width to 1920 per eye or less and disable foveated encoding and HDR.");
            return null;
        }
        verifying = true;
        SetVideoStatus(VideoProbe.Waiting,"Applying Beam video settings and checking the result.");
        return plan.Changes;
    }

    internal VideoSetting[]? Handle(ReadOnlyMemory<byte> message)
    {
        using var json = JsonDocument.Parse(message);
        var evt = json.RootElement.GetProperty("event_type");
        switch (evt.GetProperty("id").GetString())
        {
            case "Session":
                var session = evt.GetProperty("data");
                if (session.TryGetProperty("session_settings",out var settings) &&
                    settings.TryGetProperty("video",out var videoSettings))
                {
                    if (videoSettings.TryGetProperty("adapter_index",out var adapter))
                        DirectAdapter = adapter.GetInt32();
                    if (direct && videoSettings.TryGetProperty("enforce_server_frame_pacing",out var pacing))
                        DirectPacing = pacing.ValueKind == JsonValueKind.True;
                }
                var clients = session.GetProperty("client_connections");
                var list = clients.EnumerateObject().Select(c => new Client(c.Name,
                    c.Value.GetProperty("current_ip").GetString(), c.Value.GetProperty("trusted").GetBoolean(),
                    c.Value.GetProperty("connection_state").GetString()!,
                    c.Value.TryGetProperty("display_name", out var name) ? name.GetString() : null)).ToArray();
                IPAddress.TryParse(list.FirstOrDefault(c => c.Trusted && c.State == "Streaming")?.Address, out var address);
                streamingPeer = address;
                beamLive = address != null && list.Any(c => c.Trusted && c.State == "Streaming" &&
                    c.Name is "ALVR Beam" or "AVTL Beam Pro");
                var changes = CheckVideo(session,list);
                Clients?.Invoke(list);
                return changes;
            case "ServerRequestsSelfRestart":
                restarting = true;
                SetVideoStatus(VideoProbe.Waiting,"ALVR is restarting SteamVR. Waiting for the new driver.");
                break;
            case "StatisticsSummary":
                var stats = evt.GetProperty("data");
                Metrics?.Invoke(new Performance(stats.GetProperty("client_fps").GetInt32(),
                    stats.GetProperty("total_latency_ms").GetDouble(), stats.GetProperty("video_mbits_per_sec").GetDouble()));
                break;
        }
        return null;
    }

    public Task UpdateClient(Client client, bool trust, CancellationToken stop) =>
        Send(new { UpdateClientList = new { hostname = client.Id, action = trust ? "Trust" : "RemoveEntry" } }, stop);

    internal Task EndStream(Client client, CancellationToken stop) =>
        Send(new { UpdateClientList = new { hostname = client.Id, action = new { SetConnectionState = "Disconnecting" } } }, stop);

    private async Task Send(object request, CancellationToken stop)
    {
        // Rust's externally tagged enum requires the exact variant name, not web camelCase.
        using var response = await http.PostAsJsonAsync(new Uri(api, "dashboard-request"), request, JsonSerializerOptions.Default, stop);
        response.EnsureSuccessStatusCode();
    }

    public void Dispose() => http.Dispose();
}
