package main

import (
	"bytes"
	"context"
	"io"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"os"
	"runtime"
	"strconv"
	"testing"
	"time"

	punch "github.com/yossistarz/UdpWholePunchSdk"
)

func TestCoordinatorReplyOnlyExposesSavedURL(t *testing.T) {
	const endpoint = "https://coordinator.example.org"
	var peer punch.Peer
	get := coordinatorHandler(endpoint)
	data, err := get(t.Context(), peer, coordinatorMethod, nil)
	if err != nil || string(data) != endpoint {
		t.Fatal("missing saved endpoint")
	}
	if _, err = get(t.Context(), peer, "unknown", nil); err == nil {
		t.Fatal("unhandled method")
	}
	if _, err = get(t.Context(), peer, coordinatorMethod, []byte("extra")); err == nil {
		t.Fatal("unexpected payload")
	}
	for _, url := range []string{"", "https://user@example.org", endpoint + "?query=bad", "http://example.org"} {
		if b, _ := coordinatorHandler(url)(t.Context(), peer, coordinatorMethod, nil); len(b) != 0 {
			t.Fatal("invalid configuration shared")
		}
	}
}

func TestCoordinatorCompatibility(t *testing.T) {
	s := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		switch r.URL.Path {
		case "/health":
			io.WriteString(w, `{"service":"udpwholepunch","apiVersion":1,"status":"ok"}`)
		case "/next/health":
			io.WriteString(w, `{"service":"udpwholepunch","apiVersion":2,"status":"ok"}`)
		case "/other/health":
			io.WriteString(w, `{"apiVersion":1,"status":"ok"}`)
		default:
			http.Redirect(w, r, "/health", 302)
		}
	}))
	defer s.Close()
	for url, want := range map[string]int{s.URL: 1, s.URL + "/next/": 2, s.URL + "/other": -2, s.URL + "/redirect": 0, s.URL + "?key=bad": -1, "http://example.org": -1} {
		if got := checkCoordinator(url, s.Client()); got != want {
			t.Errorf("got %d, expected %d", got, want)
		}
	}
}

func TestSharedTailnetRefresh(t *testing.T) {
	var n node
	for _, unavailable := range []string{"", "invalid"} {
		n.updateTailnet("100.64.0.1 100.64.0.2 100.64.0.3")
		local, peers, err := n.tailnetStatus(t.Context())
		if err != nil || local.String() != "100.64.0.1" || len(peers) != 2 || peers[1].String() != "100.64.0.3" {
			t.Fatal("missing shared tailnet addresses")
		}
		n.updateTailnet("100.64.0.1")
		if _, peers, err = n.tailnetStatus(t.Context()); err != nil || len(peers) != 0 {
			t.Fatal("offline peers retained")
		}
		n.updateTailnet(unavailable)
		if _, _, err = n.tailnetStatus(t.Context()); err != punch.ErrUnavailable {
			t.Fatal("stale interface retained")
		}
	}
}

