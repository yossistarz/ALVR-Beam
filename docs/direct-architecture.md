# Direct streaming: architecture and roadmap

Decision record, 2026-12-31. **Make Direct the shared streaming path.**
Applications supply frames, the Streamer delivers them, and each XR client
presents them using its own runtime. V0.15.0 offers the new networking
SDK as a separate Direct connection. **Leave the registered SteamVR
driver and the existing SteamVR path alone.**

## Where things stand

| Component | Status |
|---|---|
| ALVR Beam V0.14.3 (`92f34a9`, Android build 40) | Released. Existing Direct and SteamVR backends, LAN and Tailscale discovery, separate input pairing, automatic Direct UDP packet sizing and Adaptive fixes. **Not** using the new SDK. |
| PC-first connection menu (V0.15.0, Android build 41) | Tested with synthetic TLS peers, Unity UI replay and isolated Windows startup. Physical menu and mode handoff still need verification. |
| Windows AR Space | Reference Direct producer. Dev `v0.5-rc1-31_12_2026` includes Auto window handoff. |
| `UdpWholePunchSdk` | Separate Go workspace. V0.15.0 builds `Native\Link` against its Go API for Windows x64 and Android ARM64. Synthetic traffic passed over Wi-Fi. Only the standalone SDK has been tested through a VPN shutdown. |
| Remote coordinator | Optional HTTPS polling service for discovery and setup. The older WebSocket provider remains independently configurable. |
| Other producers and XR clients | Roadmap, not current compatibility claims. XREAL Beam Pro remains the only client target for now. |

In particular, **Direct mode** means no SteamVR runtime is needed. **Tailscale
Direct** means the VPN has a peer-to-peer path, still through Tailscale on both
devices. **Direct QUIC** means the SDK selected an independent data path.
Discovery through one network does not force the stream to use that network.

## Target architecture

```text
 Windows AR Space    Other applications    Future SteamVR / OpenXR adapters
          \                  |                         /
                Producer SDK (local PC interface)
                    frames + optional depth down
                    poses + input + timing up
                              |
                    Windows Direct Streamer
            sessions, encoding, audio, budgets, diagnostics
                              |
                 Networking SDK (either endpoint)
          discovery -> trust -> signaling -> ICE -> QUIC
                              |
                 Platform-neutral XR session protocol
                  /                 |                 \
       XREAL Beam Pro         Android XR (later)    Meta Quest (later)
```

The diagram shows responsibilities, not one process or one repository. A
producer should not implement networking; the networking SDK should not know
about Unity, ALVR, headsets, codecs, or application launch paths. The streaming
protocol belongs to the streaming product and travels **over** the SDK.
Keep the producer and networking SDKs independently usable and eventually
publishable. A future client should not require changes to each producer.

## Connect to a PC before starting video

The intended experience is a Windows companion that can wait in the background
without first launching Direct or SteamVR. Connecting, starting a stream,
ending a stream, and disconnecting from the PC are separate actions.

1. Discover a PC or select a known one. Show one entry per trusted identity,
   not per IP address. Show availability and route separately.
2. Authenticate the PC session. Only then request capabilities, allowed
   applications and resumable sessions. This is not permission to inject input.
3. Offer **Start Direct Connection**, **Start SteamVR**
   and **Resume** when available. Show why a choice is unavailable. Support
   the phone and, on supported glasses, +/- to select and Multi to confirm.
4. Start the selected backend, check video compatibility and honor ALVR's
   explicit client-trust step. Negotiate the stream, then wait for a decoded
   frame. Only the PC chooses an executable. Direct auto-launch remains opt-in
   and gives an existing producer time to resume.
5. **Remember choice** is per PC and saved after the first decoded frame.
   **End stream** returns to the menu while its connection remains available.
   **Disconnect PC** closes the menu and returns to discovery. The current
   client must wait for another headset's stream to end. Never terminate
   SteamVR to make room for Direct.

V0.15.0 uses a separate menu TLS protocol on TCP 9946. An existing
input pairing can authenticate it; otherwise both sides approve a one-session
menu code. This is distinct from permanent SDK enrollment, ALVR trust and
keyboard/mouse authorization. Windows has **Choose on Beam**, **Direct** and
**SteamVR** startup preferences; explicit command-line flags override a launch.
Use the combined Windows build for switching in place. The current menu offers
one configured Direct app, not a general app catalog.

