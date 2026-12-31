# Direct transport and memory experiments: 2026-12-31

**Status: independent paired SDK traffic survived VPN shutdown.**
Baseline: ALVR Beam V0.14.3. The separate `UdpWholePunchSdk` workspace
contains the Windows and Android CLI builds, `Test-Loopback.ps1`, and the
two-device instructions in its README. These results are from the standalone
SDK, **not** integrated ALVR video. The decision is to integrate it into
Direct, not replace SteamVR. See the [architecture record](direct-architecture.md).

## Question

Can we use Tailscale to introduce the two devices, then carry the session over
our own direct connection with less jitter, fewer disconnects or less load on
the Beam? Can that connection survive Tailscale stopping?

Tailscale's **Direct** label means no relay, not that traffic bypasses the VPN.
ALVR Beam's **Direct** mode means no SteamVR. Neither proves an independent
network path.

## What we observed

- On the original remote laptop path, small probes averaged about 230 ms round
  trip and peaked at 476 ms. Larger probes averaged about 200 ms. These are
  latency samples, not a bandwidth measurement.
- The tested Tailscale path carried 1,280-byte IPv4 packets without
  fragmentation; 1,281 bytes failed. That corresponds to ALVR's 1,248-byte
  setting after 28 bytes of IPv4/UDP and 4 bytes of ALVR overhead. Measure
  each new path; QUIC has different overhead.
- Android recorded ten low-memory kills of Tailscale in about 17 minutes,
  then killed ALVR Beam four seconds after the last one. Almost all 3 GiB of
  swap was used. The XREAL service accounted for about 2.45 GiB of swap.
  This does not establish a leak or explain every disconnect. After recovery,
  announcements, discovery and video preflight reached the Beam again.

## Hardware results

The SDK trials used the home workstation and the Beam Pro on a phone hotspot.
The original streaming laptop was on the same home network but was not the
sender in these trials. Its route can differ. These were short, sequential
synthetic bursts with return traffic, not an optical or endurance test.

| Target Mbps | Independent offered / delivered Mbps | VPN offered / delivered Mbps | Independent / VPN p95 RTT (ms) | Independent / VPN loss (%) |
|---:|---:|---:|---:|---:|
| 5 | 5.00 / 5.00 | 5.00 / 5.00 | 45 / 55 | 0 / 0 |
| 10 | 10.00 / 9.98 | 10.00 / 10.00 | 43 / 49 | 0.14 / 0 |
| 20 | 20.00 / 19.96 | 19.12 / 19.12 | 42 / 70 | 0.17 / 0 |
| 30 | 29.91 / 29.89 | 29.58 / 29.58 | 46 / 100 | 0.09 / 0 |
| 50 | 25.75 / 25.69 | 49.58 / 49.58 | 62 / 68 | 0.24 / 0 |

The independent path had lower measured p95 RTT, but did not consistently
deliver more throughput. The 50 Mbps trial offered only 25.75 Mbps; the
shortfall was not 50% packet loss. Investigate sender pacing, congestion
control and changing mobile conditions. In the combined 30/50 Mbps runs,
41,811,000 independent payload bytes coincided with 15,480 Tailscale TX bytes
including signaling/debugging, versus 65,283,336 VPN TX bytes for 59,373,600
payload bytes over the overlay.

**Paired application test:** With Tailscale off, LAN discovery, matching codes
and approval on both screens established trust. The six-second trial delivered
3,749,000 of 3,749,000 bytes. On the hotspot, Tailscale rediscovered the paired
PC without re-pairing and independent QUIC delivered the same result. A repeat
sent 3,748,000 payload bytes with an 8,344-byte overlay TX increase.

**VPN-off test:** The user disconnected Tailscale on the Beam during a
60-second run. Of 37,499,000 bytes sent, 37,489,000 arrived (4.998 Mbps,
0.027% loss). During 50.5 seconds of failed Tailscale probes, Windows recorded
50 reliable replies, 49 additional reverse datagrams and 30,619,000 bytes of
forward progress over 49 seconds. No sampled second had zero progress. This
proves survival for that established path, not recovery after a NAT change.

## Integrated adapter check

`Tests\DirectLink.ps1` ran the candidate Go adapter on Windows and a paired
Beam Pro over Wi-Fi. A temporary ADB reverse connection exchanged ICE setup
messages, then closed before the measurement. The Beam received 3,000 of
3,000 synthetic 1,099-byte payloads (3,297,000 bytes) in a sender interval
of 3.06 seconds and returned a receipt over QUIC. This did not use the
installed app's identity, its pairing dialogs, the encoder, or the decoder.
Separate loopback tests on Windows and ARM64 Android covered both stream
directions, discovery, status, gating, maximum payload and oversize rejection.
The integrated VPN-off test with a real producer remains outstanding.