// The operator connects these two loopback endpoints using paired ADB reverse.
// Only setup uses the test signaler. No application identity or trust is used.
func TestDeviceBridge(t *testing.T) {
	raw := os.Getenv("BEAM_LINK_TEST_PORT")
	if raw == "" {
		t.Skip("no paired ADB test channel")
	}
	port, err := strconv.ParseUint(raw, 10, 16)
	if err != nil || port == 0 {
		t.Fatal("invalid test port")
	}
	address := netip.AddrPortFrom(production.local, uint16(port))
	ctx, cancel := context.WithTimeout(t.Context(), 35*time.Second)
	defer cancel()
	server := runtime.GOOS == "windows"
	var signal net.Conn
	if server {
		l, err := net.ListenTCP("tcp4", net.TCPAddrFromAddrPort(address))
		if err != nil {
			t.Fatal(err)
		}
		defer l.Close()
		l.SetDeadline(time.Now().Add(18 * time.Second))
		t.Log("Ready for paired ADB setup")
		signal, err = l.Accept()
		if err != nil {
			t.Fatal(err)
		}
	} else {
		signal, err = net.DialTimeout("tcp4", address.String(), 3*time.Second)
		if err != nil {
			t.Fatal(err)
		}
	}
	s, err := punch.Connect(ctx, punch.NewSignaler(signal, server), punch.Config{Server: server, Route: punch.Direct, UDPReadBuffer: mediaReadBuffer})
	signal.Close()
	if err != nil {
		t.Fatal(err)
	}
	defer s.Close()
	// Leave installed applications and their ports alone.
	ports := production
	ports.control, ports.companion = 39943, 39946
	ports.stream, ports.send, ports.hello = 39945, 39944, 39947
	u, err := net.ListenUDP("udp4", net.UDPAddrFromAddrPort(netip.AddrPortFrom(ports.local, ports.stream)))
	if err != nil {
		t.Fatal(err)
	}
	defer u.Close()
	u.SetDeadline(time.Now().Add(10 * time.Second))
	br := &bridge{ports: ports, server: server, session: s}
	br.enable(true)
	if server && !br.registerMedia(0, ports.stream) {
		t.Fatal("media registration failed")
	}
	ready := make(chan struct{})
	done := make(chan error, 1)
	go func() { done <- br.run(ctx, func() { close(ready) }) }()
	select {
	case <-ready:
	case err := <-done:
		t.Fatal(err)
	case <-ctx.Done():
		t.Fatal(ctx.Err())
	}
	target := netip.AddrPortFrom(ports.proxy, ports.send)
	payload := bytes.Repeat([]byte{0x5a}, maxPacket-1)
	var buf [maxPacket]byte
	send := func(p []byte) {
		t.Helper()
		if _, err := u.WriteToUDPAddrPort(p, target); err != nil {
			t.Fatal(err)
		}
	}
	receive := func() []byte {
		t.Helper()
		n, from, err := u.ReadFromUDPAddrPort(buf[:])
		if err != nil || from != target {
			t.Fatal("media channel failed", err)
		}
		return buf[:n]
	}
	const total = 3000
	if server {
		if string(receive()) != "ready" {
			t.Fatal("missing return path")
		}
		start := time.Now()
		tick := time.NewTicker(time.Millisecond)
		defer tick.Stop()
		for range total {
			<-tick.C
			send(payload)
		}
		for range 4 {
			send([]byte("end"))
			time.Sleep(15 * time.Millisecond)
		}
		n, err := strconv.Atoi(string(receive()))
		if err != nil || n < total*9/10 {
			t.Fatal("insufficient delivery", n)
		}
		t.Logf("Delivered %d/%d full-size datagrams in %v", n, total, time.Since(start))
	} else {
		time.Sleep(300 * time.Millisecond)
		send([]byte("ready"))
		n := 0
		for {
			p := receive()
			if string(p) == "end" {
				break
			}
			if !bytes.Equal(p, payload) {
				t.Fatal("corrupt payload")
			}
			n++
		}
		for range 3 {
			send([]byte(strconv.Itoa(n)))
			time.Sleep(20 * time.Millisecond)
		}
		t.Logf("Received %d bytes", n*len(payload))
	}
	cancel()
	if err := <-done; err != nil {
		t.Fatal(err)
	}
}

