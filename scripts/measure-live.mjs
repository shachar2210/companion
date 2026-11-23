// What Live video costs the host, end to end (M2.2). Read-only for the owner's setup: the console host in a dry run on
// loopback, Local HTTPS with this run's own throwaway certificate, a throwaway state folder; the "phone" is this script
// (a minimal WebSocket client that acknowledges frames without decoding them). The dry run's Live source is a synthetic,
// always-moving test pattern of 1920 × 1080 (a large change every 5 s) through the real scaler, NV12 conversion and
// Windows' H.264 encoder: never this PC's screen. Desktop Duplication's own cost needs the real desktop: see
// LiveBenchmark (opt-in) and docs/screen-preview.md §18.
//
// Usage: npm run measure:live [-- --seconds 30] [--long <minutes>]
//   --long: instead of the phases, one long Live session at 1080p (picture changing every frame, the touchpad moving),
//   with the host's memory, handles and threads sampled every 30 s: does anything grow over time?
//
// Phases (each sampled for --seconds): connected, Live off; Live 720p and 1080p with the touchpad moving 60 times a
// second and a ping twice a second; acknowledgements 200 ms late (a slow network); no acknowledgements at all (a stalled
// one) and recovery; Live stopped (are capture and encoding let go?); 30 start/stop cycles; the connection dropped
// mid-Live. CPU is the host process's CPU time over the window (% of one core); memory its working set and private bytes;
// GPU the sum of its GPU engines' utilization (Windows' "GPU Engine" counters), mean and peak.
import { spawnSync, spawn } from 'node:child_process'
import { randomBytes, X509Certificate } from 'node:crypto'
import { connect as tlsConnect } from 'node:tls'
import { buildAll, poll, startDryRunHost } from './testHost.mjs'

const arg = (name, fallback) => {
  const i = process.argv.indexOf(name)
  return i > 0 ? process.argv[i + 1] : fallback
}
const seconds = Number(arg('--seconds', '30'))
const longMinutes = Number(arg('--long', '0'))
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))
const mb = (bytes) => `${(bytes / 1024 / 1024).toFixed(0)} MB`

/** CPU seconds, memory, handles and threads of a process (Windows, through PowerShell). */
function sample(pid) {
  const ps = spawnSync('powershell.exe', ['-NoProfile', '-Command', `$p = Get-Process -Id ${pid}; "$($p.TotalProcessorTime.TotalSeconds) $($p.WorkingSet64) $($p.PrivateMemorySize64) $($p.HandleCount) $($p.Threads.Count)"`], { encoding: 'utf8' })
  const [cpu, workingSet, privateBytes, handles, threads] = ps.stdout.trim().split(/\s+/).map(Number)
  if (!Number.isFinite(cpu)) throw new Error(`could not read process ${pid}: ${ps.stderr}`)
  return { cpu, workingSet, privateBytes, handles, threads, at: performance.now() }
}

/** Starts sampling the process's GPU engines once a second; resolves to { mean, peak } (percent, summed over engines). */
function sampleGpu(pid, count) {
  const script = `$ErrorActionPreference = 'SilentlyContinue'; Get-Counter -Counter '\\GPU Engine(pid_${pid}_*)\\Utilization Percentage' -SampleInterval 1 -MaxSamples ${count} | ForEach-Object { ($_.CounterSamples | Measure-Object -Property CookedValue -Sum).Sum }`
  const child = spawn('powershell.exe', ['-NoProfile', '-Command', script], { stdio: ['ignore', 'pipe', 'ignore'] })
  let out = ''
  child.stdout.setEncoding('utf8').on('data', (d) => (out += d))
  return new Promise((resolve) => child.on('exit', () => {
    const values = out.trim().split(/\s+/).map(Number).filter(Number.isFinite)
    resolve(values.length ? { mean: values.reduce((a, b) => a + b, 0) / values.length, peak: Math.max(...values), samples: values.length } : null)
  }))
}

