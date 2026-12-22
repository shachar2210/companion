// End-to-end smoke test of the real host process, safe to run on a developer PC (dry run, loopback
// only; see testHost.mjs). Pairs through the actual console prompt, drives input over the WebSocket,
// and checks the release-on-disconnect, re-authentication, revocation and shutdown paths.
// Usage: npm run smoke
import { request } from 'node:http'
import { buildAll, startDryRunHost } from './testHost.mjs'

const step = (text) => console.log(`\n▶ ${text}`)
const pass = (text) => console.log(`  ✓ ${text}`)
const fail = (text) => {
  throw new Error(text)
}

function httpGet(port, path, hostHeader) {
  return new Promise((resolve, reject) => {
    const req = request({ host: '127.0.0.1', port, path, headers: hostHeader ? { host: hostHeader } : {} }, (res) => {
      let body = ''
      res.on('data', (d) => (body += d))
      res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body }))
    })
    req.on('error', reject)
    req.end()
  })
}

/** A tiny phone: a WebSocket with a message queue. */
async function connectPhone(url) {
  const socket = new WebSocket(url)
  const queue = []
  const waiters = []
  let closeCode = null
  socket.addEventListener('message', (event) => {
    const message = JSON.parse(event.data)
    const waiter = waiters.shift()
    if (waiter) waiter(message)
    else queue.push(message)
  })
  const closed = new Promise((resolve) =>
    socket.addEventListener('close', (event) => {
      closeCode = event.code
      resolve(event.code)
    }),
  )
  await new Promise((resolve, reject) => {
    socket.addEventListener('open', resolve, { once: true })
    socket.addEventListener('error', () => reject(new Error(`could not connect to ${url}`)), { once: true })
  })
  let seq = 0
  return {
    send: (message) => socket.send(JSON.stringify({ v: 1, ...message })),
    sendBinary: (bytes) => socket.send(bytes),
    input: (message) => socket.send(JSON.stringify({ v: 1, ...message, seq: ++seq })),
    next: (timeoutMs = 8000) =>
      queue.length > 0
        ? Promise.resolve(queue.shift())
        : new Promise((resolve, reject) => {
            waiters.push(resolve)
            setTimeout(() => reject(new Error(`no message within ${timeoutMs} ms (close code ${closeCode})`)), timeoutMs)
          }),
    close: () => socket.close(1000),
    closed,
  }
}

step('Building web client and host')
buildAll()

step('Starting host (dry run, loopback only)')
const host = await startDryRunHost()
const { port, token } = host