func TestDirectChannels(t *testing.T) {
	ctx, cancel := context.WithTimeout(t.Context(), 15*time.Second)
	defer cancel()
	pc := production
	pc.local, pc.proxy = netip.MustParseAddr("127.0.0.11"), netip.MustParseAddr("127.0.0.12")
	beam := pc
	beam.local, beam.proxy = netip.MustParseAddr("127.0.0.13"), netip.MustParseAddr("127.0.0.14")
	a, b := net.Pipe()
	defer a.Close()
	defer b.Close()
	ready := make(chan *bridge, 2)
	done := make(chan error, 2)
	start := func(c net.Conn, server bool, ports endpoints) {
		s, err := punch.Connect(ctx, punch.NewSignaler(c, server), punch.Config{Server: server, Route: punch.Loopback, UDPReadBuffer: mediaReadBuffer})
		if err != nil {
			done <- err
			return
		}
		defer s.Close()
		br := &bridge{ports: ports, session: s, server: server}
		done <- br.run(ctx, func() { ready <- br })
	}
	go start(a, true, pc)
	go start(b, false, beam)
	var host *bridge
	for range 2 {
		select {
		case br := <-ready:
			if br.server {
				host = br
			}
		case err := <-done:
			t.Fatal(err)
		case <-ctx.Done():
			t.Fatal(ctx.Err())
		}
	}
	a.Close()
	b.Close()
	addr := netip.AddrPortFrom
	tcp := func(from, to endpoints, port uint16) {
		t.Helper()
		l, err := net.ListenTCP("tcp4", net.TCPAddrFromAddrPort(addr(to.local, port)))
		if err != nil {
			t.Fatal(err)
		}
		defer l.Close()
		deadline := time.Now().Add(2 * time.Second)
		l.SetDeadline(deadline)
		client, err := net.DialTimeout("tcp4", addr(from.proxy, port).String(), time.Second)
		if err != nil {
			t.Fatal(err)
		}
		defer client.Close()
		client.SetDeadline(deadline)
		remote, err := l.AcceptTCP()
		if err != nil {
			t.Fatal(err)
		}
		defer remote.Close()
		remote.SetDeadline(deadline)
		if remote.RemoteAddr().(*net.TCPAddr).AddrPort().Addr() != to.proxy {
			t.Fatal("lost proxy identity")
		}
		for _, pair := range [][2]net.Conn{{remote, client}, {client, remote}} {
			payload := bytes.Repeat([]byte("ordered"), 10000)
			got := make([]byte, len(payload))
			if _, err := pair[0].Write(payload); err != nil {
				t.Fatal(err)
			}
			if _, err := io.ReadFull(pair[1], got); err != nil || !bytes.Equal(payload, got) {
				t.Fatal("stream mismatch", err)
			}
		}
	}
	udp := func(ip netip.Addr, port uint16) *net.UDPConn {
		t.Helper()
		c, err := net.ListenUDP("udp4", net.UDPAddrFromAddrPort(addr(ip, port)))
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { c.Close() })
		return c
	}
	exchange := func(from, to *net.UDPConn, dst netip.AddrPort, data []byte, allowed bool) netip.AddrPort {
		t.Helper()
		if _, err := from.WriteToUDPAddrPort(data, dst); err != nil {
			t.Fatal(err)
		}
		wait := 2 * time.Second
		if !allowed {
			wait = 150 * time.Millisecond
		}
		to.SetReadDeadline(time.Now().Add(wait))
		var buf [2048]byte
		n, src, err := to.ReadFromUDPAddrPort(buf[:])
		if !allowed {
			if e, ok := err.(net.Error); !ok || !e.Timeout() {
				t.Fatal("unexpected delivery", err)
			}
		} else if err != nil || !bytes.Equal(data, buf[:n]) {
			t.Fatal("datagram mismatch", err)
		}
		return src
	}
	tcp(beam, pc, pc.companion)
	hello, welcome := udp(beam.local, beam.control), udp(pc.local, pc.control)
	announcement := make([]byte, 56)
	exchange(hello, welcome, addr(beam.proxy, beam.hello), announcement, false)
	if host.registerMedia(0, pc.stream) {
		t.Fatal("media registered before Direct approval")
	}
	host.enable(true)
	tcp(pc, beam, beam.control)
	if exchange(hello, welcome, addr(beam.proxy, beam.hello), announcement, true).Addr() != pc.proxy {
		t.Fatal("wrong discovery address")
	}
	query, service := udp(beam.local, 0), udp(pc.local, pc.companion)
	reply := exchange(query, service, addr(beam.proxy, beam.companion), []byte("AVTL/1 VIEW"), true)
	if exchange(service, query, reply, []byte("AVTL/1 GAME"), true) != addr(beam.proxy, beam.companion) {
		t.Fatal("wrong status port")
	}
	old, rx := udp(pc.local, pc.stream), udp(beam.local, beam.stream)
	if !host.registerMedia(0, pc.stream) {
		t.Fatal("first stream registration failed")
	}
	exchange(rx, old, addr(beam.proxy, beam.send), []byte("first stream"), true)
	tx := udp(pc.local, 0)
	port := tx.LocalAddr().(*net.UDPAddr).AddrPort().Port()
	if host.registerMedia(0, port) || !host.registerMedia(pc.stream, 0) {
		t.Fatal("active stream replaced without disconnect")
	}
	exchange(rx, old, addr(beam.proxy, beam.send), []byte("disconnected"), false)
	if !host.registerMedia(0, port) || host.registerMedia(pc.stream, 0) {
		t.Fatal("stale disconnect affected new stream")
	}
	exchange(old, rx, addr(pc.proxy, pc.send), []byte("stale video"), false)
	exchange(tx, rx, addr(pc.proxy, pc.send), make([]byte, maxPacket), false)
	if exchange(tx, rx, addr(pc.proxy, pc.send), bytes.Repeat([]byte{88}, maxPacket-1), true) != addr(beam.proxy, beam.send) {
		t.Fatal("wrong media port")
	}
	exchange(rx, tx, addr(beam.proxy, beam.send), []byte("tracking"), true)
	host.enable(false)
	if host.streamPort() != 0 {
		t.Fatal("stale route after menu close")
	}
	exchange(rx, tx, addr(beam.proxy, beam.send), []byte("paused"), false)
	cancel()
	for range 2 {
		select {
		case err := <-done:
			if err != nil {
				t.Fatal(err)
			}
		case <-time.After(3 * time.Second):
			t.Fatal("bridge did not stop")
		}
	}
}