## Separate memory investigation

Android reported repeated low-memory kills. The XREAL system service accounted
for about 82% of swapped bytes in one sample. Swap, resident memory, process
PSS and GPU allocations are not independent totals. Do not add them together.

On Air 2 Ultra, a temporary profileable build alternated 6DoF and 3DoF twice
while idle, first stationary and then worn with motion. No video or decoder
was active. Unity reported about 68 MiB allocated, with about 2 MiB managed.
The native heap grew about 8-9 MiB/s in 6DoF and returned to 73-74 MiB in
3DoF. In the worn test it rose from 206 to 368 MiB in 18 seconds and dropped
to 73 MiB after switching back. Perfetto attributed about 189 MiB of sampled
growth in one 20-second window to XREAL `libnr_api.so`, versus about 1 MiB
elsewhere. Trace buffers overran during teardown; the separate heap counters
continued. The same pattern before streaming rules out the video path as a
necessary trigger. This does not establish an unbounded leak or its exact
cause inside the library. The original signed release was restored.

Investigate a 3DoF idle/menu policy that restores the saved tracking preference
for streaming, plus XREAL SDK controls and a minimal vendor reproduction.
Do not silently disable 6DoF in streams. The separate decoder shutdown path
also warrants investigation on reconnect; it cannot explain idle growth.

## SDK boundary

Keep discovery, signaling, connectivity, transport and diagnostics independent
of Unity rendering and ALVR. Start with a Tailscale signaling provider using
the existing private connection. Later, a self-hosted provider (for example,
Azure) could replace it without changing the data path. No deployment URLs,
credentials or device identities belong in the public repository.

1. **Discover and authenticate.** Keep Wi-Fi discovery and Tailscale
   announcements. Treat names, addresses and server IDs as hints, not proof
   of identity. Preserve explicit trust and pairing.
2. **Find a working path.** Use an established ICE implementation to exchange
   candidates through signaling and check actual bidirectional reachability.
   Prefer LAN, then direct public IPv6 or a working UDP NAT mapping. STUN
   discovers mapped endpoints; it cannot decide whether two devices share a
   LAN. If STUN is unavailable, still try reachable host candidates.
3. **Carry traffic.** Use the successful socket and mapping, not a new socket
   or Tailscale's own NAT mapping. Evaluate QUIC with DATAGRAM support for
   time-sensitive media and tracking, and reliable streams for control and
   input. Keep encryption and peer verification. If no independent path
   works, fall back to the existing Tailscale transport, direct or relayed.
4. **Verify independence.** Android previously rejected explicit Wi-Fi
   network binding with the VPN active. Verify the selected route and actual
   traffic, not just socket creation. Keep the NAT mapping alive and handle
   network changes. Moving video alone is insufficient: ALVR's TCP control
   channel and the separate TLS input link must also survive before we can
   call a production session independent of Tailscale.

## Remaining hardware checks

1. Record a fresh-boot baseline for available memory, swap, CPU and thermals
   on the Beam. Record whether the glasses and MyGlasses are active. Use the
   same conditions for both paths. Leave the production app and pairing intact.
2. Check same-Wi-Fi connectivity first, then put the Beam on a separate
   network such as a mobile hotspot. Include the original streaming laptop.
   Record whether the actual Tailscale pair is direct or relayed.
3. Exchange candidates over Tailscale and establish an independent path.
   Record the selected candidate types, setup time and usable datagram size.
   If no path works, record why and verify fallback rather than labeling the
   fallback a successful direct connection.
4. Compare identical synthetic frame bursts over both paths at **5, 10, 20,
   30 and 50 Mbps**, with small return traffic to simulate tracking. Use the
   same duration and frame cadence. Record offered vs delivered Mbps, RTT
   percentiles, jitter, loss, stalls, reconnects, CPU, memory, swap and thermal
   behavior. Keep only local, redacted results. Stop increasing load if the
   connection or device becomes unstable.
5. With the user's agreement, use USB or independent local logging before
   disconnecting Tailscale on the Beam. Check that both datagrams and reliable
   messages continue in both directions. Losing ADB over Tailscale is not
   evidence that the test stream stopped. Restore the prior VPN state.
6. Repeat the promising rate long enough to cover the previous failure
   window (at least 20 minutes). Compare memory trends and Android exit
   reasons, not just peak throughput.

**Release gate:** Repeat with actual Direct video, depth, audio, head and hand
tracking, menu, paired input and reconnects. Verify automatic fallback,
unavailable providers, packet limits and sustained resource usage before
claiming production independence from Tailscale.
