using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Avtl;

public class SessionTests
{
    [Fact]
    public void DashboardRestoresAutoOverlayAndOverridesSurviveGameTransitions()
    {
        var overlay = new OverlayState();
        overlay.Receive(Discovery.Game, 1);
        Assert.False(overlay.Visible(1.5f));
        overlay.Receive(Discovery.Desktop, 1.6f);
        Assert.True(overlay.Visible(1.6f));
        overlay.Mode = OverlayMode.Show;
        overlay.Receive(Discovery.Game, 2);
        Assert.True(overlay.Visible(2));
        overlay.Mode = OverlayMode.Auto;
        Assert.False(overlay.Visible(3));
        Assert.True(overlay.Visible(5)); // No companion response: don't leave a stale hidden pointer.
        overlay.Mode = OverlayMode.Hide;
        overlay.Receive(Discovery.Desktop, 6);
        Assert.False(overlay.Visible(6));
    }

    [Fact]
    public async Task CompanionReturnsSceneChangesOnlyToStreamingPeers()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var host = new Host();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var server = host.Advertise(listener, timeout.Token);
        using var beam = new UdpClient(0);
        var pc = (IPEndPoint)listener.Client.LocalEndPoint!;
        var query = Encoding.ASCII.GetBytes(Discovery.View);
        host.GameActive = true;
        await beam.SendAsync(query, pc);
        await beam.SendAsync(Encoding.ASCII.GetBytes(Discovery.Query), pc);
        Assert.Equal(Environment.MachineName, Discovery.ParseReply((await beam.ReceiveAsync(timeout.Token)).Buffer));
        host.Handle("""{"event_type":{"id":"Session","data":{"client_connections":{"beam":{"current_ip":"127.0.0.1","trusted":true,"connection_state":"Streaming"}}}}}"""u8.ToArray());
        await beam.SendAsync(query, pc);
        Assert.Equal(Discovery.Game, Encoding.ASCII.GetString((await beam.ReceiveAsync(timeout.Token)).Buffer));
        host.GameActive = false;
        await beam.SendAsync(query, pc);
        Assert.Equal(Discovery.Desktop, Encoding.ASCII.GetString((await beam.ReceiveAsync(timeout.Token)).Buffer));
        await timeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server);
    }

    [Fact]
    public void PcInputRequiresBothStreamingAndTrustForTheExactAddress()
    {
        using var host = new Host();
        void Session(bool trusted, string state) => host.Handle(JsonSerializer.SerializeToUtf8Bytes(new
        {
            event_type = new { id = "Session", data = new { client_connections = new
                { beam = new { current_ip = "192.0.2.8", trusted, connection_state = state } } } }
        }));
        var peer = IPAddress.Parse("192.0.2.8");
        Session(false, "Streaming");
        Assert.False(host.IsStreaming(peer));
        Session(true, "Streaming");
        Assert.True(host.IsStreaming(peer));
        Assert.False(host.IsStreaming(IPAddress.Parse("192.0.2.9")));
        Session(true, "Disconnected");
        Assert.False(host.IsStreaming(peer));
    }

    [Fact]
    public void TouchWithinOneTickSurvivesPollingAndDragCancelsOnDisconnect()
    {
        var trigger = new Trigger();
        Assert.True(trigger.Update(true, true, 1));
        Assert.True(trigger.Update(false, true, 1));
        Assert.True(trigger.Sample(true, 1.04f));
        Assert.False(trigger.Sample(true, 1.1f));
        Assert.True(trigger.Update(true, true, 2));
        Assert.True(trigger.Sample(true, 3));
        Assert.False(trigger.Sample(false, 3.01f));
        Assert.False(trigger.Sample(true, 3.02f));
        Assert.False(trigger.Update(true, false, 4));
    }

    [Fact]
    public void BriefTrackingGapsKeepTheViewButSustainedLossAndDisconnectDoNot()
    {
        Assert.True(TrackingPolicy.HoldLastView(true, 1f / 30));
        Assert.False(TrackingPolicy.HoldLastView(true, .2f));
        Assert.False(TrackingPolicy.HoldLastView(false, .01f));
    }

    [Fact]
    public void PinchDoesNotChatterAndReleasesOnTrackingLoss()
    {
        Assert.False(TrackingPolicy.Pinched(true, .028f, false));
        Assert.True(TrackingPolicy.Pinched(true, .018f, false));
        Assert.True(TrackingPolicy.Pinched(true, .028f, true));
        Assert.False(TrackingPolicy.Pinched(true, .042f, true));
        Assert.False(TrackingPolicy.Pinched(false, .018f, true));
    }

    [Fact]
    public void TrackingRequiresRotationAndRecoversAfterPositionLoss()
    {
        Assert.Equal(Tracking.None, TrackingPolicy.Resolve(false, true, true));
        Assert.Equal(Tracking.Rotation, TrackingPolicy.Resolve(true, false, true));
        Assert.Equal(Tracking.Rotation, TrackingPolicy.Resolve(true, true, false));
        Assert.Equal(Tracking.Position, TrackingPolicy.Resolve(true, true, true));
    }

    [Fact]
    public void SelectedHostUsesRustIpv4ByteOrder()
    {
        Assert.True(Discovery.TryAddress(" 192.0.2.4 ", out var address));
        Assert.Equal(0xc0000204u, Discovery.HostNumber(address));
        foreach (var invalid in new[] { "192.168.01.2", "127.1", "1.2.3", "::1", "255.255.255.255", "224.0.0.1", "0.0.0.0" })
            Assert.False(Discovery.TryAddress(invalid, out _));
    }

    [Fact]
    public async Task DiscoveryRespondsOnlyToTheExpectedProtocol()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var host = new Host();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var server = host.Advertise(listener, timeout.Token);
        using var socket = new UdpClient(0);
        var endpoint = (IPEndPoint)listener.Client.LocalEndPoint!;
        await socket.SendAsync("AVTL/0 DISCOVER"u8.ToArray(), endpoint);
        await socket.SendAsync(Encoding.ASCII.GetBytes(Discovery.Query), endpoint);
        var packet = await socket.ReceiveAsync(timeout.Token);
        Assert.Equal(endpoint, packet.RemoteEndPoint);
        Assert.Equal(Environment.MachineName, Discovery.ParseReply(packet.Buffer));
        Assert.Null(Discovery.ParseReply("AVTL/1 PC <b>Fake</b>"u8.ToArray()));
        Assert.Null(Discovery.ParseReply("AVTL/1 PC "u8.ToArray()));
        Assert.Null(Discovery.WaitingClient("AVTL/1 WAIT mock.client"u8.ToArray()));
        await timeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server);
    }

    [Fact]
    public async Task DashboardContractRequiresExplicitTrustAndReadsRealEventShapes()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        var requests = Channel.CreateUnbounded<JsonElement>();
        var ready = new TaskCompletionSource();
        app.UseWebSockets();
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers["X-ALVR"] != "true") context.Response.StatusCode = 400;
            else await next(context);
        });
        app.MapGet("/api/version", () => "20.14.1");
        app.MapPost("/api/dashboard-request", async (HttpContext ctx) =>
        {
            var command = await ctx.Request.ReadFromJsonAsync<JsonElement>(token);
            if (command.ValueKind == JsonValueKind.String && command.GetString() == "GetSession") ready.SetResult();
            else await requests.Writer.WriteAsync(command, token);
        });
        app.MapGet("/api/events", async (HttpContext ctx) =>
        {
            using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
            await ready.Task.WaitAsync(token);
            var events = new[]
            {
                """{"event_type":{"id":"Session","data":{"client_connections":{"1234.client":{"current_ip":null,"trusted":false,"connection_state":"Disconnected"}}}}}""",
                """{"event_type":{"id":"StatisticsSummary","data":{"client_fps":72,"total_latency_ms":42.5,"video_mbits_per_sec":38.1}}}"""
            };
            foreach (var evt in events)
            {
                var bytes = Encoding.UTF8.GetBytes(evt);
                await socket.SendAsync(bytes.AsMemory(0, 10), WebSocketMessageType.Text, false, token);
                await socket.SendAsync(bytes.AsMemory(10), WebSocketMessageType.Text, true, token);
            }
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", token);
        });
        await app.StartAsync(token);
        using var host = new Host(new Uri(app.Urls.Single()).Port);
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var advertise = host.Advertise(listener, token);
        Client? device = null;
        Performance? sample = null;
        host.Clients += devices => device = Assert.Single(devices);
        host.Metrics += metrics => sample = metrics;
        await host.Watch(token);
        Assert.False(requests.Reader.TryRead(out _));
        Assert.Equal(new Client("1234.client", null, false, "Disconnected"), device);
        Assert.Equal(new Performance(72, 42.5, 38.1), sample);
        using var beam = new UdpClient(0);
        var pc = (IPEndPoint)listener.Client.LocalEndPoint!;
        await beam.SendAsync("AVTL/1 WAIT 1234.client"u8.ToArray(), pc);
        await beam.SendAsync(Encoding.ASCII.GetBytes(Discovery.Query), pc);
        await beam.ReceiveAsync(token);
        await host.Decline(device!, token);
        Assert.Equal("AVTL/1 DECLINE 1234.client", Encoding.ASCII.GetString((await beam.ReceiveAsync(token)).Buffer));
        Assert.Equal("RemoveEntry", (await requests.Reader.ReadAsync(token)).GetProperty("UpdateClientList").GetProperty("action").GetString());
        foreach (bool approve in new[] { true, false })
        {
            await host.UpdateClient(device!, approve, token);
            var update = (await requests.Reader.ReadAsync(token)).GetProperty("UpdateClientList");
            Assert.Equal("1234.client", update.GetProperty("hostname").GetString());
            Assert.Equal(approve ? "Trust" : "RemoveEntry", update.GetProperty("action").GetString());
        }
        await timeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => advertise);
    }
}
