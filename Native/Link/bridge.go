package main

import (
	"context"
	"errors"
	"io"
	"net"
	"net/netip"
	"sync"
	"sync/atomic"
	"time"

	"github.com/quic-go/quic-go"
	punch "udpwholepunch.local/sdk"
)

// Only local ALVR sockets use these ports. No port or destination comes from
// the wire. The inner TLS menu and input channels remain independent streams.
const (
	announce = iota
	status
	media
	maxPacket       = 1100
	mediaReadBuffer = 2 << 20
)

type endpoints struct {
	local, proxy                            netip.Addr
	control, companion, stream, send, hello uint16
}

var production = endpoints{netip.MustParseAddr("127.0.0.1"), netip.MustParseAddr("127.0.0.2"),
	9943, 9946, 29945, 29944, 29943}

type bridge struct {
	server    bool
	ports     endpoints
	enabled   atomic.Bool
	session   *punch.Session
	udp       [3]*net.UDPConn
	requester atomic.Uint32
	mediaPort atomic.Uint32
}

func (b *bridge) enable(enabled bool) {
	b.enabled.Store(enabled)
	if !enabled {
		b.mediaPort.Store(0)
	}
}

// Only the local server core can register its bound port. An old stream's
// shutdown must not clear the registration of a newer stream.
func (b *bridge) registerMedia(previous, next uint16) bool {
	if !b.server || (previous == 0) == (next == 0) || !b.enabled.Load() {
		return false
	}
	if !b.mediaPort.CompareAndSwap(uint32(previous), uint32(next)) {
		return false
	}
	if !b.enabled.Load() {
		b.mediaPort.CompareAndSwap(uint32(next), 0)
		return false
	}
	return true
}

func (b *bridge) streamPort() uint16 {
	if b.server {
		return uint16(b.mediaPort.Load())
	}
	return b.ports.stream
}

func (b *bridge) run(ctx context.Context, ready func()) error {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	stop := context.AfterFunc(b.session.Context(), cancel)
	defer stop()
	p := b.ports
	ports := [3]uint16{p.hello, p.companion, p.send}
	listen := p.companion
	if b.server {
		ports = [3]uint16{0, 0, p.send}
		listen = p.control
	}
	for i, port := range ports {
		conn, err := net.ListenUDP("udp4", net.UDPAddrFromAddrPort(netip.AddrPortFrom(p.proxy, port)))
		if err != nil {
			return err
		}
		defer conn.Close()
		b.udp[i] = conn
		if i == media {
			_ = conn.SetReadBuffer(mediaReadBuffer)
		}
	}
	l, err := net.ListenTCP("tcp4", net.TCPAddrFromAddrPort(netip.AddrPortFrom(p.proxy, listen)))
	if err != nil {
		return err
	}
	defer l.Close()
	var workers sync.WaitGroup
	workers.Go(func() { b.listen(ctx, l); cancel() })
	workers.Go(func() { b.accept(ctx); cancel() })
	workers.Go(func() { b.receive(ctx); cancel() })
	for i := range b.udp {
		if b.server && i == announce {
			continue
		}
		workers.Go(func() { b.send(ctx, i); cancel() })
	}
	ready()
	<-ctx.Done()
	l.Close()
	for _, u := range b.udp {
		u.Close()
	}
	workers.Wait()
	return nil
}

func (b *bridge) send(ctx context.Context, i int) {
	var packet [maxPacket + 1]byte
	packet[0] = byte(i)
	for ctx.Err() == nil {
		n, src, err := b.udp[i].ReadFromUDPAddrPort(packet[1:])
		if err != nil {
			return
		}
		if !src.Addr().IsLoopback() || n == 0 || n >= maxPacket {
			continue
		}
		switch i {
		case announce:
			if src.Port() != b.ports.control || n != 56 {
				continue
			}
		case status:
			if b.server {
				if src.Port() != b.ports.companion {
					continue
				}
			} else {
				b.requester.Store(uint32(src.Port()))
			}
		case media:
			if src.Addr() != b.ports.local || src.Port() != b.streamPort() {
				continue
			}
		}
		if b.server && !b.enabled.Load() {
			continue
		}
		if err := b.session.SendDatagram(packet[:n+1]); err != nil {
			return
		}
	}
}

