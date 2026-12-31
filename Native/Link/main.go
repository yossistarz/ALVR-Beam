package main

/*
#include <stdint.h>
*/
import "C"

import (
	"context"
	"encoding/json"
	"net/http"
	"net/netip"
	"strings"
	"sync"
	"sync/atomic"
	"time"
	"unsafe"

	punch "github.com/yossistarz/UdpWholePunchSdk"
)

type event struct {
	Type                  string
	ID, Name, Code, Route string `json:",omitempty"`
	Paired                bool   `json:",omitempty"`
	Request               uint64 `json:",omitempty"`
	URL                   string `json:",omitempty"`
}

type node struct {
	client     *punch.Client
	server     bool
	ctx        context.Context
	close      context.CancelFunc
	events     chan event
	active     atomic.Pointer[bridge]
	busy       atomic.Bool
	mu         sync.Mutex
	request    uint64
	answer     chan bool
	tailnet    atomic.Pointer[tailnetSnapshot]
	lookupMu   sync.Mutex
	stopLookup context.CancelFunc
}

type tailnetSnapshot struct {
	local netip.Addr
	peers []netip.Addr
}

func (n *node) updateTailnet(addresses string) {
	var snapshot tailnetSnapshot
	for i, raw := range strings.Fields(addresses) {
		ip, err := netip.ParseAddr(raw)
		if err != nil {
			n.tailnet.Store(nil)
			return
		}
		if i == 0 {
			snapshot.local = ip
		} else {
			snapshot.peers = append(snapshot.peers, ip)
		}
	}
	n.tailnet.Store(&snapshot)
}

func (n *node) tailnetStatus(context.Context) (netip.Addr, []netip.Addr, error) {
	snapshot := n.tailnet.Load()
	if snapshot == nil || !snapshot.local.IsValid() {
		return netip.Addr{}, nil, punch.ErrUnavailable
	}
	return snapshot.local, snapshot.peers, nil
}

var nodes sync.Map
var serial atomic.Uint64

func lookup(id C.uint64_t) *node {
	v, _ := nodes.Load(uint64(id))
	n, _ := v.(*node)
	return n
}

func (n *node) emit(e event) {
	select {
	case n.events <- e:
	case <-n.ctx.Done():
	}
}

func (n *node) confirm(ctx context.Context, peer punch.Peer, code string) bool {
	id := serial.Add(1)
	answer := make(chan bool, 1)
	n.mu.Lock()
	if n.answer != nil {
		n.mu.Unlock()
		return false
	}
	n.request, n.answer = id, answer
	n.mu.Unlock()
	defer func() {
		n.mu.Lock()
		n.answer = nil
		n.mu.Unlock()
		n.emit(event{Type: "clear", Request: id})
	}()
	n.emit(event{Type: "confirm", Request: id, Code: code, Name: peer.Name})
	select {
	case ok := <-answer:
		return ok
	case <-ctx.Done():
		return false
	case <-n.ctx.Done():
		return false
	}
}

func (n *node) attach(ctx context.Context, peer punch.Peer, session *punch.Session) {
	b := &bridge{server: n.server, ports: production, session: session}
	if !n.active.CompareAndSwap(nil, b) {
		return
	}
	err := b.run(ctx, func() {
		n.emit(event{Type: "connected", ID: session.PeerID, Name: peer.Name, Route: session.Provider + " / " + string(session.Route)})
	})
	n.active.CompareAndSwap(b, nil)
	if err != nil {
		n.emit(event{Type: "unavailable"})
	} else {
		n.emit(event{Type: "closed"})
	}
}

//export beam_coordinator_check
func beam_coordinator_check(endpoint *C.char) C.int {
	if endpoint == nil {
		return -1
	}
	return C.int(checkCoordinator(C.GoString(endpoint), http.DefaultClient))
}

//export beam_link_open
func beam_link_open(raw *C.char, server C.int) C.uint64_t {
	var settings struct {
		punch.Settings
		SharedTailnet bool
		PollingURL    string
	}
	if raw == nil || json.Unmarshal([]byte(C.GoString(raw)), &settings) != nil {
		return 0
	}
	// A manually configured WebSocket coordinator and the app's HTTP
	// coordinator may coexist; never point one at the other's endpoint.
	opts, err := settings.Options()
	if err != nil {
		return 0
	}
	if settings.PollingURL != "" {
		httpProvider, err := punch.NewHTTPPolling(settings.PollingURL, nil)
		if err != nil {
			return 0
		}
		opts.Providers = append(opts.Providers, httpProvider)
	}
	n := &node{server: server != 0, events: make(chan event, 128)}
	if !n.server {
		opts.Transport.UDPReadBuffer = mediaReadBuffer
	} else {
		opts.OnLANRequest = coordinatorHandler(settings.PollingURL)
	}
	if n.server && settings.SharedTailnet {
		for _, provider := range opts.Providers {
			if ts, ok := provider.(*punch.Tailscale); ok {
				ts.Status = n.tailnetStatus
			}
		}
	}
	n.ctx, n.close = context.WithCancel(context.Background())
	opts.Confirm = n.confirm
	opts.OnPair = func(peer punch.Peer, err error) {
		if err == nil {
			n.emit(event{Type: "paired", ID: peer.ID, Name: peer.Name})
		}
	}
	n.client, err = punch.NewClient(opts)
	if err != nil {
		n.close()
		return 0
	}
	id := serial.Add(1)
	nodes.Store(id, n)
	if n.server {
		n.emit(event{Type: "identity", ID: n.client.Self().ID})
		go func() {
			for _, p := range n.client.Paired() {
				n.emit(event{Type: "saved", ID: p.ID, Name: p.Name, Paired: true})
			}
			n.client.Serve(n.ctx, n.attach)
		}()
	}
	return C.uint64_t(id)
}