async function window(pid, label, during = async () => {}) {
  const gpu = sampleGpu(pid, seconds)
  const start = sample(pid)
  await Promise.all([sleep(seconds * 1000), during()])
  const end = sample(pid)
  const wall = (end.at - start.at) / 1000
  const g = await gpu
  const result = { label, cpu: ((end.cpu - start.cpu) / wall) * 100, end, gpu: g }
  console.log(`  ${label}: CPU ${result.cpu.toFixed(1)} % of one core; working set ${mb(end.workingSet)}, private ${mb(end.privateBytes)}; ` +
    `${end.handles} handles, ${end.threads} threads; GPU ${g ? `${g.mean.toFixed(1)} % mean, ${g.peak.toFixed(1)} % peak` : 'no engine used'}`)
  return result
}

/** A minimal WebSocket client over TLS (RFC 6455): masked text frames out; text and binary frames in. */
function openSocket({ port, hostName, ca }) {
  return new Promise((resolve, reject) => {
    const socket = tlsConnect({ host: '127.0.0.1', port, servername: hostName, ca }, () => {
      const key = randomBytes(16).toString('base64')
      socket.write(`GET /ws HTTP/1.1\r\nHost: ${hostName}:${port}\r\nOrigin: https://${hostName}:${port}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: ${key}\r\nSec-WebSocket-Version: 13\r\n\r\n`)
    })
    socket.on('error', reject)
    let buffer = Buffer.alloc(0)
    let open = false
    const listeners = { text: [], binary: [], close: [] }
    const client = {
      on: (event, fn) => listeners[event].push(fn),
      send(message) {
        const payload = Buffer.from(JSON.stringify({ v: 1, ...message }))
        const mask = randomBytes(4)
        const head = payload.length < 126 ? Buffer.from([0x81, 0x80 | payload.length]) : Buffer.from([0x81, 0x80 | 126, payload.length >> 8, payload.length & 255])
        const body = Buffer.from(payload.map((b, i) => b ^ mask[i % 4]))
        socket.write(Buffer.concat([head, mask, body]))
      },
      destroy: () => socket.destroy(),
      close: () => socket.end(),
    }
    socket.on('close', () => listeners.close.forEach((fn) => fn()))
    socket.on('data', (chunk) => {
      buffer = Buffer.concat([buffer, chunk])
      if (!open) {
        const end = buffer.indexOf('\r\n\r\n')
        if (end < 0) return
        const head = buffer.subarray(0, end).toString()
        if (!head.startsWith('HTTP/1.1 101')) return reject(new Error(`no WebSocket: ${head.split('\r\n')[0]}`))
        buffer = buffer.subarray(end + 4)
        open = true
        resolve(client)
      }
      for (;;) {
        if (buffer.length < 2) return
        const opcode = buffer[0] & 0x0f
        let length = buffer[1] & 0x7f
        let offset = 2
        if (length === 126) {
          if (buffer.length < 4) return
          length = buffer.readUInt16BE(2)
          offset = 4
        } else if (length === 127) {
          if (buffer.length < 10) return
          length = Number(buffer.readBigUInt64BE(2))
          offset = 10
        }
        if (buffer.length < offset + length) return
        const payload = buffer.subarray(offset, offset + length)
        buffer = buffer.subarray(offset + length)
        if (opcode === 1) listeners.text.forEach((fn) => fn(JSON.parse(payload.toString())))
        else if (opcode === 2) listeners.binary.forEach((fn) => fn(payload))
        else if (opcode === 9) {
          const mask = randomBytes(4)
          socket.write(Buffer.concat([Buffer.from([0x8a, 0x80 | payload.length]), mask, Buffer.from(payload.map((b, i) => b ^ mask[i % 4]))]))
        }
      }
    })
  })
}