func (b *bridge) receive(ctx context.Context) {
	for {
		buf, err := b.session.ReceiveDatagram(ctx)
		if err != nil {
			return
		}
		if len(buf) < 2 || len(buf) > maxPacket || b.server && !b.enabled.Load() {
			continue
		}
		var port uint16
		switch buf[0] {
		case announce:
			if !b.server || len(buf) != 57 {
				continue
			}
			port = b.ports.control
		case status:
			port = b.ports.companion
			if !b.server {
				port = uint16(b.requester.Load())
			}
			if port == 0 || len(buf) > 113 {
				continue
			}
		case media:
			port = b.streamPort()
			if port == 0 {
				continue
			}
		default:
			continue
		}
		_, _ = b.udp[buf[0]].WriteToUDPAddrPort(buf[1:], netip.AddrPortFrom(b.ports.local, port))
	}
}

func (b *bridge) listen(ctx context.Context, listener *net.TCPListener) {
	var wg sync.WaitGroup
	defer wg.Wait()
	slots := make(chan struct{}, 8)
	for {
		c, err := listener.AcceptTCP()
		if err != nil {
			return
		}
		if !c.RemoteAddr().(*net.TCPAddr).IP.IsLoopback() || b.server && !b.enabled.Load() {
			c.Close()
			continue
		}
		select {
		case slots <- struct{}{}:
		default:
			c.Close()
			continue
		}
		wg.Go(func() {
			defer func() { <-slots }()
			defer c.Close()
			s, err := b.session.OpenStream()
			if err != nil {
				return
			}
			// ALVR's PC initiates the connection but the Beam speaks first.
			if _, err := s.Write([]byte("ABL1")); err != nil {
				s.CancelRead(1)
				s.CancelWrite(1)
				return
			}
			relay(ctx, c, s)
		})
	}
}

func (b *bridge) accept(ctx context.Context) {
	var wg sync.WaitGroup
	defer wg.Wait()
	slots := make(chan struct{}, 8)
	for {
		s, err := b.session.AcceptStream(ctx)
		if err != nil {
			return
		}
		select {
		case slots <- struct{}{}:
		default:
			s.CancelRead(1)
			s.CancelWrite(1)
			continue
		}
		wg.Go(func() {
			defer func() { <-slots }()
			var marker [4]byte
			s.SetReadDeadline(time.Now().Add(4 * time.Second))
			if _, err := io.ReadFull(s, marker[:]); err != nil || string(marker[:]) != "ABL1" {
				s.CancelRead(1)
				s.CancelWrite(1)
				return
			}
			s.SetReadDeadline(time.Time{})
			port := b.ports.control
			if b.server {
				port = b.ports.companion
			}
			d := net.Dialer{LocalAddr: &net.TCPAddr{IP: b.ports.proxy.AsSlice()}, Timeout: 3 * time.Second}
			c, err := d.DialContext(ctx, "tcp4", netip.AddrPortFrom(b.ports.local, port).String())
			if err != nil {
				s.CancelRead(1)
				s.CancelWrite(1)
				return
			}
			defer c.Close()
			relay(ctx, c, s)
		})
	}
}

func relay(ctx context.Context, c net.Conn, s *quic.Stream) {
	end := make(chan error, 2)
	go func() { _, err := io.Copy(c, s); end <- err }()
	go func() { _, err := io.Copy(s, c); end <- err }()
	var err error
	select {
	case err = <-end:
	case <-ctx.Done():
		err = ctx.Err()
	}
	c.Close()
	s.CancelRead(0)
	if err == nil || errors.Is(err, net.ErrClosed) {
		s.Close()
	} else {
		s.CancelWrite(1)
	}
}