Install both packages from the [V0.16.1 release](https://github.com/yossistarz/ALVR-Beam/releases/tag/V0.16.1).
See [connection instructions](../README.md#connect) and
[`PcMenuServer.cs`](../Streamer/PcMenuServer.cs),
[`BeamClient.Menu.cs`](../Beam/Assets/BeamClient.Menu.cs) and
[`PcMenu.java`](../Beam/Assets/Plugins/Android/PcMenu.java).

**Next priorities (2027-01-02):** Investigate and fix keyboard performance
first, then implement takeover from another connected phone or Beam.

### TODO: Investigate keyboard slowdown during longer typing sessions

Typing becomes progressively slower as more text is entered. Sometimes the
keyboard only reflects pending changes after pressing **Done**. Reproduce
with synthetic text on the phone and Beam, comparing short and long sessions.
Check IME composition and UI updates separately from delivery to the PC;
measure latency and queue lengths without recording typed text.

### TODO: Switch an active stream to another phone or Beam

When an authenticated device selects a PC already streaming to another
device, show **PC in use** with **Wait** and **Disconnect other device and
connect here**. Require explicit confirmation from an authorized replacement
device. Normal connection attempts and automatic retries must never evict
the current device.

The PC should verify that the confirmed session is still current, release
held inputs, stop the old device's audio, video and input, and notify it
that the stream moved. Prevent automatic reconnection from taking it back.
Connect the replacement without waiting for the old user to exit. Keep
the running application open and enforce the replacement's own trust and
input permissions. Test cancellation, simultaneous requests, an unreachable
old device and a failed replacement connection.

### TODO: Test streaming without glasses

Offer **Test streaming** on a paired computer before connecting glasses.
See the [interactive Android / Beam preview](../mock/start.html#performance).
Its numbers and test conditions are simulated; it never connects to a PC.

The real test should work with no XR session or glasses attached. Send a
repeatable synthetic moving scene through the PC encoder, the selected
network route and the phone's hardware decoder at the chosen rate and
resolution. Do not capture the desktop, grant input, start SteamVR or
interrupt an active stream. Support cancel, timeout, disconnect and retry.

Show delivered frames, dropped frames, bitrate over time and separate
encode, network and decode timings. Suggest one change and offer a retest
without overwriting normal stream settings. Distinguish network round-trip
time from video latency. This cannot measure glasses display latency,
head tracking, reprojection or optical quality.

## Producer SDK: the PC application boundary

Today [BeamSession.cs](../SDK/BeamSession.cs) is a Windows x64 Unity
interface, paired with [BeamExchange.cs](../Streamer/BeamExchange.cs).
It uses local Windows-session shared memory and optional D3D11 texture sharing.
Any application implementing this contract can produce frames; it does not
automatically capture an arbitrary unmodified game or window.

- `Poll()` reports companion presence, mode, stream and wear state. Observers
  do not consume render signals. One active producer calls `WaitForPose` and
  `ReadFrame` for the latest coherent timestamp, negotiated eye dimensions and
  refresh rate, head and eye poses, frusta and available controller/hand input.
- `BeamFrame.TrackingMode` is the active glasses mode (3, 6 or 0 for unknown).
  `PositionTracked` means this sample has measured position, not neck-model
  translation or the last known point during a tracking interruption. Direct
  uses `/avtl/head/tracking/v1` in the same ALVR tracking packet: the three
  position fields carry the flags and two 24-bit words of the sample timestamp
  (low word first). The Streamer rejects mismatched samples and forwards
  `0x10` (3DoF), `0x20` (6DoF without position) or `0x60` (measured 6DoF) in
  the existing frame mask. Older clients without this record report unknown.
  This works without pairing PC input and does not change the camera pose.
- Direct input protocol 7 carries an Air mouse ray in authenticated input
  record `-16`. The two low 15-bit fields encode signed view-relative pitch
  and yaw in 1/64 degrees; bits 30 and 31 indicate the low tip and left button.
  The SDK reads the latest sample and uptime together at header offset 2264.
  It expires after 250 ms and is cleared by `-17`, disconnect, or a new
  session. No PC mouse actions travel on the tracking UDP channel. Fine zoom
  uses `-18` to keep Ctrl and wheel together on Windows.
- Previous Air mouse calibration (protocol 6): the active Direct producer calls
  `ReadAirTurn(focused)` on the main thread. Protocol 6 of the **paired TLS
  input connection** sends signed X/Y turns (right/down, 1/96 degree) as
  record `-15`. The local header stores the producer's session generation at
  byte 2240, heartbeat at 2248 and packed cumulative turn counts at 2256.
  A focused producer consumes each change once and projects it onto the
  current surface. An absent or expired (200 ms) lease falls back to relative
  mouse motion. Buttons, keys, zoom and ordinary desktop input are unchanged.
- Render left then right side by side. Submit both eyes with the **original
  pose timestamp**. Respect session generation, texture ownership and GPU
  fences. Same-adapter D3D11/NVENC can share a texture; other paths use
  asynchronous readback. Do not submit stale pixels after reconnection.
- Depth is optional and frame matched. A producer must explicitly tag inverse
  depth in alpha; ordinary alpha is not depth. Colour-only producers remain
  usable. Preserve the separate colour and depth budgets and the client's
  fallback when depth or positional tracking is unavailable.

**Later:** extract an engine-neutral producer API with a native C ABI, Unity
bindings, registration, capabilities and PC-controlled application selection.
Possible sources include Unreal, desktop capture, stereo media players, and
third-party applications. Multiple registered producers need explicit ownership
and handoff; they must not all write to the same frame slot.

### TODO: Direct application control profiles

[Try the offline Windows AR Space profile](../mock/remote.html#direct).
This is a design preview, not a new capability of the shipped protocol.
The Direct producer describes actions, not views or executable code. Beam
renders one supported base (Beam, Hands, Trackpad, Air mouse or Keyboard)
with a bounded shortcut strip, built-in icons, short labels and optional
gesture bindings. The app cannot replace navigation, audio, pairing, exit,
recenter or the base gesture set. Keep an obvious standard-layout fallback.

For a first version, support up to three actions: momentary press/release
or lockable modifiers. Tap to arm for one gesture, tap again to clear, swipe
down to lock across gestures, tap to unlock. Preserve shared modifiers until
the last owner releases them. Recognize a two-finger tap only on lift, never
after a pinch. Three-finger tap and directional swipe are distinct gestures.
Once zoom or drag starts, another contact must not trigger a shortcut.

Negotiate a version and supported slots. Validate the complete profile before
activation; reject duplicates, conflicting/reserved gestures, invalid chords,
oversize labels or unknown actions. Only the active Direct producer can
offer a profile. Send action IDs back over the authenticated control channel;
PC input still requires separate approval. Release all held actions on focus
loss, disconnect, producer change or profile replacement. No SteamVR changes.

### SteamVR and OpenXR

The Android app, Windows companion, discovery and parts of ALVR's protocol are
shared today. The two PC video pipelines are not interchangeable. SteamVR loads
the registered stock ALVR driver. Direct builds its own patched ALVR server
core and uses its own producer and encoder path. Build Direct from tracked
patches against the pinned revision, never by editing the submodule.

There is **no SteamVR driver replacement in the current plan**. A later
SteamVR producer adapter could deliver poses/input to SteamVR and submit its
rendered eyes to Direct. It would still need a driver or equivalent integration,
but need not own another encoder or networking stack. Evaluate an OpenXR bridge
or runtime separately: presenting views, frame timing, swapchains and input
are substantial compatibility work, not just a texture conversion.

## XR clients: keep device assumptions at the edge

Keep XREAL-specific MyGlasses launch, Unity tracking configuration, hardware
buttons, display layers, final timewarp and phone controls in the Beam client.
Continue using the supported XREAL runtime rather than taking ownership of
the glasses' USB devices. Preserve the 3DoF fallback. Rotation remains the
current first-run stabilization mode; the preference for Depth on supported
setups is not a shipped change to that default.

For future Android XR and Meta Quest clients, negotiate features instead of
checking a headset brand. Define versioned units, coordinate transforms,
clock/timestamp semantics, eye poses and projections, resolution and refresh
limits, codec profiles, depth support, tracking validity, controller and hand
capabilities, microphone and playback. Each client owns its decoder, rendering,
reprojection, permissions, focus and suspend/resume. Do not require a phone
screen, a particular controller layout, or XREAL's display timing in the wire
protocol. An unsupported optional feature must have a defined fallback.

## Networking SDK: one trust model, interchangeable providers

The separate `UdpWholePunchSdk` workspace contains the Go implementation,
`bindings\PunchClient.cs`, Windows x64 DLL, Android ARM64 shared library,
`peer` and `linktest` tools, test UIs, and a reference coordinator. Its README
is the build and API guide. Do not copy keys, device records, or private
deployment configuration into either source tree.

Both endpoints accept their own ordered list of providers. Run discovery
concurrently, show partial failures without hiding healthy results, and try
common providers in preference order. Retry unavailable services independently.
The public Go `Provider` interface supports `Name`, `Discover`, `Dial` and
`Serve`; it supplies a setup connection, not authorization. The native settings
currently select built-in providers by name.

| SDK provider | Discovery and signaling | New pairing |
|---|---|---|
| `lan` | Local IPv4 subnet discovery and TCP setup, port 31947 by default. No external service or Internet needed. | Yes, on the directly connected LAN only |
| `tailscale` | Windows queries the installed CLI and sends rotating, pair-specific 24-byte tags to online Android peers. Only a paired receiver can match them. UDP/TCP 31948 by default. | No |
| `remote` | Clients use outbound HTTPS/WebSocket connections to a configured service. Register or look up one opaque pair handle at a time, not an account-wide PC list. | No |

This is **not V0.14.3 discovery**. The released Streamer can advertise unpaired
PCs over Tailscale using UDP 9946. The SDK restricts discovery of new peers to
LAN. Missing Tailscale is normal; the provider is optional. LAN plus a
coordinator can work without Tailscale if a usable peer path exists.

### Identity, enrollment and configuration

- Each endpoint creates its own persistent key and certificate. Use the full
  certificate-derived identity for trust, independent of address or name.
  Pairing requires an on-link LAN connection checked centrally at both ends,
  not a provider claiming to be local. Both users compare the TLS-bound code
  and explicitly confirm. Never send that display code as a reusable credential.
- Store the approved peer certificate and pair-specific rendezvous material
  locally. Private keys stay on-device. Subsequent setup uses mutual TLS
  before exchanging ICE credentials and ephemeral QUIC certificates. This
  also applies on LAN. Forgetting a peer revokes its local trust and closes
  its sessions. A replaced identity requires fresh LAN pairing.
- The intended app settings are LAN, Tailscale and remote provider toggles,
  provider order, an optional coordinator URL **before connecting**, and
  automatic path selection. The Beam requests a suggestion after enrollment,
  not during it. The PC dialog offers an editable URL. No remote lookup is
  enabled by default, and the Beam never silently saves a peer's suggestion.
- Do not equate a test-app pairing with production enrollment. Define the
  upgrade path for saved ALVR input pins, mode preferences and ALVR trust.
  Do not silently convert discovery, menu access or a transport pairing into
  permission to inject keyboard and mouse input.

### Path selection and failure behavior

1. Prefer verified local connectivity. STUN tells a peer how its address
   appears externally, **not** whether two devices share a reachable LAN.
   A shared public IP is insufficient. A failed STUN lookup must not disable
   viable host paths.
2. Use ICE for actual bidirectional checks of available host, IPv6 and
   STUN-discovered endpoints. Prefer a working direct path. Hole punching
   creates a NAT mapping for the SDK's socket; reuse that socket for QUIC.
   A Tailscale mapping is not interchangeable with it.
3. If independent connectivity fails and both ends enable Tailscale, try
   encrypted QUIC over the overlay. Tailscale may choose its own direct or
   relayed route. A direct connection is not guaranteed on hotspots, carrier
   NAT, isolated Wi-Fi or corporate networks. Without a usable path, report
   failure. The reference coordinator does **not** relay media.
4. Close setup signaling once both sides agree on the path. An independent
   session should continue without it. Overlay sessions still require the
   VPN. Reconnection or a network change may require Tailscale to restart or
   another provider to be available. Current fallback is at setup, not
   seamless migration of an active stream.

### Coordinator ownership

Keep the common client protocol, SDK and generic handler public and reusable.
The current reference service has short-lived in-memory registrations and
bounded setup forwarding. It sees routing metadata, not the inner TLS
exchange or video. It is neither a trust authority nor a certificate escrow.
Users can host the [public polling handler](https://github.com/yossistarz/UdpWholePunchSdk/blob/v1.1.0/HTTP.md)
on a single HTTPS server. Deployment settings belong in a separate private
repository. No persistent WebSocket or storage account is required for HTTP.
The Beam fetches suggestions via `beam.coordinator.get.v1` on a separate,
paired LAN-only SDK request. A successful reply carries only the saved URL,
not credentials, trust records or pairing codes. The Beam checks the selected
URL's `/health` response natively before Save. It never uses a URL from an
unauthenticated discovery announcement.

## Encrypted Direct network settings

V0.15.1 combines the encrypted and standard routes in a single PC card.
The AVTL/3 discovery reply includes a short SDK identity hint and current
backend alongside the PC identity and name. These are display hints, not
authorization. Never combine two PCs by name. Older companions without the
hint can show separate rows. A saved PC can remain visible offline. The
Beam remembers up to 16 recent menu identities and names after video starts;
these records grant no permissions. The SDK certificate, TLS menu identity
and ALVR client ID serve different purposes. Stored credentials from the
standalone test app are not shared with the installed Beam app.

Optional `direct-link.json` lives in `%LOCALAPPDATA%\AVTL` on Windows and
Unity's `Application.persistentDataPath` on Android. Restart the companion
and rescan on the Beam after editing. Set `Providers` in priority order.
`{"Providers":["lan"],"STUN":[]}` disables external lookup. The defaults
are `["lan","tailscale"]`, STUN `stun:stun.cloudflare.com:3478`, and
`wlan0` for Android LAN discovery. For the legacy WebSocket service include
`"remote"` in `Providers` and set `Coordinator` to its HTTPS endpoint.
The GUI stores its separate HTTP provider choice in `coordinator.url.txt` on
Windows and the `pc.httpCoordinator` preference on Beam, not in `direct-link.json`.
Neither the identity directory nor the advertised name comes from this file.
New enrollment still requires LAN. No automatic firewall configuration is
performed.

The [adapter](../Native/Link/bridge.go) owns one QUIC connection. Its local
proxy address is `127.0.0.2`. Separate QUIC streams carry the existing TLS
menu and input protocol and the PC-initiated ALVR control socket. The
`ABL1` stream prefix lets ALVR's client speak first. Three datagram tags
separate announcement, video preflight/status and ALVR stream packets
(including video, depth, audio, microphone, tracking and statistics).
No peer selects a destination port. The PC ignores media until its
authenticated menu starts Direct. Backend shutdown and menu closure disable
forwarding. The legacy path retains the original sockets and packet sizing.

As of V0.15.2 the Beam still uses local UDP 29945, but the PC core binds a
fresh loopback socket before each handshake. Only the in-process adapter
receives its port, through a local callback after stream readiness. It
accepts media only on the registered route, and releases that route on
disconnect. A delayed teardown cannot unregister another port. Stream
senders hold weak references so an old audio callback cannot retain the socket.
Both discovery paths now share one background Tailscale status lookup.

## Implementation order and acceptance criteria

1. **Keep Encrypted Direct opt-in** until real streams and reconnection have
   been validated. Never downgrade encrypted Direct to legacy video on error.
2. **Check the whole session.** Verify that PC control is authenticated,
   ordered and gated by a trusted active stream, never a UDP discovery or
   media packet. Preserve pause, focus loss, release and explicit consent.
3. **Validate framing and performance.** The adapter uses 1,100-byte
   datagrams, including one tag byte. ALVR adds four bytes to its configured
   packet size, so encrypted sessions cap that setting at 1,095. Reliable
   traffic uses byte streams rather than the demo's message-size limit.
   Do not assume raw UDP packet settings apply. Preserve independent image
   and depth budgets, timestamps, GPU ownership and the adaptive controller.
   Report the signaling provider, actual path, latency, jitter, loss, stalls,
   negotiated size, target bitrate, and sent vs delivered payload separately.
4. **Prove the integrated result.** Repeat the [hardware test sequence](direct-transport-experiment.md#remaining-hardware-checks)
   with real media, tracking and controls. Cover declined/revoked peers,
   reconnects, optional provider failures, and mode changes. Resolve the
   separate 6DoF memory risk; an independent path cannot keep a killed client
   alive. Do not ship a claim based only on the synthetic test.
5. **Later:** host the optional coordinator, extract the producer SDK, build
   producer adapters, and add XR clients. Share transport, identity, capability
   negotiation, diagnostics and encoder work. Keep platform presentation and
   producer capture specific to their respective adapters.