console.log('▶ Building web client and host')
buildAll()
const host = await startDryRunHost({ local: true, screenPreview: true })
const results = []
try {
  // This run's own local root: fetched from the host's certificate link, trusted for this connection only.
  host.press('c')
  const [, link] = await host.waitFor((o) => /Certificate (http:\/\/\S+)/.exec(o), 'the certificate link')
  const der = Buffer.from(await (await fetch(link)).arrayBuffer())
  const ca = new X509Certificate(der).toString()

  const phone = await openSocket({ port: host.port, hostName: host.hostName, ca })
  const messages = []
  phone.on('text', (m) => messages.push(m))
  phone.send({ type: 'pair.request', token: host.token, deviceName: 'Measurement phone' })
  await poll(() => messages.some((m) => m.type === 'pair.pending'), 'the pairing request')
  host.press('y') // The throwaway test host only.
  await poll(() => messages.some((m) => m.type === 'session.ready'), 'the session')
  const ready = messages.find((m) => m.type === 'session.ready')
  // The phone's heartbeat (as the app sends it), all along: without it the host would close the session as idle.
  const heartbeat = setInterval(() => phone.send({ type: 'ping', t: performance.now() }), 2000)
  phone.on('close', () => clearInterval(heartbeat))
  if (!ready.features.includes('screen')) throw new Error(`the session should have the screen feature: ${ready.features}`)

  // The phone's side of Live: count frames and bytes; acknowledge each once all its parts are in (optionally late, or not).
  const live = { frames: 0, bytes: 0, keys: 0, parts: 0, pending: null, ackDelay: 0, acking: true, unacked: [], maxUnacked: 0, state: null, stats: [] }
  const ack = (seq) => phone.send({ type: 'live.ack', seq })
  phone.on('text', (m) => {
    if (m.type === 'live.frame') {
      live.pending = { seq: m.seq, parts: m.parts, key: m.key, bytes: m.bytes }
      live.parts = 0
    } else if (m.type === 'live.state') live.state = m
    else if (m.type === 'live.stats') live.stats.push(m)
  })
  phone.on('binary', (part) => {
    const frame = live.pending
    if (!frame) return
    live.bytes += part.length
    if (++live.parts < frame.parts) return
    live.pending = null
    live.frames++
    live.keys += frame.key ? 1 : 0
    live.unacked.push(frame.seq)
    live.maxUnacked = Math.max(live.maxUnacked, live.unacked.length)
    if (!live.acking) return
    const seq = frame.seq
    const done = () => {
      live.unacked = live.unacked.filter((s) => s !== seq)
      ack(seq)
    }
    if (live.ackDelay > 0) setTimeout(done, live.ackDelay)
    else done()
  })
  const resetCounts = () => Object.assign(live, { frames: 0, bytes: 0, keys: 0, maxUnacked: live.unacked.length, stats: [] })

  // Input while Live streams: 60 moves a second and a ping every 500 ms; the pong carries the host's own maxima.
  const pings = []
  phone.on('text', (m) => {
    if (m.type === 'pong') pings.push({ rtt: performance.now() - m.t, stall: m.maxStallMs, input: m.maxInputMs, gap: m.maxGapMs })
  })
  let seq = 0
  const activity = () => {
    const move = setInterval(() => phone.send({ type: 'input.pointer.move', seq: ++seq, dx: 3, dy: (seq % 20) - 10 }), 16)
    const ping = setInterval(() => phone.send({ type: 'ping', t: performance.now() }), 500)
    return () => {
      clearInterval(move)
      clearInterval(ping)
    }
  }
  const summarize = (label) => {
    const fps = live.frames / seconds
    const rtts = pings.map((p) => p.rtt).sort((a, b) => a - b)
    const mean = (key) => live.stats.length ? live.stats.reduce((sum, s) => sum + (s[key] ?? 0), 0) / live.stats.length : 0
    const line = `    ${label}: ${fps.toFixed(1)} frames/s received, ${(live.bytes * 8 / seconds / 1e6).toFixed(2)} Mbit/s, ${live.keys} key, at most ${live.maxUnacked} unacknowledged; ` +
      `PC per frame: source+convert ${mean('captureMs').toFixed(1)} ms, encode ${mean('encodeMs').toFixed(1)} ms` +
      (rtts.length ? `; ping round trip median ${rtts[rtts.length >> 1].toFixed(1)} ms, worst ${rtts.at(-1).toFixed(1)} ms; host stall ≤ ${Math.max(...pings.map((p) => p.stall ?? 0)).toFixed(1)} ms, input call ≤ ${Math.max(...pings.map((p) => p.input ?? 0)).toFixed(2)} ms` : '')
    console.log(line)
    pings.length = 0
    return { fps, mbps: live.bytes * 8 / seconds / 1e6, maxUnacked: live.maxUnacked }
  }

  if (longMinutes > 0) {
    console.log(`\n▶ One Live session at 1080p for ${longMinutes} minutes (dry run: synthetic moving pattern, real H.264 encoder)`)
    phone.send({ type: 'screen.open' })
    await poll(() => messages.some((m) => m.type === 'screen.state'), 'the preview to open')
    phone.send({ type: 'live.start', display: 0, quality: '1080p' })
    await poll(() => live.state?.state === 'running' && live.frames > 0, 'Live to run', 15000)
    const stop = activity()
    const start = sample(host.pid)
    const rows = []
    for (let elapsed = 30; elapsed <= longMinutes * 60; elapsed += 30) {
      resetCounts()
      await sleep(30000)
      const s = sample(host.pid)
      const rtts = pings.splice(0).map((p) => p.rtt).sort((a, b) => a - b)
      rows.push({ elapsed, s, fps: live.frames / 30, rtt: rtts.length ? rtts[rtts.length >> 1] : null })
      console.log(`  ${String(Math.floor(elapsed / 60)).padStart(2)}:${String(elapsed % 60).padStart(2, '0')}  private ${mb(s.privateBytes)}, working set ${mb(s.workingSet)}, ${s.handles} handles, ${s.threads} threads; ${(live.frames / 30).toFixed(1)} frames/s; ping median ${rtts.length ? rtts[rtts.length >> 1].toFixed(1) : '-'} ms`)
      if (live.state?.state !== 'running') throw new Error(`Live stopped during the long session: ${JSON.stringify(live.state)}`)
    }
    stop()
    const end = rows.at(-1).s
    const firstHalf = rows.slice(0, Math.ceil(rows.length / 2)).map((r) => r.s.privateBytes)
    const secondHalf = rows.slice(Math.ceil(rows.length / 2)).map((r) => r.s.privateBytes)
    const avg = (v) => v.reduce((a, b) => a + b, 0) / Math.max(1, v.length)
    console.log(`  CPU ${(((end.cpu - start.cpu) / ((end.at - start.at) / 1000)) * 100).toFixed(0)} % of one core on average; private memory ${mb(start.privateBytes)} at the start, ` +
      `${mb(avg(firstHalf))} on average in the first half, ${mb(avg(secondHalf))} in the second; handles ${start.handles} → ${end.handles}, threads ${start.threads} → ${end.threads}`)
    phone.send({ type: 'live.stop' })
    await poll(() => live.state?.state === 'stopped', 'Live to stop')
    await sleep(3000)
    const after = sample(host.pid)
    console.log(`  after stopping: private ${mb(after.privateBytes)}, ${after.handles} handles, ${after.threads} threads`)
    console.log('\nDone (numbers only; nothing captured from this PC\'s screen, nothing saved).')
    phone.close()
  } else {

  console.log(`\n▶ Host process, ${seconds} s per phase (dry run: synthetic moving pattern, real H.264 encoder)`)
  const idle = await window(host.pid, 'connected, Live off')
  results.push(idle)

  phone.send({ type: 'screen.open' })
  await poll(() => messages.some((m) => m.type === 'screen.state'), 'the preview to open')
  for (const quality of ['720p', '1080p']) {
    live.state = null
    phone.send({ type: 'live.start', display: 0, quality })
    await poll(() => live.state?.state === 'running' && live.frames > 0, `Live ${quality} to run`, 15000)
    await sleep(2000)
    resetCounts()
    const stop = activity()
    const r = await window(host.pid, `Live ${quality} (${live.state.width} × ${live.state.height}), touchpad moving`)
    stop()
    r.live = summarize(`Live ${quality}`)
    if (r.live.maxUnacked > 3) throw new Error(`more than 3 frames were in flight: ${r.live.maxUnacked}`)
    results.push(r)
  }

  // A slow network: every acknowledgement 200 ms late. The host waits for them (3 in flight): fewer frames, none queued.
  live.ackDelay = 200
  resetCounts()
  const slow = await window(host.pid, 'Live 1080p, acknowledgements 200 ms late')
  slow.live = summarize('slow acknowledgements')
  if (slow.live.maxUnacked > 3) throw new Error(`more than 3 frames were in flight on a slow network: ${slow.live.maxUnacked}`)
  results.push(slow)
  live.ackDelay = 0
  await sleep(1000)

  // A stalled network: no acknowledgements at all for 10 s. At most 3 frames go out; after 3 s without an answer the host
  // takes them as lost and starts over from a key frame (3 more at most): never a queue, at most a frame a second.
  live.acking = false
  resetCounts()
  const before = sample(host.pid)
  await sleep(10000)
  const after = sample(host.pid)
  const allowed = 3 * (1 + Math.floor(10 / 3))
  console.log(`  stalled 10 s (no acknowledgements): ${live.frames} frames sent meanwhile (${live.keys} key; at most ${allowed} allowed: 3, then 3 more from a key frame every 3 s); private memory ${mb(before.privateBytes)} → ${mb(after.privateBytes)}; CPU ${((after.cpu - before.cpu) / 10 * 100).toFixed(1)} %`)
  if (live.frames > allowed) throw new Error(`frames accumulated while stalled: ${live.frames}`)
  results.push({ label: 'stalled', frames: live.frames, unacked: live.unacked.length, before, after })
  // Recovery: the phone acknowledges what it got; frames flow again.
  live.acking = true
  for (const s of live.unacked.splice(0)) ack(s)
  resetCounts()
  await sleep(3000)
  console.log(`  recovered: ${(live.frames / 3).toFixed(1)} frames/s in the 3 s after the acknowledgements came back`)
  if (live.frames < 10) throw new Error('Live should resume once acknowledgements come back')

  // Live stopped: the capture source and the encoder are disposed; CPU back to idle, memory near it.
  phone.send({ type: 'live.stop' })
  await poll(() => live.state?.state === 'stopped', 'Live to stop')
  await sleep(3000)
  const stopped = await window(host.pid, 'Live stopped, preview still open')
  results.push(stopped)

  // Start/stop cycles: 60 times Live 720p → first frame → ½ s → stop (1080p every third), at a pace a finger could tap
  // (the 'screen' budget closes a session sending more than 8 such messages a second). Handles, threads and memory after.
  const cyclesBefore = sample(host.pid)
  let cyclesHalf = null
  for (let i = 0; i < 60; i++) {
    if (i === 30) {
      await sleep(2000)
      cyclesHalf = sample(host.pid)
    }
    live.state = null
    const framesBefore = live.frames
    phone.send({ type: 'live.start', display: i % 2, quality: i % 3 === 2 ? '1080p' : '720p' })
    await poll(() => live.state?.state === 'running' && live.frames > framesBefore, `cycle ${i + 1}: the first frame`, 15000)
    await sleep(500)
    phone.send({ type: 'live.stop' })
    await poll(() => live.state?.state === 'stopped', `cycle ${i + 1}: stopped`, 15000, () => `
${host.output().slice(-600)}`)
    await sleep(300)
  }
  await sleep(3000)
  const cyclesAfter = sample(host.pid)
  const trio = (key, f = (v) => v) => `${f(cyclesBefore[key])} → ${f(cyclesHalf[key])} → ${f(cyclesAfter[key])}`
  console.log(`  60 start/stop cycles (before → after 30 → after 60): handles ${trio('handles')}, threads ${trio('threads')}, private ${trio('privateBytes', mb)}, working set ${trio('workingSet', mb)}`)
  results.push({ label: 'cycles', cyclesBefore, cyclesAfter })

  // The connection dropped mid-Live (Wi-Fi gone): the session ends and Live with it; the host settles back.
  live.state = null
  phone.send({ type: 'live.start', display: 0, quality: '1080p' })
  await poll(() => live.state?.state === 'running', 'Live before the drop', 15000)
  await sleep(2000)
  const mark = host.output().length
  phone.destroy()
  await host.waitFor((o) => /disconnected|session ended|Session ended|closed/i.test(o.slice(mark)), 'the host to notice the dropped connection', 30000)
  await sleep(3000)
  const dropped = await window(host.pid, 'after the connection dropped mid-Live')
  results.push(dropped)

  console.log('\nDone (numbers only; nothing captured from this PC\'s screen, nothing saved).')
  } // phases
} finally {
  host.press('q')
  await Promise.race([host.exited, sleep(5000)])
}