try {
  pass(`listening on port ${port}; pairing URL printed with a QR code`)
  if (!host.output().includes('DEVELOPMENT ONLY')) fail('missing insecure-transport banner')
  pass('insecure-transport warning shown')

  step('HTTP guards')
  const index = await httpGet(port, '/')
  if (index.status !== 200 || !String(index.headers['content-type']).includes('text/html')) fail(`GET / returned ${index.status}`)
  if (!String(index.headers['content-security-policy']).includes("script-src 'self'")) fail('missing CSP')
  if (index.headers['cache-control'] !== 'no-store') fail('index.html must not be cached')
  pass('web client served with CSP and no-store')
  const script = /src="(\/assets\/[^"]+\.js)"/.exec(index.body)?.[1]
  const asset = await httpGet(port, script)
  if (asset.status !== 200 || !String(asset.headers['cache-control']).includes('immutable')) fail('hashed asset not cacheable')
  pass('hashed assets served immutable')
  if (!index.body.includes('rel="manifest" href="/manifest.webmanifest"') || !index.body.includes('rel="apple-touch-icon"')) fail('the page must link the manifest and the Home Screen icon')
  const manifest = await httpGet(port, '/manifest.webmanifest')
  if (manifest.status !== 200 || !String(manifest.headers['content-type']).startsWith('application/manifest+json')) fail(`manifest served as ${manifest.status} ${manifest.headers['content-type']}`)
  const app = JSON.parse(manifest.body)
  if (app.display !== 'standalone' || app.start_url !== '/' || app.scope !== '/') fail('the manifest must open standalone at / within /')
  for (const icon of app.icons.filter((i) => i.type === 'image/png')) {
    const png = await httpGet(port, icon.src)
    if (png.status !== 200 || png.headers['content-type'] !== 'image/png') fail(`icon ${icon.src} served as ${png.status} ${png.headers['content-type']}`)
  }
  const worker = await httpGet(port, '/sw.js')
  if (worker.status !== 200 || !/javascript/.test(String(worker.headers['content-type'])) || worker.headers['cache-control'] !== 'no-store') fail('the service worker must be served as uncached JavaScript')
  pass('Home Screen app: manifest (standalone, scope /), PNG icons, and an uncached service worker')
  const rebinding = await httpGet(port, '/', `attacker.example:${port}`)
  if (rebinding.status !== 400) fail(`foreign Host header returned ${rebinding.status}`)
  pass('foreign Host header rejected (DNS-rebinding guard)')

  step('Pairing through the console prompt')
  const phone = await connectPhone(`ws://127.0.0.1:${port}/ws`)
  phone.send({ type: 'pair.request', token, deviceName: 'Smoke test phone' })
  const pending = await phone.next()
  if (pending.type !== 'pair.pending') fail(`expected pair.pending, got ${pending.type}`)
  const spaced = `${pending.code.slice(0, 3)} ${pending.code.slice(3)}`
  await host.waitFor((o) => o.includes(`shows the code ${spaced}`), 'the approval prompt with the matching code')
  pass(`host shows the same confirmation code (${spaced})`)
  host.press('y')
  const approved = await phone.next()
  const ready = await phone.next()
  if (approved.type !== 'pair.approved' || ready.type !== 'session.ready') fail('pairing did not complete')
  pass(`approved; session ready on "${ready.hostName}"`)
  if (ready.secure !== false || !Array.isArray(ready.features) || ready.features.length !== 0) fail('an HTTP session must be insecure, with no features')
  if (!host.output().includes('in memory only')) fail('missing the in-memory trust note')
  pass('session.ready: secure false, no features; trust kept in memory only (development transport)')

  step('Input')
  const movesBefore = host.count('move(s)')
  phone.input({ type: 'input.pointer.move', dx: 12.5, dy: -3 })
  phone.input({ type: 'input.button', button: 'left', state: 'down' })
  phone.input({ type: 'input.button', button: 'left', state: 'up' })
  phone.input({ type: 'input.scroll', dx: 0, dy: 120 })
  phone.input({ type: 'input.zoom', steps: 1 })
  await host.waitFor(() => host.count('[dry-run] left down') === 1 && host.count('[dry-run] left up') === 1, 'the click')
  await host.waitFor((o) => o.includes('[dry-run] zoom +1'), 'the zoom step')
  await host.waitFor(() => host.count('move(s)') > movesBefore, 'the motion summary', 4000)
  pass('move, click, scroll and zoom reached the input layer')

  const rtts = []
  for (let i = 0; i < 50; i++) {
    const t = performance.now()
    phone.send({ type: 'ping', t })
    const pong = await phone.next()
    if (pong.type !== 'pong' || pong.t !== t || !(pong.sentAt >= pong.receivedAt)) fail('bad pong')
    rtts.push(performance.now() - t)
  }
  rtts.sort((a, b) => a - b)
  pass(`ping/pong ok; loopback RTT p50 ${rtts[24].toFixed(2)} ms, p95 ${rtts[47].toFixed(2)} ms (same machine, not Wi-Fi)`)

  phone.input({ type: 'input.drag_start', dx: 10, dy: 0 })
  phone.input({ type: 'input.pointer.move', dx: 10, dy: 0 })
  phone.input({ type: 'input.button', button: 'left', state: 'up' })
  await host.waitFor((o) => o.includes('[dry-run] left down (drag start)') && host.count('[dry-run] left up') === 2, 'the gesture drag')
  pass('a gesture drag presses, moves and releases')

  step('Release on disconnect')
  phone.input({ type: 'input.button', button: 'right', state: 'down' })
  phone.input({ type: 'input.drag_start', dx: 0, dy: 5 })
  await host.waitFor((o) => o.includes('[dry-run] right down') && host.count('(drag start)') === 2, 'right button and drag held')
  phone.close()
  await phone.closed
  await host.waitFor(
    (o) => o.includes('[dry-run] right up') && host.count('[dry-run] left up') === 3,
    'both held buttons to be released after disconnect',
  )
  pass('held buttons (including a gesture drag) released when the phone disconnected')

  step('Text transfer needs HTTPS')
  const plain = await connectPhone(`ws://127.0.0.1:${port}/ws`)
  plain.send({ type: 'auth.request', deviceId: approved.deviceId, secret: approved.secret })
  const plainReady = await plain.next()
  if (plainReady.type !== 'session.ready' || plainReady.features.length !== 0) fail('an HTTP session must get no features')
  plain.send({ type: 'transfer.text', id: 't1', deliver: 'clipboard', part: 0, parts: 1, text: 'CANARY-smoke שלום' })
  const refusedCode = await plain.closed
  if (refusedCode !== 4009) fail(`expected close 4009 for a transfer over HTTP, got ${refusedCode}`)
  if (host.output().includes('CANARY') || host.output().includes('clipboard set')) fail('the refused text reached the host')
  pass('a transfer over the HTTP development transport is refused with 4009; nothing reached the (dry-run) clipboard')

  step('Keyboard input needs HTTPS: the development transport never gets the keyboard')
  const typist = await connectPhone(`ws://127.0.0.1:${port}/ws`)
  typist.send({ type: 'auth.request', deviceId: approved.deviceId, secret: approved.secret })
  if ((await typist.next()).type !== 'session.ready') fail('re-authentication failed')
  typist.send({ type: 'input.text', seq: 1, ctx: 1, back: 0, text: 'CANARY-typed שלום' })
  const typedCode = await typist.closed
  if (typedCode !== 4009) fail(`expected close 4009 for keyboard input, got ${typedCode}`)
  if (host.output().includes('CANARY') || host.output().includes('[dry-run] keyboard')) fail('refused keyboard input reached the host')
  pass('keyboard input over HTTP is refused with 4009 and nothing is typed (the dry run printed no keyboard line)')

  step('Photos need HTTPS: the development transport never takes one (M2.3)')
  const sender = await connectPhone(`ws://127.0.0.1:${port}/ws`)
  sender.send({ type: 'auth.request', deviceId: approved.deviceId, secret: approved.secret })
  if ((await sender.next()).type !== 'session.ready') fail('re-authentication failed')
  sender.send({ type: 'photo.offer', id: 1, batch: 1, bytes: 1000 })
  const offerCode = await sender.closed
  if (offerCode !== 4009) fail(`expected close 4009 for a photo offer over HTTP, got ${offerCode}`)
  const raw = await connectPhone(`ws://127.0.0.1:${port}/ws`)
  raw.send({ type: 'auth.request', deviceId: approved.deviceId, secret: approved.secret })
  if ((await raw.next()).type !== 'session.ready') fail('re-authentication failed')
  raw.sendBinary(new Uint8Array([0xff, 0xd8, 0xff, 0xe0, 1, 2, 3]))
  const binaryCode = await raw.closed
  if (binaryCode !== 1003) fail(`expected close 1003 for a binary message without an accepted photo, got ${binaryCode}`)
  if (host.output().includes('Photos:') || host.output().includes('[dry-run] would')) fail('a refused photo reached the host')
  pass('a photo offer over HTTP is refused with 4009, a binary message without an accepted photo with 1003; nothing was saved or shown')

  step('Sending to the phone and notifications need HTTPS too (M2.4)')
  if (!host.output().includes('Send        off: sending to the phone needs HTTPS')) fail('the start-up note must say sending to the phone needs HTTPS')
  if (!host.output().includes('Notify      off: notifications need HTTPS')) fail('the start-up note must say notifications need HTTPS')
  for (const message of [{ type: 'file.ack', id: 1, offset: 0 }, { type: 'push.subscribe', endpoint: 'https://web.push.apple.com/QGuQ', p256dh: 'BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4', auth: 'BTBZMqHH6r4Tts7J_aSIgg' }]) {
    const peer = await connectPhone(`ws://127.0.0.1:${port}/ws`)
    peer.send({ type: 'auth.request', deviceId: approved.deviceId, secret: approved.secret })
    if ((await peer.next()).type !== 'session.ready') fail('re-authentication failed')
    peer.send(message)
    const refused = await peer.closed
    if (refused !== 4009) fail(`expected close 4009 for ${message.type} over HTTP, got ${refused}`)
  }
  pass('the start-up notes say so, and file.ack and push.subscribe over HTTP are refused with 4009')

  step('Re-authentication and revocation')
  const again = await connectPhone(`ws://127.0.0.1:${port}/ws`)
  again.send({ type: 'auth.request', deviceId: approved.deviceId, secret: approved.secret })
  if ((await again.next()).type !== 'session.ready') fail('re-authentication failed')
  pass('paired phone reconnected with its credential')
  host.press('x')
  await host.waitFor((o) => o.includes('Revoke which device? Press 1-1'), 'the numbered revoke prompt')
  host.press('1')
  const revokedCode = await again.closed
  if (revokedCode !== 4007) fail(`expected close 4007 after revoke, got ${revokedCode}`)
  pass('X then 1 revoked the device and disconnected it with 4007')
  const stale = await connectPhone(`ws://127.0.0.1:${port}/ws`)
  stale.send({ type: 'auth.request', deviceId: approved.deviceId, secret: approved.secret })
  if ((await stale.closed) !== 4007) fail('a revoked credential should be refused as revoked (4007, M1.4)')
  pass('revoked credential refused with 4007 (revoked, not unknown: M1.4)')
  if (host.output().includes(approved.secret)) fail('the device secret appeared in the host output')
  pass('the device secret never appeared in the host output')

  step('Shutdown')
  host.press('q')
  const code = await Promise.race([host.exited, new Promise((r) => setTimeout(() => r('timeout'), 10000))])
  if (code !== 0) fail(`host exit code ${code}`)
  if (!host.output().includes('Host stopped')) fail('missing shutdown message')
  pass('host exited cleanly (code 0)')

  console.log('\nSmoke test passed.')
} catch (error) {
  console.error(`\n✗ ${error.message}`)
  host.kill()
  process.exit(1)
}
