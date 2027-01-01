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
    public void PhonePauseWaitsForLateXrealHandoffButNotOrdinarySuspension()
    {
        var state = new GlassesHandoff();
        state.Pause(1,true);
        Assert.False(state.EndSession(1.2,false));
        Assert.True(state.Paused);
        Assert.False(state.EndSession(4,true));
        Assert.False(state.EndSession(4.05,false));
        state.Resume();
        Assert.False(state.EndSession(5,false));
        Assert.False(state.Paused);
        state.Pause(10,true);
        Assert.True(state.EndSession(11,false));
        Assert.False(state.EndSession(12,false));
        state.Pause(13,false);
        Assert.True(state.EndSession(13,false));
        state.Pause(14,false);
        Assert.False(state.EndSession(14,true));
    }

    [Fact]
    public void OfflineDeviceRecordsMaintainIndependentGrantsAndHistory()
    {
        var book=new DeviceBook();
        var first=book.Remember("Office",direct:"one");
        var other=book.Remember("Office",direct:"two");
        book.Remember("Input",input:"pc");
        Assert.Equal(3,book.devices.Count);
        book.Rename(first,"Desk");
        var united=book.Remember("Office",direct:"one",headset:"alvr",input:"pc",connected:true);
        Assert.Equal("Desk",united.Title);
        Assert.Equal(2,book.devices.Count);
        Assert.Equal(new[]{true,true,true},united.Grants);
        book.Revoke(united,2);
        Assert.Equal(new[]{true,true,false},united.Grants);
        Assert.Null(book.Match(input:"pc"));
        book.Revoke(united,-1);
        Assert.Equal(other,Assert.Single(book.devices));
        Assert.Null(book.Find(first.id));
        Assert.Contains(book.history,e=>e.id==first.id && e.what=="Forgotten");
        Assert.Equal("two",other.direct);
    }

    static byte[] VideoSession(int width = 2144, bool foveated = true, bool hdr = true,
        string state = "Disconnected", double? scale = null, int cachedWidth = 1920)
    {
        var session = new
        {
            client_connections = new { headset = new { current_ip = "127.0.0.1", trusted = true, connection_state = state } },
            openvr_config = new { eye_resolution_width = cachedWidth, enable_foveated_encoding = false, enable_hdr = false },
            session_settings = new { video = new
            {
                transcoding_view_resolution = new
                {
                    variant = scale.HasValue ? "Scale" : "Absolute", Scale = scale ?? 1,
                    Absolute = new { width, height = new { set = true, content = 1216 } }
                },
                emulated_headset_view_resolution = new { Absolute = new { width = 2144 } },
                preferred_fps = 90, foveated_encoding = new { enabled = foveated },
                encoder_config = new { hdr = new { enable_hdr = hdr, server_overrides_enable_hdr = true } }
            } }
        };
        return JsonSerializer.SerializeToUtf8Bytes(new { event_type = new { id = "Session", data = session } });
    }

    [Fact]
    public void VideoGuardDefersDuringUseAndDoesNotRetryUnconfirmedWrites()
    {
        using var host = new Host();
        using var manual = new Host(automaticCompatibility:false);
        Assert.Null(manual.Handle(VideoSession()));
        foreach (string state in new[] {"Connecting","Streaming","Disconnecting"})
            Assert.Null(host.Handle(VideoSession(state:state)));
        Assert.NotNull(host.Handle(VideoSession()));
        Assert.Null(host.Handle(VideoSession()));
        Assert.Null(host.Handle(VideoSession(1600,false,false)));
        var correction = Assert.Single(host.Handle(VideoSession(1600,true,false))!);
        Assert.Equal("foveated_encoding.enabled",correction.Field);
        Assert.Equal(false,correction.Value);
        Assert.Null(host.Handle(VideoSession(1600,false,false)));
        host.Handle("""{"event_type":{"id":"ServerRequestsSelfRestart"}}"""u8.ToArray());
        Assert.Null(host.Handle(VideoSession()));
    }

    [Fact]
    public void OnlyAnUnansweredFirstVideoCheckAllowsManualFallback()
    {
        var probe = new VideoProbe();
        probe.Receive(probe.Query+" READY broken 0");
        Assert.True(probe.CanSkip);
        Assert.Null(probe.Server);
        probe.Receive(probe.Query+" "+VideoProbe.Waiting);
        Assert.False(probe.CanSkip);
        foreach (string refusal in new[] {VideoProbe.Busy,VideoProbe.Blocked})
        {
            var check = new VideoProbe();
            check.Receive(check.Query+" "+refusal);
            Assert.False(check.CanSkip);
            Assert.NotNull(check.Error);
            Assert.Null(check.Server);
        }
        Assert.False(new VideoProbe(Guid.NewGuid().ToString("N")).CanSkip);
    }

    [Fact]
    public async Task DirectReconnectWaitsForThePreviousSessionButRejectsOtherPeers()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var host = new Host(direct:true);
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var advertise = host.Advertise(listener,timeout.Token);
        using var beam = new UdpClient(0);
        async Task Check(VideoProbe probe)
        {
            await beam.SendAsync(Encoding.ASCII.GetBytes(probe.Query),(IPEndPoint)listener.Client.LocalEndPoint!);
            var packet = await beam.ReceiveAsync(timeout.Token);
            probe.Receive(Encoding.ASCII.GetString(packet.Buffer));
        }

        var reconnect = new VideoProbe();
        host.Handle(VideoSession(state:"Streaming"));
        await Check(reconnect);
        Assert.True(reconnect.Responded);
        Assert.Null(reconnect.Error);
        Assert.Null(reconnect.Server);
        host.Handle(VideoSession(state:"Disconnecting"));
        await Check(reconnect);
        Assert.Null(reconnect.Error);
        Assert.Null(reconnect.Server);
        host.Handle(VideoSession(1920,false,false));
        await Check(reconnect);
        Assert.NotNull(reconnect.Server);

        host.Handle("""{"event_type":{"id":"Session","data":{"client_connections":{"other":{"current_ip":"192.0.2.4","trusted":true,"connection_state":"Streaming"}}}}}"""u8.ToArray());
        var other = new VideoProbe();
        await Check(other);
        Assert.NotNull(other.Error);
        Assert.Null(other.Server);
        await timeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => advertise);
    }

    [Fact]
    public async Task VideoProbeRequiresTheRightAttemptAndARefreshedDriverAfterRestart()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var host = new Host();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var advertise = host.Advertise(listener,timeout.Token);
        using var beam = new UdpClient(0);
        var endpoint = (IPEndPoint)listener.Client.LocalEndPoint!;
        async Task Check(VideoProbe check)
        {
            await beam.SendAsync(Encoding.ASCII.GetBytes(check.Query),endpoint);
            var packet = await beam.ReceiveAsync(timeout.Token);
            check.Receive(Encoding.ASCII.GetString(packet.Buffer));
        }
        var probe = new VideoProbe();
        await Check(probe);
        Assert.True(probe.Responded);
        Assert.Null(probe.Server);
        host.Handle(VideoSession());
        await Check(probe);
        Assert.Null(probe.Server);
        host.Handle(VideoSession(1920,false,false,cachedWidth:2144));
        await Check(probe);
        Assert.NotNull(probe.Server);
        var retry = new VideoProbe(probe.Server);
        retry.Receive(probe.Query+" "+VideoProbe.Ready(Guid.NewGuid().ToString("N"),0,false));
        Assert.False(retry.Responded);
        await Check(retry);
        Assert.Null(retry.Server);
        Assert.Null(retry.Error);
        using var next = new Host();
        await timeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => advertise);
        using var nextTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serving = next.Advertise(listener,nextTimeout.Token);
        Assert.Null(next.Handle(VideoSession(2144,false,false,scale:1.25)));
        await beam.SendAsync(Encoding.ASCII.GetBytes(retry.Query),endpoint);
        retry.Receive(Encoding.ASCII.GetString((await beam.ReceiveAsync(nextTimeout.Token)).Buffer));
        Assert.NotNull(retry.Server);
        Assert.NotEqual(probe.Server,retry.Server);
        Assert.Equal(1536,retry.SourceLimit);
        var loop = new VideoProbe(probe.Server);
        loop.Receive(loop.Query+" "+VideoProbe.Ready(retry.Server!,0,true));
        Assert.NotNull(loop.Error);
        Assert.Null(loop.Server);
        await nextTimeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => serving);
    }

    [Fact]
    public async Task DashboardCorrectsOnlyUnsafeVideoFieldsAndReadsBackBeforeReady()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        var commands = Channel.CreateUnbounded<JsonElement>();
        var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.UseWebSockets();
        app.MapGet("/api/version",() => "20.14.1");
        app.MapPost("/api/dashboard-request",async (HttpContext request) =>
        {
            var command = await request.Request.ReadFromJsonAsync<JsonElement>(token);
            await commands.Writer.WriteAsync(command,token);
        });
        app.MapGet("/api/events",async (HttpContext ctx) =>
        {
            using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
            await socket.SendAsync(VideoSession(),WebSocketMessageType.Text,true,token);
            await confirmed.Task.WaitAsync(token);
            await socket.SendAsync(VideoSession(1920,false,false),WebSocketMessageType.Text,true,token);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",token);
        });
        await app.StartAsync(token);
        using var host = new Host(new Uri(app.Urls.Single()).Port);
        var status = new List<string>();
        host.VideoStatus += status.Add;
        var watch = host.Watch(token);
        Assert.Equal("GetSession",(await commands.Reader.ReadAsync(token)).GetString());
        var values = (await commands.Reader.ReadAsync(token)).GetProperty("SetValues").EnumerateArray()
            .ToDictionary(item => string.Join(".",item.GetProperty("path").EnumerateArray()
                .Select(part => part.GetProperty("Name").GetString())),item => item.GetProperty("value"));
        Assert.Equal(4,values.Count);
        Assert.Equal(1920,values["session_settings.video.transcoding_view_resolution.Absolute.width"].GetInt32());
        Assert.False(values["session_settings.video.transcoding_view_resolution.Absolute.height.set"].GetBoolean());
        Assert.False(values["session_settings.video.foveated_encoding.enabled"].GetBoolean());
        Assert.False(values["session_settings.video.encoder_config.hdr.enable_hdr"].GetBoolean());
        Assert.Equal("GetSession",(await commands.Reader.ReadAsync(token)).GetString());
        Assert.DoesNotContain(status,s => s.Contains("verified"));
        confirmed.SetResult();
        await watch;
        Assert.Contains(status,s => s.Contains("applied and verified"));
        Assert.False(commands.Reader.TryRead(out _));
    }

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
    public void GlassesLevelsUseHardwareBoundsAndRequireConfirmation()
    {
        int count = 3, actual = 1;
        var writes = new List<int>();
        var tint = new GlassesLevel((ref int n) => { n = count; return true; },
            (ref int level) => { level = actual; return true; },
            level => { writes.Add(level); return true; });
        Assert.False(tint.Request(1));
        Assert.True(tint.Refresh());
        Assert.Empty(writes);
        Assert.False(tint.Request(-1));
        Assert.False(tint.Request(3));
        Assert.True(tint.Request(2));
        Assert.False(tint.Request(0));
        Assert.Equal(1,tint.Value);
        Assert.False(tint.Refresh());
        Assert.Equal(1,tint.Value);
        Assert.True(tint.Request(0));
        actual = 0;
        Assert.True(tint.Refresh());
        Assert.Equal(0,tint.Value);
        count = 0;
        Assert.False(tint.Refresh());
        Assert.False(tint.Request(0));
        Assert.Equal(new[] {2,0},writes);
    }

    [Fact]
    public void GlassesButtonCyclesFromReportedTintAndWrapsWithoutRepeatingPendingWrites()
    {
        int value = 2, writes = 0;
        var tint = new GlassesLevel((ref int n) => { n = 3; return true; },
            (ref int n) => { n = value; return true; },
            n => { value = n; writes++; return true; });
        Assert.True(tint.Cycle());
        Assert.Equal(0,value);
        Assert.False(tint.Cycle());
        Assert.Equal(1,writes);
        Assert.True(tint.Refresh());
        Assert.True(tint.Cycle());
        Assert.Equal(1,value);
    }

    [Fact]
    public void UnsupportedOrDeniedGlassesControlsDoNotAssumeAWorkingLevel()
    {
        var missing = new GlassesLevel((ref int n) => throw new EntryPointNotFoundException(),
            (ref int level) => throw new InvalidOperationException(),_ => throw new InvalidOperationException());
        Assert.False(missing.Refresh());
        Assert.False(missing.Request(0));
        var brightness = new GlassesLevel((ref int n) => { n = 8; return true; },
            (ref int value) => { value = 7; return true; },_ => false);
        Assert.True(brightness.Refresh());
        Assert.False(brightness.Request(6));
        Assert.Equal(7,brightness.Value);
        Assert.Equal(-1,brightness.Requested);
    }

    [Fact]
    public void TrackingRequiresRotationAndRecoversAfterPositionLoss()
    {
        Assert.False(TrackingPolicy.UsePosition(false,6));
        Assert.False(TrackingPolicy.UsePosition(true,3));
        Assert.True(TrackingPolicy.UsePosition(true,6));
        Assert.Equal(Tracking.None, TrackingPolicy.Resolve(false, true, true));
        Assert.Equal(Tracking.Rotation, TrackingPolicy.Resolve(true, false, true));
        Assert.Equal(Tracking.Rotation, TrackingPolicy.Resolve(true, true, false));
        Assert.Equal(Tracking.Position, TrackingPolicy.Resolve(true, true, true));
    }

    [Fact]
    public void SelectedHostUsesRustIpv4ByteOrder()
    {
        Assert.True(Discovery.TryAddress("100.97.1.20", out _));
        Assert.True(Discovery.TryAddress(" 192.0.2.4 ", out var address));
        Assert.Equal(0xc0000204u, Discovery.HostNumber(address));
        foreach (var invalid in new[] { "192.168.01.2", "127.1", "1.2.3", "::1", "255.255.255.255", "224.0.0.1", "0.0.0.0" })
            Assert.False(Discovery.TryAddress(invalid, out _));
    }

    [Fact]
    public void TailnetAnnouncesOnlyToOnlineAndroidDevicesAndReportsTheActivePath()
    {
        using var json = JsonDocument.Parse("""
        {"BackendState":"Running","Self":{"TailscaleIPs":["100.64.0.1"]},"Peer":{
          "a":{"Online":true,"OS":"android","TailscaleIPs":["fd00::1","100.64.0.2"],"Active":true,"CurAddr":"endpoint","Relay":"region"},
          "b":{"Online":true,"OS":"android","TailscaleIPs":["100.64.0.3"],"Active":true,"CurAddr":"","Relay":"region"},
          "c":{"Online":true,"OS":"android","TailscaleIPs":["100.127.255.254"],"Active":false,"Relay":"region"},
          "d":{"Online":true,"OS":"windows","TailscaleIPs":["100.64.0.5"]},
          "e":{"Online":false,"OS":"android","TailscaleIPs":["100.64.0.6"]},
          "f":{"Online":true,"OS":"android","TailscaleIPs":["100.128.0.1","192.0.2.4"]},
          "g":{"Online":true,"OS":"android","TailscaleIPs":["100.64.0.1"]}
        }}
        """);
        var snapshot = Tailnet.Parse(json.RootElement)!;
        Assert.Equal(3, snapshot.Android.Count);
        Assert.Equal(Discovery.DirectRoute, snapshot.Android[IPAddress.Parse("100.64.0.2")]);
        Assert.Equal(Discovery.RelayRoute, snapshot.Android[IPAddress.Parse("100.64.0.3")]);
        Assert.Equal(Discovery.UnknownRoute, snapshot.Android[IPAddress.Parse("100.127.255.254")]);
        using var stopped = JsonDocument.Parse("""{"BackendState":"Stopped"}""");
        Assert.Null(Tailnet.Parse(stopped.RootElement));
    }

    [Fact]
    public void TailnetRequiresReplyFromAnnouncingPeerAndPrefersLocalRoute()
    {
        var pending = new Dictionary<IPAddress, string>();
        var requests = new List<IPAddress>();
        var vpn = IPAddress.Parse("100.88.1.3");
        var lan = IPAddress.Parse("192.0.2.4");
        byte[] reply = Encoding.ASCII.GetBytes(Discovery.IdentityPrefix + Host.Identity([1,2]) + " Office");
        byte[] hello = Encoding.ASCII.GetBytes(Discovery.Announcement + Discovery.RelayRoute);
        DiscoveredPc? Receive(IPAddress ip, byte[] bytes, int port = Discovery.Port) =>
            TailnetScan.Receive(pending, new IPEndPoint(ip,port), bytes, requests.Add);
        Assert.Null(Receive(vpn, reply));
        Assert.Null(Receive(lan, hello));
        Assert.Null(Receive(vpn, "AVTL/2 HERE invalid"u8.ToArray()));
        Assert.Empty(requests);
        Assert.Null(Receive(vpn, hello, 43456));
        Assert.Equal(vpn, Assert.Single(requests));
        Assert.Null(Receive(vpn, reply, 43456));
        Assert.Null(Receive(IPAddress.Parse("100.88.1.4"), reply));
        var pc = Receive(vpn,reply)!;
        Assert.Equal(Discovery.RelayRoute,pc.Route);
        Assert.Null(Receive(vpn,reply));
        var hosts = new List<DiscoveredPc> { pc };
        Assert.True(Discovery.AddHost(hosts, Discovery.ParseHost(lan,reply)!));
        Assert.Equal(lan,Assert.Single(hosts).Address);
        Assert.False(Discovery.AddHost(hosts, pc));
        Assert.Equal(lan,Assert.Single(hosts).Address);
    }

    [Fact]
    public void NewDiscoveryUsesIdentityAcrossRoutesAndKeepsSameNamedPcsSeparate()
    {
        var hosts = new List<DiscoveredPc>();
        var first = IPAddress.Parse("192.0.2.10");
        var vpn = IPAddress.Parse("100.97.1.20");
        var other = IPAddress.Parse("192.0.2.11");
        var id = Host.Identity([1,2,3]);
        Assert.Equal("19c6197e2140b9d034fb20b9ac7bb753", id);
        byte[] Reply(string value) => Encoding.UTF8.GetBytes(Discovery.IdentityPrefix + value + " PC");
        Assert.True(Discovery.AddHost(hosts,Discovery.ParseHost(first,"AVTL/1 PC PC"u8.ToArray())!));
        Assert.True(Discovery.AddHost(hosts,Discovery.ParseHost(first,Reply(id))!));
        Assert.False(Discovery.AddHost(hosts,Discovery.ParseHost(vpn,Reply(id))!));
        Assert.False(Discovery.AddHost(hosts,Discovery.ParseHost(vpn,"AVTL/1 PC PC"u8.ToArray())!));
        Assert.Equal(id,Assert.Single(hosts).Id);
        Assert.True(Discovery.AddHost(hosts,Discovery.ParseHost(other,Reply(Host.Identity([4,5,6])))!));
        Assert.Equal(2,hosts.Count);
        Assert.Null(Discovery.ParseHost(other,Reply("not-an-id")));
    }

    [Fact]
    public void ComputerCardsGroupByIdentityAndSelectIndependentRoutes()
    {
        var id = Host.Identity([1,2,3]);
        var tag = new string('a',32);
        var lan = IPAddress.Parse("192.0.2.21");
        var network = new List<DiscoveredPc>();
        byte[] Reply(string text) => Encoding.ASCII.GetBytes(Discovery.CatalogPrefix + text);
        var classic = Encoding.ASCII.GetBytes(Discovery.IdentityPrefix + id + " Studio");
        Assert.True(Discovery.AddHost(network, Discovery.ParseHost(lan, classic)!));
        Assert.True(Discovery.AddHost(network, Discovery.ParseHost(lan, Reply($"{id} {tag} 2 Studio"))!));
        Assert.False(Discovery.AddHost(network, Discovery.ParseHost(lan, classic)!));
        var peer = new DiscoveredPc(DirectLink.Proxy, "Studio") { LinkId = new string('a',64), LinkPaired = true };
        network.Add(peer);
        var card = Assert.Single(PcCard.Group(network));
        Assert.True(card.Saved);
        Assert.Equal(PcMenuState.Steam,card.DefaultMode);
        Assert.Equal(lan,card.Target(PcMenuState.Steam)!.Address);
        Assert.Null(card.Target(PcMenuState.Steam)!.LinkId);
        var encrypted = card.Target(PcMenuState.Direct)!;
        Assert.Equal(DirectLink.Proxy,encrypted.Address);
        Assert.Equal(id,encrypted.Id);
        Assert.Equal(peer.LinkId,encrypted.LinkId);
        peer.Offline = true;
        Assert.Null(card.Target(PcMenuState.Direct));
        Assert.Equal(lan,card.Target(PcMenuState.Direct,true)!.Address);
        network.Add(new DiscoveredPc(IPAddress.Parse("192.0.2.22"), "Studio",Host.Identity([4,5])));
        Assert.Equal(2,PcCard.Group(network).Count);
        Assert.Null(Discovery.ParseHost(lan,Reply($"{id} invalid 1 Studio")));
        Assert.Null(Discovery.ParseHost(lan,Reply($"{id} {tag} 7 Studio")));
    }

    [Fact]
    public async Task DiscoveryRespondsOnlyToTheExpectedProtocol()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var host = new Host(direct:true) { ServerId = Host.Identity([1,2,3]) };
        host.DirectUnavailable();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var server = host.Advertise(listener, timeout.Token);
        using var socket = new UdpClient(0);
        var endpoint = (IPEndPoint)listener.Client.LocalEndPoint!;
        await socket.SendAsync("AVTL/0 DISCOVER"u8.ToArray(), endpoint);
        await socket.SendAsync(Encoding.ASCII.GetBytes(Discovery.Query), endpoint);
        var packet = await socket.ReceiveAsync(timeout.Token);
        Assert.Equal(endpoint, packet.RemoteEndPoint);
        Assert.Equal(Environment.MachineName, Discovery.ParseReply(packet.Buffer));
        await socket.SendAsync(Encoding.ASCII.GetBytes(Discovery.IdentityQuery), endpoint);
        var pc = Discovery.ParseHost(endpoint.Address, (await socket.ReceiveAsync(timeout.Token)).Buffer);
        Assert.Equal(host.ServerId, pc?.Id);
        Assert.Equal(Environment.MachineName, pc?.Name);
        host.LinkTag = new string('b',32);
        host.ActiveMode = PcMenuState.Direct;
        await socket.SendAsync(Encoding.ASCII.GetBytes(Discovery.CatalogQuery), endpoint);
        var catalog = Discovery.ParseHost(endpoint.Address, (await socket.ReceiveAsync(timeout.Token)).Buffer)!;
        Assert.Equal(host.ServerId,catalog.Id);
        Assert.Equal(host.LinkTag,catalog.LinkTag);
        Assert.Equal(PcMenuState.Direct,catalog.ActiveMode);
        var probe = new VideoProbe();
        await socket.SendAsync(Encoding.ASCII.GetBytes(probe.Query), endpoint);
        probe.Receive(Encoding.ASCII.GetString((await socket.ReceiveAsync(timeout.Token)).Buffer));
        Assert.Contains("Direct is unavailable", probe.Error);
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