//export beam_link_suggestions
func beam_link_suggestions(id, request C.uint64_t) C.int {
	n := lookup(id)
	if n == nil || n.server {
		return 0
	}
	n.lookupMu.Lock()
	defer n.lookupMu.Unlock()
	if n.stopLookup != nil {
		n.stopLookup()
		n.stopLookup = nil
	}
	if request != 0 {
		ctx, cancel := context.WithTimeout(n.ctx, 6*time.Second)
		n.stopLookup = cancel
		go func() {
			defer cancel()
			n.suggestions(ctx, uint64(request))
		}()
	}
	return 1
}

//export beam_link_forget
func beam_link_forget(id C.uint64_t, peer *C.char) C.int {
	n := lookup(id)
	if n == nil || peer == nil {
		return 0
	}
	key := C.GoString(peer)
	for _, p := range n.client.Paired() {
		if p.ID == key && n.client.Forget(key) == nil {
			return 1
		}
	}
	return 0
}

//export beam_link_tailnet
func beam_link_tailnet(id C.uint64_t, addresses *C.char) {
	if n := lookup(id); n != nil && n.server && addresses != nil {
		n.updateTailnet(C.GoString(addresses))
	}
}

//export beam_link_close
func beam_link_close(id C.uint64_t) {
	if v, ok := nodes.LoadAndDelete(uint64(id)); ok {
		v.(*node).close()
	}
}

//export beam_link_enable
func beam_link_enable(id C.uint64_t, enabled C.int) C.int {
	if n := lookup(id); n != nil && n.server {
		if b := n.active.Load(); b != nil {
			b.enable(enabled != 0)
			return 1
		}
	}
	return 0
}

//export beam_link_media_port
func beam_link_media_port(id C.uint64_t, previous, next C.uint16_t) C.int {
	if n := lookup(id); n != nil && n.server {
		if b := n.active.Load(); b != nil && b.registerMedia(uint16(previous), uint16(next)) {
			return 1
		}
	}
	return 0
}

//export beam_link_confirm
func beam_link_confirm(id, request C.uint64_t, allow C.int) {
	if n := lookup(id); n != nil {
		n.mu.Lock()
		defer n.mu.Unlock()
		if n.request == uint64(request) && n.answer != nil {
			select {
			case n.answer <- allow != 0:
			default:
			}
		}
	}
}

//export beam_link_poll
func beam_link_poll(id C.uint64_t, data unsafe.Pointer, capacity C.int) C.int {
	if n := lookup(id); n != nil && data != nil {
		select {
		case e := <-n.events:
			buf, _ := json.Marshal(e)
			if len(buf) <= int(capacity) {
				return C.int(copy(unsafe.Slice((*byte)(data), len(buf)), buf))
			}
		default:
		}
	}
	return 0
}

//export beam_link_start
func beam_link_start(id C.uint64_t, target *C.char, pair C.int) C.int {
	n := lookup(id)
	if n == nil || n.server || target == nil || !n.busy.CompareAndSwap(false, true) {
		return 0
	}
	peer := C.GoString(target)
	go func() {
		defer n.busy.Store(false)
		if peer == "" {
			for _, p := range n.client.Paired() {
				n.emit(event{Type: "saved", ID: p.ID, Name: p.Name, Paired: true})
			}
			report, _ := n.client.Discover(n.ctx)
			for _, d := range report.Devices {
				n.emit(event{Type: "device", ID: d.ID, Name: d.Name, Paired: d.Paired, Route: d.Providers[0]})
			}
			n.emit(event{Type: "done"})
			return
		}
		if pair != 0 {
			device, err := n.client.Pair(n.ctx, peer)
			if err != nil {
				n.emit(event{Type: "declined"})
				return
			}
			n.emit(event{Type: "paired", ID: device.ID, Name: device.Name})
		}
		s, err := n.client.Connect(n.ctx, peer)
		if err != nil {
			n.emit(event{Type: "failed"})
			return
		}
		defer s.Close()
		n.attach(n.ctx, punch.Peer{ID: peer}, s)
	}()
	return 1
}

func main() {}
