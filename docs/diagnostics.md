# Latency indicator and freeze diagnostics

## What "10 / 99 ms" means

The status bar shows the **median / 95th-percentile round-trip time** of the last up to 100
heartbeat pings: phone → PC → phone. The phone pings every 2 s, so this covers about the last 3 minutes.
"10 / 99" means half of the pings came back within 10 ms, and 1 in 20 took 99 ms or more.

- **Included:** Wi-Fi in both directions, the router, the PC's network stack, and how quickly the phone's page
  handles the reply. Host processing is negligible: about 0.3 ms on loopback.
- **Not included:** touch sampling on the phone, frame batching (up to one frame, 16 ms), Windows
  applying the input, and the display. What you feel is higher than the RTT.
- **Idle bias:** these pings mostly happen while the phone sits idle between gestures. Phones put Wi-Fi to
  sleep between packets, so idle pings show wake-up delay that doesn't occur during continuous touch
  input. A high p95 alone doesn't mean the touchpad is slow.

## Diagnostics mode

Turn on **Settings › Diagnostics** on the phone, and optionally run the host with `--diagnostics`
(`npm.cmd run dev -- --diagnostics`). Everything stays in memory on the phone and in the console: no
pointer positions, no input contents, and nothing is sent anywhere. While it is on, the phone pings 4×
per second so short stalls are visible. A **DIAG n** badge counts recorded events.

| Recorded as | Meaning | Measured by |
|---|---|---|
| Network delay, phone → PC | A ping took ≥ 250 ms longer than usual to reach the PC. **This is the direction that freezes the cursor.** | Host receive timestamp in the pong vs. the recent minimum (clock offset cancels out) |
| Network delay, PC → phone | A pong took ≥ 250 ms longer than usual to come back (explains RTT spikes, doesn't freeze the cursor) | Same, other direction |
| PC received nothing | The host saw ≥ 750 ms without any message, although the phone sends 4 per second | Host gap between messages, reported in the next pong |
| Phone page busy | The page skipped animation frames for ≥ 250 ms, or handled a touch event ≥ 150 ms late | `requestAnimationFrame` gaps and `performance.now() - event.timeStamp` |
| PC host stalled | The host process stalled ≥ 100 ms (GC pause, CPU or thread-pool starvation) | 50 ms timer lateness on the host, while a phone is connected (M1.8: the timer doesn't run otherwise) |
| Windows input slow | A `SendInput` call took ≥ 20 ms (e.g. a slow low-level input hook from other software) | Timing around each call |
| Phone send backlog | Motion was held back ≥ 100 ms because the socket's send buffer was full: the link stalled | Time from the first held-back frame until the buffer drained |

One freeze usually shows up in several rows. Read them together:

| Pattern | Likely cause |
|---|---|
| phone → PC delay + PC received nothing (+ send backlog) | Network: Wi-Fi retransmissions, power save, roaming/scanning, interference, a router or PC Wi-Fi adapter hiccup |
| PC received nothing + phone page busy | The phone's browser stalled; Safari stopped running the page |
| PC host stalled (console shows `host stalled …`) | The PC: CPU load, GC, power-saving states |
| Windows input slow (console shows `Windows input call took …`) | Windows or other software hooking input |
| Nothing recorded during a freeze you felt | Something after `SendInput`, such as the foreground app or the display, or a cause below the thresholds |

**Procedure:** turn diagnostics on, use the touchpad normally until a freeze happens, then open Settings
and look at the newest events and their times. Screenshot the panel. Pause/resume the test with **Reset diagnostics**.

## Leads for the reported 1-2 s freezes (unconfirmed)

These are hypotheses for the diagnostics to confirm or rule out. None of them has been observed yet.

- **Periodic Wi-Fi scans.** Both Windows (WLAN AutoConfig, location services) and iOS scan for networks
  periodically while connected. Each scan stalls traffic for hundreds of ms or more. Freezes at regular
  intervals, e.g. about every 60 s, would point here.
- **Wi-Fi power saving on the laptop**, especially on battery: try with the charger connected, or set
  the wireless adapter's power saving to maximum performance.
- **TCP retransmission.** The WebSocket runs over TCP, so a lost packet holds back everything behind it until
  it is retransmitted (often 200 ms+, doubling on repeat loss). The cursor then jumps to catch up.
- **2.4 GHz interference or a weak signal:** compare with 5 GHz closer to the router.
- **Endpoint-security/VPN filter drivers** inspecting traffic.

The pointer-motion algorithm is unchanged. Nothing so far indicates it causes the freezes.
