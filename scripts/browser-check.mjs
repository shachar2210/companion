// Drives the real web client in headless Chrome or Edge with iPhone-sized touch emulation, against a
// dry-run host on loopback (see testHost.mjs). Synthetic touches go through the actual pointer-event,
// gesture and socket code, and screenshots are saved for review. This is Chromium, not Safari: it
// checks the client logic and layout, not WebKit behavior. Set CHROME_PATH to pick a browser.
// Usage: npm run check:browser
//        npm run check:browser -- --tls-cert <fullchain.pem> --tls-key <key.pem>
//        npm run check:browser -- --local-https
//   The second form serves HTTPS/WSS with that certificate; Chrome maps its hostname to 127.0.0.1 and
//   must accept the certificate as publicly trusted.
//   The third (M1.9, Local HTTPS) makes a local certificate in the throwaway state folder, downloads its root over
//   the certificate link, compares the fingerprint, verifies the chain and name with Node's TLS against that root
//   alone, and tells Chrome to accept exactly that server key (nothing is installed in any certificate store).
import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { createECDH, createHash, randomBytes, X509Certificate } from 'node:crypto'
import { connect as tlsConnect, checkServerIdentity } from 'node:tls'
import { join } from 'node:path'
import { buildAll, poll, startDryRunHost } from './testHost.mjs'

const IPHONE_UA =
  'Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1'

const browserPath = [
  process.env.CHROME_PATH,
  'C:/Program Files/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  'C:/Program Files/Microsoft/Edge/Application/msedge.exe',
  '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
  '/usr/bin/google-chrome',
  '/usr/bin/chromium',
].find((path) => path && existsSync(path))
if (!browserPath) {
  console.error('No Chrome or Edge found; set CHROME_PATH.')
  process.exit(1)
}

const argValue = (name) => {
  const index = process.argv.indexOf(name)
  return index > 0 ? process.argv[index + 1] : undefined
}
const tls = argValue('--tls-cert') ? { cert: argValue('--tls-cert'), key: argValue('--tls-key') } : undefined
const local = process.argv.includes('--local-https')
const secure = Boolean(tls || local)

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))
const step = (text) => console.log(`\n▶ ${text}`)
const pass = (text) => console.log(`  ✓ ${text}`)
const outDir = mkdtempSync(join(tmpdir(), 'companion-browser-check-'))

/** Minimal Chrome DevTools Protocol client over the browser's WebSocket. */
async function launchBrowser(extraArgs = []) {
  const child = spawn(browserPath, ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${join(outDir, 'profile')}`,
    '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-gpu',
    // M2.6: the page plays a sound nobody hears and describes it to the browser. None of it may reach this PC: no sound card, and
    // no player in Windows, where the media keys and the owner's own Companion would find it.
    '--mute-audio', '--disable-features=HardwareMediaKeyHandling', ...extraArgs, 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] })
  let stderr = ''
  child.stderr.setEncoding('utf8').on('data', (d) => (stderr += d))
  const url = await poll(() => /DevTools listening on (ws:\/\/\S+)/.exec(stderr)?.[1], 'the browser to start', 20000)
  const socket = new WebSocket(url)
  await new Promise((resolve) => socket.addEventListener('open', resolve, { once: true }))
  const pending = new Map()
  const watchers = new Set()
  let nextId = 0
  let sessionId
  socket.addEventListener('message', (event) => {
    const message = JSON.parse(event.data)
    if (message.method) for (const watch of watchers) watch(message)
    const call = pending.get(message.id)
    if (!call) return
    pending.delete(message.id)
    if (message.error) call.reject(new Error(`${call.method}: ${message.error.message}`))
    else call.resolve(message.result)
  })
  const send = (method, params = {}, session = sessionId) => {
    const id = ++nextId
    socket.send(JSON.stringify({ id, method, params, ...(session ? { sessionId: session } : {}) }))
    return new Promise((resolve, reject) => pending.set(id, { resolve, reject, method }))
  }
  const { targetId } = await send('Target.createTarget', { url: 'about:blank' }, null)
  sessionId = (await send('Target.attachToTarget', { targetId, flatten: true }, null)).sessionId
  /** The first event `method` whose parameters pass `test` (watch before the command that causes it). */
  const event = (method, test = () => true, timeoutMs = 10000) =>
    new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        watchers.delete(watch)
        reject(new Error(`no ${method} event within ${timeoutMs} ms`))
      }, timeoutMs)
      const watch = (message) => {
        if (message.method !== method || !test(message.params)) return
        clearTimeout(timer)
        watchers.delete(watch)
        resolve(message.params)
      }
      watchers.add(watch)
    })
  /** Calls `watch` with every event (method, params, sessionId) until the returned function is called. */
  const listen = (watch) => {
    watchers.add(watch)
    return () => watchers.delete(watch)
  }
  return { send, event, listen, close: () => child.kill() }
}

step('Building web client and host')
buildAll()
// M2.4: what the PC sends to the phone in this check, made in the check's own folder once Chrome can draw the photo.
const sendDir = mkdtempSync(join(tmpdir(), 'companion-send-'))
process.on('exit', () => rmSync(sendDir, { recursive: true, force: true }))
const sendPhoto = join(sendDir, 'Holiday 2026.jpg')
const sendNotes = join(sendDir, 'notes.txt')
// M2.5: the owner's buttons for this check, in the format Companion keeps them in (the dry run opens and types nothing real).
const buttonsFile = join(sendDir, 'buttons.json')
writeFileSync(buttonsFile, JSON.stringify({
  version: 1,
  buttons: [
    { id: 'mutemic1', label: 'Mute mic', kind: 'keys', color: 'purple', chords: [['win', 'alt', 'KeyK']], icon: 'mic-off' },
    { id: 'news0001', label: 'News', kind: 'website', color: 'red', url: 'https://news.example/today', icon: 'news' },
    { id: 'signoff1', label: 'Sign-off', kind: 'text', color: 'teal', text: 'CANARY-button Best wishes', icon: 'pen' },
    { id: 'download', label: 'Downloads', kind: 'folder', color: 'yellow', path: 'C:\\Users\\Public\\Downloads' },
  ],
}))
const host = await startDryRunHost({ tls, local, keyboardLab: true, screenPreview: true, sendFiles: [sendPhoto, sendNotes], buttonsFile })
const browser = await launchBrowser(
  tls ? [`--host-resolver-rules=MAP ${host.hostName} 127.0.0.1`]
  : local ? [`--host-resolver-rules=MAP ${host.hostName} 127.0.0.1`, `--ignore-certificate-errors-spki-list=${await verifyLocalCertificate()}`]
  : [],
)

/**
 * Local HTTPS (M1.9): what an iPhone owner does, checked by machine. Gets the root certificate over the plain-HTTP link
 * the host offers (key C), compares its SHA-256 with the fingerprint the host shows, then verifies the server with
 * Node's TLS (OpenSSL) trusting that root alone: valid for the .local name, refused for any other name or the IP.
 * Returns the server key's SPKI pin, the only thing Chrome is told to accept (no certificate store is touched).
 */
async function verifyLocalCertificate() {
  step('M1.9 Local HTTPS: the certificate an iPhone would install, and the server it vouches for')
  host.press('c')
  const [, link] = await host.waitFor((o) => /Certificate (http:\/\/\S+)/.exec(o), 'the certificate link')
  const [, fingerprint] = await host.waitFor((o) => /Fingerprint ((?:[0-9A-F]{2} ){31}[0-9A-F]{2})/.exec(o.slice(o.indexOf(link))), 'the fingerprint under the link')
  const response = await fetch(link)
  if (response.status !== 200 || response.headers.get('content-type') !== 'application/x-x509-ca-cert' || response.headers.get('cache-control') !== 'no-store') {
    throw new Error(`the certificate link should serve a certificate, uncached: ${response.status} ${response.headers.get('content-type')}`)
  }
  const der = Buffer.from(await response.arrayBuffer())
  const sha = createHash('sha256').update(der).digest('hex').toUpperCase().match(/../g).join(' ')
  if (sha !== fingerprint) throw new Error(`the downloaded root (${sha}) doesn't match the fingerprint the PC shows (${fingerprint})`)
  const root = new X509Certificate(der)
  if (!root.ca) throw new Error('the downloaded certificate should be a root (CA)')
  for (const path of ['/', '/ws', '/index.html']) {
    const other = await fetch(new URL(path, link))
    if (other.status !== 404) throw new Error(`the certificate link's server must serve nothing else: ${path} gave ${other.status}`)
  }
  pass(`the link serves only the root, as a certificate; its SHA-256 matches the PC's fingerprint (${fingerprint.slice(0, 11)} …)`)

  const handshake = (servername) => new Promise((resolve) => {
    const socket = tlsConnect({ host: '127.0.0.1', port: host.port, servername, ca: root.toString(), rejectUnauthorized: false }, () => {
      const peer = socket.getPeerCertificate(true)
      resolve({ authorized: socket.authorized, error: socket.authorizationError, peer })
      socket.end()
    })
    socket.on('error', (error) => resolve({ authorized: false, error: error.message }))
  })
  const good = await handshake(host.hostName)
  if (!good.authorized || checkServerIdentity(host.hostName, good.peer) !== undefined) throw new Error(`a client trusting only this root should accept ${host.hostName}: ${good.error}`)
  if (good.peer.subjectaltname !== `DNS:${host.hostName}`) throw new Error(`the server certificate should name exactly ${host.hostName}, got ${good.peer.subjectaltname}`)
  if (checkServerIdentity('192.168.1.20', good.peer) === undefined) throw new Error('the server certificate must not be valid for an IP address')
  const other = await handshake('companion-other.local')
  if (other.authorized || checkServerIdentity('companion-other.local', good.peer) === undefined) throw new Error('the server certificate must be refused for any other name')
  pass(`trusting only that root, OpenSSL accepts ${host.hostName} and refuses other names and the IP address`)
  // Chrome pins the SHA-256 of the DER SubjectPublicKeyInfo (Node's peer.pubkey is only the raw key).
  return createHash('sha256').update(new X509Certificate(good.peer.raw).publicKey.export({ type: 'spki', format: 'der' })).digest('base64')
}
const cdp = browser.send

/** Evaluates in the page; `gesture` makes it count as a user tap (clipboard APIs need one). */
const evaluate = async (expression, { gesture = false } = {}) => {
  const { result, exceptionDetails } = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true, userGesture: gesture })
  if (exceptionDetails) throw new Error(`page error: ${exceptionDetails.exception?.description ?? exceptionDetails.text}`)
  return result.value
}
const until = (expression, what, timeoutMs) => poll(() => evaluate(expression), what, timeoutMs)
const overlayHeading = "document.querySelector('.overlay h1')?.textContent"
const inKeyboardMode = "(document.querySelector('.keyboard-panel') !== null && document.querySelector('.keyboard-toggle')?.getAttribute('aria-expanded') === 'true')"
const outOfKeyboardMode = "(document.querySelector('.keyboard-panel') === null && document.querySelector('.dock .button-bar') !== null)"
let hostQuit = false
// Parenthesized: `${statusText}.startsWith(…)` must apply to the whole expression, not to the '' fallback.
const statusText = "(document.querySelector('.status-text')?.textContent ?? '')"
const center = (selector) =>
  evaluate(`(() => { const r = document.querySelector('${selector}').getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
const touch = (type, points) => cdp('Input.dispatchTouchEvent', { type, touchPoints: points.map(([x, y], id) => ({ x, y, id })) })

/**
 * Reads the QR code the host printed in its console (half blocks: two modules per character, see
 * ConsoleUi.WriteQrCode) back into rows of '0' and '1', so a stand-in camera can show exactly that code.
 */
function qrFromConsole(output) {
  const lines = output.split(/\r?\n/)
  const start = lines.findIndex((line) => line.includes('or with Scan QR code in the Companion app'))
  const end = lines.findIndex((line, i) => i > start && /^\s+https?:\/\//.test(line))
  if (start < 0 || end < 0) throw new Error('no QR code in the host output')
  const rows = lines.slice(start + 1, end).filter((line) => line.length > 10).map((line) => line.slice(2))
  const matrix = rows.flatMap((row) => [
    [...row].map((c) => (c === '█' || c === '▀' ? '1' : '0')).join(''),
    [...row].map((c) => (c === '█' || c === '▄' ? '1' : '0')).join(''),
  ])
  return matrix.slice(0, rows[0].length) // Square: an odd size leaves an empty last half row.
}
/**
 * Replaces the page's camera with one that shows the QR code `rows` (from qrFromConsole) once `window.__showCode` is set:
 * the app reads a code at once, so the check looks at the camera view first.
 */
async function standInCamera(rows) {
  await evaluate(`(() => {
    const rows = ${JSON.stringify(rows)}
    const scale = 6, quiet = 4, size = (rows.length + 2 * quiet) * scale
    const canvas = document.createElement('canvas')
    canvas.width = canvas.height = size
    const context = canvas.getContext('2d')
    let frame = 0
    const draw = () => {
      context.fillStyle = frame++ % 2 ? '#fff' : '#fefefe' // A changing pixel keeps frames coming.
      context.fillRect(0, 0, size, size)
      context.fillStyle = '#000'
      if (window.__showCode) rows.forEach((row, y) => [...row].forEach((dark, x) => dark === '1' && context.fillRect((x + quiet) * scale, (y + quiet) * scale, scale, scale)))
    }
    draw()
    const timer = setInterval(draw, 100)
    window.__showCode = false
    window.__cameraStopped = false
    navigator.mediaDevices.getUserMedia = async (constraints) => {
      if (!constraints.video || constraints.audio) throw new Error('video only')
      const stream = canvas.captureStream(10)
      for (const track of stream.getTracks()) {
        const stop = track.stop.bind(track)
        track.stop = () => { window.__cameraStopped = true; clearInterval(timer); stop() }
      }
      return stream
    }
  })()`)
}
/** The last pairing QR code shown to the stand-in camera: read again once the PC is gone. */
let scannedQr = null
/** M1.9: on the Home Screen card, choose Use in Safari instead (the check's tab stands in for Safari). */
async function useInSafari() {
  const clicked = await evaluate("(() => { const b = [...document.querySelectorAll('.overlay button')].find((b) => b.textContent.trim() === 'Use in Safari instead'); b?.click(); return !!b })()")
  if (!clicked) throw new Error('the Home Screen card should offer Use in Safari instead')
}
const colorScheme = (value) => cdp('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value }] })

async function openSettings() {
  await evaluate("document.querySelector('[aria-label=\"Settings\"]').click()")
  await until("document.querySelector('.sheet') !== null", 'the settings sheet')
}

/** Picks an option in one of the Settings segmented controls, e.g. ('Scroll zone', 'Right'). */
async function choose(group, option) {
  const row = `[...document.querySelectorAll('.segmented-row')].find((r) => r.firstElementChild.textContent === ${JSON.stringify(group)})`
  const clicked = await evaluate(
    `(() => { const b = [...(${row})?.querySelectorAll('button') ?? []].find((b) => b.textContent === ${JSON.stringify(option)}); b?.click(); return !!b })()`,
  )
  if (!clicked) throw new Error(`Settings has no "${option}" option for "${group}"`)
  await until(`${row}?.querySelector('[aria-checked="true"]')?.textContent === ${JSON.stringify(option)}`, `${group} = ${option}`)
}

async function closeSettings() {
  await evaluate("[...document.querySelectorAll('.text-button')].find((b) => b.textContent === 'Done').click()")
  await until("document.querySelector('.sheet') === null", 'the settings sheet to close')
}
async function screenshot(name) {
  const overflow = await evaluate(`(() => {
    const width = document.documentElement.clientWidth
    if (document.documentElement.scrollWidth <= width) return null
    const wide = [...document.querySelectorAll('body *')].find((e) => e.getBoundingClientRect().right > width + 0.5)
    return wide ? wide.tagName + '.' + wide.className + ' ends at ' + Math.round(wide.getBoundingClientRect().right) + 'px' : 'unknown'
  })()`)
  if (overflow) throw new Error(`${name}: the page scrolls horizontally on a 390 px phone (${overflow})`)
  const { data } = await cdp('Page.captureScreenshot', { format: 'png' })
  writeFileSync(join(outDir, name), Buffer.from(data, 'base64'))
}

try {
  await cdp('Page.enable')
  // Never the real clipboard: Chrome on Windows would read and write the user's system clipboard.
  // Every page this check opens gets an in-memory stand-in for navigator.clipboard instead.
  await cdp('Page.addScriptToEvaluateOnNewDocument', {
    source: `Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: {
        writeText: async (text) => { window.__phoneClipboard = String(text) },
        readText: async () => window.__phoneClipboard ?? '',
      },
    })`,
  })
  // M2.6: the sounds the page makes, and the buttons it gives the browser's player (the check presses them, as iOS would).
  await cdp('Page.addScriptToEvaluateOnNewDocument', {
    source: `(() => {
      const NativeAudio = window.Audio
      window.__sounds = []
      window.Audio = function (...args) { const sound = new NativeAudio(...args); window.__sounds.push(sound); return sound }
      const session = navigator.mediaSession
      const set = session.setActionHandler.bind(session)
      window.__player = {}
      session.setActionHandler = (action, handler) => { window.__player[action] = handler; set(action, handler) }
    })()`,
  })
  await cdp('Runtime.enable')
  await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 2, mobile: true })
  await cdp('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 })
  await cdp('Emulation.setUserAgentOverride', { userAgent: IPHONE_UA })
  await colorScheme('light')

  step('Unpaired phone')
  await cdp('Page.navigate', { url: `${host.baseUrl}/` })
  if (secure) {
    // M1.9: over HTTPS an unpaired iPhone in Safari is guided to the Home Screen app first (it keeps its own pairing).
    await until("document.querySelector('.overlay h1')?.textContent === 'Add Companion to your Home Screen'", 'the Home Screen card')
    const steps = await evaluate("[...document.querySelectorAll('.overlay-steps li')].map((li) => li.textContent)")
    if (steps.length !== 3 || !steps[1].includes('Add to Home Screen')) throw new Error(`the Home Screen card should give three steps, got ${JSON.stringify(steps)}`)
    await screenshot('1a-add-to-home-screen.png')
    await useInSafari()
    pass('in Safari an unpaired iPhone is guided to the Home Screen app first (three steps), with Use in Safari instead as a choice')
  }
  await until("document.querySelector('.overlay h1')?.textContent === 'Connect to your PC'", 'the Connect screen')
  const connectButtons = await evaluate("[...document.querySelectorAll('.overlay button')].map((b) => b.textContent.trim())")
  if (!connectButtons.includes('Scan QR code') || !connectButtons.includes('Enter code')) throw new Error(`the Connect screen offers ${JSON.stringify(connectButtons)}`)
  await screenshot('1-unpaired.png')
  pass('offers both ways to pair from inside the app: Scan QR code and Enter code')

  step('Pairing from the QR URL, approved in the host console')
  await cdp('Page.navigate', { url: 'about:blank' })
  const beforeLink = host.output().length
  await cdp('Page.navigate', { url: `${host.baseUrl}/#pair=${host.token}` })
  if (secure) {
    // M1.9: the Camera opens a pairing QR in Safari; the code is held, unused, until the owner chooses Safari.
    await until("document.querySelector('.overlay h1')?.textContent === 'Add Companion to your Home Screen'", 'the Home Screen card for a scanned pairing link')
    if (!(await evaluate("document.querySelector('.overlay').textContent.includes('hasn’t been used')"))) throw new Error('the card should say the scanned code was not used')
    await sleep(600)
    if (host.output().slice(beforeLink).includes('Pairing request')) throw new Error('a scanned pairing link must not pair Safari before the owner chooses to')
    if ((await evaluate('location.hash')) !== '') throw new Error('pairing token left in the URL')
    await useInSafari()
    pass('a pairing link opened in Safari isn’t used until the owner chooses Use in Safari instead; then it pairs with that code')
  }
  const [, code] = await host.waitFor((o) => /shows the code (\d{3} \d{3})/.exec(o), 'the approval prompt')
  await until(`document.querySelector('.pair-code')?.textContent === '${code}'`, 'the matching code on the phone')
  if ((await evaluate('location.hash')) !== '') throw new Error('pairing token left in the URL')
  await screenshot('2-awaiting-approval.png')
  pass(`phone and PC show the same code (${code}); token removed from the URL`)
  host.press('y')
  await until(`${statusText}.startsWith('Connected')`, 'the connected state')
  await sleep(2500) // One ping/pong for the latency readout.
  await screenshot('3-connected-light.png')
  await colorScheme('dark')
  await screenshot('4-connected-dark.png')
  if (await evaluate("document.querySelector('.latency') !== null || document.querySelector('.touchpad').textContent.trim() !== ''")) {
    throw new Error('the default screen shows no latency and no instructions on the touchpad')
  }
  const dockButtons = await evaluate("[...document.querySelectorAll('.dock button')].map((b) => b.getAttribute('aria-label') ?? b.textContent.trim())")
  if (dockButtons.join(',') !== 'Keyboard,Transfer,Actions,Left,Drag lock,Right') throw new Error(`unexpected dock: ${dockButtons.join(', ')}`)
  pass('connected; a calm default screen (no latency, no instructions on the pad); the dock: Keyboard, Transfer, Actions, Left, Drag lock, Right')

  const transport = await evaluate(
    "({ protocol: location.protocol, secure: isSecureContext, badge: document.querySelector('.dev-badge')?.textContent, lock: document.querySelector('.secure-badge')?.getAttribute('aria-label') })",
  )
  if (secure) {
    // A page on https: can only reach the host over wss: (ws: would be blocked as mixed content).
    if (transport.protocol !== 'https:' || !transport.secure || transport.badge !== undefined || transport.lock !== 'Encrypted (HTTPS)') {
      throw new Error(`expected a secure HTTPS page with the lock and no DEV label, got ${JSON.stringify(transport)}`)
    }
    pass(local
      ? `served over HTTPS as ${host.hostName} with this PC's own certificate (Chrome accepts exactly its key, as a trusting iPhone would); socket over wss; a lock, no DEV label`
      : `served over HTTPS as ${host.hostName} with a certificate Chrome trusts; socket over wss; a lock, no DEV label`)
    // Paired over HTTPS: the device is saved, encrypted, in the check's throwaway state directory.
    await poll(() => existsSync(join(host.stateDir, 'trusted-devices.dpapi')), 'the encrypted trusted-device file')
    pass('the device paired over HTTPS is kept in the encrypted trust store (temporary state directory)')
  } else if (transport.badge !== 'DEV · HTTP') {
    throw new Error(`expected the DEV · HTTP badge, got ${JSON.stringify(transport.badge)}`)
  }

  step('Touch input through the real UI')
  const pad = await center('.touchpad')
  const moves = host.count('move(s)')
  await touch('touchStart', [[pad.x, pad.y]])
  for (let i = 1; i <= 12; i++) {
    await touch('touchMove', [[pad.x + i * 6, pad.y + i * 3]])
    await sleep(16)
  }
  await touch('touchEnd', [])
  await host.waitFor(() => host.count('move(s)') > moves, 'motion at the host', 5000)
  pass('one-finger drag moves the pointer')

  await touch('touchStart', [[pad.x, pad.y]])
  await sleep(60)
  await touch('touchEnd', [])
  const tapReleased = Date.now()
  await host.waitFor(() => host.count('[dry-run] left down') === 1 && host.count('[dry-run] left up') === 1, 'a left click')
  const instantLatency = Date.now() - tapReleased
  if (instantLatency > 150) throw new Error(`the click took ${instantLatency} ms; Instant mode must not wait for a second touch`)
  pass(`tap = left click, sent immediately (${instantLatency} ms until the host printed it)`)

  await touch('touchStart', [[pad.x - 30, pad.y], [pad.x + 30, pad.y]])
  await sleep(60)
  await touch('touchEnd', [])
  await host.waitFor(() => host.count('[dry-run] right down') === 1 && host.count('[dry-run] right up') === 1, 'a right click')
  pass('two-finger tap = right click')

  const scrolls = host.count('scroll(s)')
  await touch('touchStart', [[pad.x - 30, pad.y], [pad.x + 30, pad.y]])
  for (let i = 1; i <= 10; i++) {
    await touch('touchMove', [[pad.x - 30, pad.y - i * 8], [pad.x + 30, pad.y - i * 8]])
    await sleep(16)
  }
  await touch('touchEnd', [])
  await host.waitFor((o) => host.count('scroll(s)') > scrolls && /[1-9]\d* scroll\(s\)/.test(o), 'scrolling at the host', 5000)
  if ((await evaluate('document.scrollingElement.scrollTop')) !== 0) throw new Error('the page itself scrolled')
  pass('two-finger drag scrolls the PC, not the page')

  const tap = async (x, y) => {
    await touch('touchStart', [[x, y]])
    await sleep(50)
    await touch('touchEnd', [])
  }
  const downs = () => host.count('[dry-run] left down')
  const ups = () => host.count('[dry-run] left up')

  let before = [downs(), ups()]
  await tap(pad.x, pad.y)
  await sleep(80)
  await tap(pad.x + 3, pad.y + 2)
  await host.waitFor(() => downs() === before[0] + 2 && ups() === before[1] + 2, 'a double click')
  pass('double tap = double click')

  const dragStarts = () => host.count('(drag start)')
  const tapThenDrag = async () => {
    await tap(pad.x, pad.y)
    await sleep(80)
    await touch('touchStart', [[pad.x, pad.y]])
    for (let i = 1; i <= 10; i++) {
      await touch('touchMove', [[pad.x + i * 8, pad.y]])
      await sleep(16)
    }
  }

  before = [downs(), ups()]
  let startsBefore = dragStarts()
  const movesBeforeDrag = host.count('move(s)')
  await tapThenDrag()
  await host.waitFor(
    () => dragStarts() === startsBefore + 1 && downs() === before[0] + 2 && ups() === before[1] + 1,
    'the click, then the drag press',
  )
  await touch('touchEnd', [])
  await host.waitFor(() => ups() === before[1] + 2 && host.count('move(s)') > movesBeforeDrag, 'the drag to release the button')
  pass('Instant: tap, then touch and move = the click, then one drag press, motion, release on lift')

  const zooms = host.count('[dry-run] zoom')
  await touch('touchStart', [[pad.x - 40, pad.y], [pad.x + 40, pad.y]])
  for (let i = 1; i <= 8; i++) {
    await touch('touchMove', [[pad.x - 40 - i * 10, pad.y], [pad.x + 40 + i * 10, pad.y]])
    await sleep(16)
  }
  await touch('touchEnd', [])
  await host.waitFor(() => host.count('[dry-run] zoom +') > zooms, 'zoom steps at the host', 5000)
  if ((await evaluate('visualViewport.scale')) !== 1) throw new Error('the page itself zoomed')
  pass('pinch = zoom steps on the PC; the page itself did not zoom')

  step('Exact tap-and-drag mode')
  await openSettings()
  await choose('Tap and drag', 'Exact')
  await closeSettings()
  before = [downs(), ups()]
  await tap(pad.x, pad.y)
  const exactReleased = Date.now()
  await host.waitFor(() => downs() === before[0] + 1 && ups() === before[1] + 1, 'the held-back click')
  const exactLatency = Date.now() - exactReleased
  if (exactLatency < 180) throw new Error(`the click came after ${exactLatency} ms; Exact mode should wait for a second touch`)
  pass(`Exact: a tap's click waits for a possible second touch (${exactLatency} ms)`)

  before = [downs(), ups()]
  startsBefore = dragStarts()
  await tapThenDrag()
  await host.waitFor(() => dragStarts() === startsBefore + 1, 'the drag press')
  await sleep(400)
  if (downs() !== before[0] + 1) throw new Error('Exact mode clicked before the drag')
  await touch('touchEnd', [])
  await host.waitFor(() => ups() === before[1] + 1, 'the drag release')
  pass('Exact: tap, then touch and move = one press without a click first')
  await openSettings()
  await choose('Tap and drag', 'Instant')
  await closeSettings()

  step('Scroll zone')
  await openSettings()
  await choose('Scroll zone', 'Right')
  await closeSettings()
  const edge = await evaluate(
    "(() => { const r = document.querySelector('.touchpad').getBoundingClientRect(); return { x: r.right - 15, y: r.y + r.height / 2 } })()",
  )
  await screenshot('5b-scroll-zone.png')
  // The dry run prints motion counts every 2 s; start each check in a quiet window so counts are its own.
  await sleep(2200)
  let mark = host.output().length
  await touch('touchStart', [[edge.x, edge.y]])
  for (let i = 1; i <= 10; i++) {
    await touch('touchMove', [[edge.x, edge.y - i * 8]])
    await sleep(16)
  }
  await touch('touchEnd', [])
  await host.waitFor(() => /\[dry-run\] 0 move\(s\), [1-9]\d* scroll\(s\)/.test(host.output().slice(mark)), 'zone scrolling without pointer motion', 5000)
  pass('a vertical slide in the zone scrolls without moving the pointer')

  await sleep(2200)
  mark = host.output().length
  await touch('touchStart', [[edge.x, edge.y]])
  for (let i = 1; i <= 10; i++) {
    await touch('touchMove', [[edge.x - i * 8, edge.y + 1]])
    await sleep(16)
  }
  await touch('touchEnd', [])
  await host.waitFor(() => /\[dry-run\] [1-9]\d* move\(s\), 0 scroll\(s\)/.test(host.output().slice(mark)), 'pointing from the zone', 5000)
  pass('a sideways move that starts in the zone points as usual')

  before = [downs(), ups()]
  await tap(edge.x, edge.y)
  await host.waitFor(() => downs() === before[0] + 1 && ups() === before[1] + 1, 'a click from a tap in the zone')
  pass('a tap in the zone clicks')

  step('Drag lock is released when the page goes away')
  before = [downs(), ups()]
  const drag = await center('.drag-toggle')
  await touch('touchStart', [[drag.x, drag.y]])
  await touch('touchEnd', [])
  await host.waitFor(() => downs() === before[0] + 1, 'drag lock to press the left button')
  await sleep(150)
  await screenshot('5-drag-lock.png')
  await cdp('Page.navigate', { url: 'about:blank' })
  await host.waitFor(() => ups() === before[1] + 1, 'the release after leaving the page')
  pass('leaving the page released the held button')

  step('Pairing inside the app (M1.3: the Home Screen app has its own storage)')
  {
    const tapText = async (text) => {
      const point = await evaluate(`(() => {
        const button = [...document.querySelectorAll('button')].find((b) => b.textContent.trim() === ${JSON.stringify(text)} && b.getClientRects().length > 0)
        if (!button) return null
        const r = button.getBoundingClientRect()
        return { x: r.x + r.width / 2, y: r.y + r.height / 2 }
      })()`)
      if (!point) throw new Error(`no visible "${text}" button`)
      await touch('touchStart', [[point.x, point.y]])
      await touch('touchEnd', [])
    }
    const overlayTitle = "document.querySelector('.overlay h1')?.textContent"
    // Clearing the storage stands in for a fresh Home Screen install: no credential, same PC.
    const freshInstall = async () => {
      await cdp('Page.navigate', { url: `${host.baseUrl}/` })
      await until(`${overlayTitle} !== undefined || ${statusText}.startsWith('Connected')`, 'the page')
      await evaluate('localStorage.clear()')
      await cdp('Page.reload', {})
      if (secure) {
        await until(`${overlayTitle} === 'Add Companion to your Home Screen'`, 'the Home Screen card of a fresh page')
        await useInSafari() // This check runs in a browser tab, which stands in for Safari.
      }
      await until(`${overlayTitle} === 'Connect to your PC'`, 'the Connect screen of a fresh install')
    }

    // 1. The code typed from the PC console.
    await freshInstall()
    let mark = host.output().length
    host.press('p')
    const [, typed] = await host.waitFor((o) => /Enter code\):\s+(\d{4} \d{4})/.exec(o.slice(mark)), 'a new pairing code on the PC')
    await tapText('Enter code')
    await until("document.activeElement?.id === 'pair-code-input'", 'the code field, focused within the tap')
    await cdp('Input.insertText', { text: typed.replace(' ', '') })
    await until(`document.querySelector('.pair-code-input').value === ${JSON.stringify(typed)}`, 'the code grouped as the PC shows it')
    await screenshot('1b-enter-code.png')
    await tapText('Pair')
    await host.waitFor((o) => o.slice(mark).includes('(typed the pairing code)'), 'the approval prompt for a typed code')
    if (!host.output().slice(mark).includes('Pairing request from "iPhone · Safari"')) throw new Error('the PC should see where the app runs ("iPhone · Safari")')
    host.press('y')
    await until(`${statusText}.startsWith('Connected')`, 'the connected state after a typed code')
    pass(`a fresh install pairs with the 8-digit code typed from the PC console (${typed}), named "iPhone · Safari", after approval on the PC`)

    // 2. A wrong code: refused, the reason shown, and Back works.
    await freshInstall()
    mark = host.output().length
    host.press('p')
    const [, current] = await host.waitFor((o) => /Enter code\):\s+(\d{4} \d{4})/.exec(o.slice(mark)), 'another pairing code on the PC')
    const wrong = current.startsWith('0') ? '11112222' : '00001111'
    await tapText('Enter code')
    await cdp('Input.insertText', { text: wrong })
    await tapText('Pair')
    await until(`${overlayTitle} === 'That code doesn’t match'`, 'the wrong-code message')
    if (host.output().slice(mark).includes('Pairing request from')) throw new Error('a wrong code must not reach the approval prompt')
    if (await evaluate("document.querySelector('.pair-code-input')?.value") !== wrong.slice(0, 4) + ' ' + wrong.slice(4)) throw new Error('a mistyped code should stay in the field to correct')
    await screenshot('1d-wrong-code.png')
    pass('a wrong code is refused before any approval prompt; the app says it doesn’t match and keeps it to correct (M1.4)')

    // 3. The QR code in the PC console, read by the app's own camera view (a stand-in camera shows it).
    mark = host.output().length
    host.press('p')
    await host.waitFor((o) => /Enter code\):/.test(o.slice(mark)), 'a new QR code on the PC')
    const qr = qrFromConsole(host.output().slice(mark))
    scannedQr = qr
    await standInCamera(qr)
    await tapText('Back')
    await tapText('Scan QR code')
    await until("document.querySelector('.scanner video')?.srcObject !== null && document.querySelector('.scanner video')?.srcObject !== undefined", 'the camera view')
    await evaluate('window.__showCode = true')
    await sleep(100) // A frame with the code, for the screenshot; it may have been read already.
    await screenshot('1c-scan.png')
    await host.waitFor((o) => o.slice(mark).includes('(scanned the QR code)'), 'the approval prompt for a scanned QR code')
    await until("document.querySelector('.scanner') === null && window.__cameraStopped === true", 'the camera to stop once the code was read')
    host.press('y')
    await until(`${statusText}.startsWith('Connected')`, 'the connected state after scanning')
    pass('the app reads the QR code from the PC console with its own camera view (stand-in camera), pairs after approval, and stops the camera right after')

    // 4. A QR link opened by an app that is already paired signs in and adds no device record.
    const devicesNow = async () => {
      const before = host.output().length
      host.press('d')
      await host.waitFor((o) => /Trusted devices/.test(o.slice(before)), 'the device list')
      await sleep(200)
      return host.output().slice(before).split(/\r?\n/).filter((line) => /^\s+\d+\. .+ paired \d{4}-\d{2}-\d{2}, last used/.test(line))
    }
    const listed = await devicesNow()
    mark = host.output().length
    host.press('p')
    const [, , , , linkToken] = await host.waitFor((o) => /(https?):\/\/([A-Za-z0-9.-]+):(\d+)\/#pair=([A-Za-z0-9_-]+)/.exec(o.slice(mark)), 'a new pairing link')
    await cdp('Page.navigate', { url: 'about:blank' })
    await cdp('Page.navigate', { url: `${host.baseUrl}/#pair=${linkToken}` })
    await until(`${statusText}.startsWith('Connected')`, 'signing in with the stored credential')
    await sleep(500)
    if (host.output().slice(mark).includes('Pairing request from')) throw new Error('an app that is already paired must sign in, not pair again')
    const after = await devicesNow()
    if (after.length !== listed.length) throw new Error(`the device list changed from ${listed.length} to ${after.length} entries`)
    pass(`a QR link opened by an app that is already paired signs in and adds no device record (${after.length} trusted, names: ${after.map((l) => l.trim().replace(/^\d+\. /, '').split('   ')[0]).join(', ')})`)

    // 5. M1.4: a code that was already used says so, here and in the PC console, and clears the field.
    mark = host.output().length
    host.press('p')
    const [, spent] = await host.waitFor((o) => /Enter code\):\s+(\d{4} \d{4})/.exec(o.slice(mark)), 'a pairing code to use up')
    await cdp('Page.navigate', { url: `${host.baseUrl}/` })
    await until(`${statusText}.startsWith('Connected')`, 'the paired app')
    const usedUp = await evaluate(`(async () => {
      const socket = new WebSocket(location.origin.replace('http', 'ws') + '/ws')
      await new Promise((resolve) => socket.addEventListener('open', resolve, { once: true }))
      socket.send(JSON.stringify({ v: 1, type: 'pair.request', code: ${JSON.stringify(spent.replace(' ', ''))}, deviceName: 'Other phone' }))
      return new Promise((resolve) => socket.addEventListener('message', (e) => resolve(JSON.parse(e.data).type), { once: true }))
    })()`)
    if (usedUp !== 'pair.pending') throw new Error(`another phone should have redeemed the code, got ${usedUp}`)
    host.press('n') // The PC declines that other phone; the code is used up either way.
    await freshInstall()
    await tapText('Enter code')
    await cdp('Input.insertText', { text: spent.replace(' ', '') })
    await tapText('Pair')
    await until(`${overlayTitle} === 'This code was already used'`, 'the used-code message')
    await until("document.querySelector('.pair-code-input')?.value === ''", 'the field cleared for a new code')
    await host.waitFor((o) => o.slice(mark).includes('A phone tried a pairing code that was already used. Press P for a new one.'), 'the PC console to say so too')
    await screenshot('1e-used-code.png')
    pass('a used code: the app says it was already used and to get a new code on the PC, clears the field, and the PC console says the same (M1.4)')

    // The steps below expect a paired app: pair again with a fresh code, from the same card.
    mark = host.output().length
    host.press('p')
    const [, fresh] = await host.waitFor((o) => /Enter code\):\s+(\d{4} \d{4})/.exec(o.slice(mark)), 'a fresh pairing code')
    await evaluate("document.querySelector('.pair-code-input').focus()")
    await cdp('Input.insertText', { text: fresh.replace(' ', '') })
    await tapText('Pair')
    await host.waitFor((o) => o.slice(mark).includes('(typed the pairing code)'), 'the approval prompt')
    host.press('y')
    await until(`${statusText}.startsWith('Connected')`, 'paired again')
  }

  step('Reload reconnects with the stored credential')
  await cdp('Page.navigate', { url: `${host.baseUrl}/` })
  await until(`${statusText}.startsWith('Connected')`, 'automatic reconnection')
  await evaluate("document.querySelector('[aria-label=\"Settings\"]').click()")
  await sleep(300)
  await screenshot('6-settings.png')
  const sections = await evaluate("[...document.querySelectorAll('.sheet-section')].map((h) => h.textContent)")
  if (sections.join(',') !== 'Touchpad,Gestures,Controls,Notifications,Connection,Developer' || !(await evaluate("document.querySelectorAll('.gesture-list li').length >= 4"))) {
    throw new Error(`Settings should be Touchpad, Gestures, Controls, Notifications, Connection, Developer; got ${sections.join(', ')}`)
  }
  const facts = await evaluate("[...document.querySelectorAll('.facts dt')].map((d) => d.textContent).join(',')")
  if (facts !== 'Status,PC,Address,Security' || !(await evaluate("[...document.querySelectorAll('.sheet button')].some((b) => b.textContent.trim() === 'Forget this PC')"))) {
    throw new Error(`Settings › Connection should show status, PC, address and security, and Forget this PC; got ${facts}`)
  }
  pass('reconnected without pairing again; Settings: Touchpad, Gestures, Controls, Connection (status, PC, address, security, Forget this PC) and Developer')

  step('Diagnostics')
  await evaluate("[...document.querySelectorAll('.toggle')].find((t) => t.textContent.startsWith('Diagnostics')).querySelector('input').click()")
  await until("document.querySelector('.diagnostics') !== null && document.querySelector('.diag-badge') !== null", 'the diagnostics panel')
  await until("/over \\d+ pings/.test(document.querySelector('.diagnostics').textContent)", 'pongs with host timing')
  await sleep(1500)
  await evaluate("document.querySelector('.diagnostics').scrollIntoView()")
  await screenshot('7-diagnostics.png')
  pass('diagnostics panel shows network round trips from fast pings')

  step('Text transfer panel')
  await closeSettings()
  const clickInSheet = (label, options) =>
    evaluate(
      `(() => { const b = [...document.querySelectorAll('.transfer-sheet button, .transfer-sheet a')].find((e) => e.textContent.trim() === ${JSON.stringify(label)}); if (!b) throw new Error('no ' + ${JSON.stringify(label)}); b.click() })()`,
      options,
    )
  const status = "[...document.querySelectorAll('.transfer-status')].map((e) => e.textContent).join(' | ')"
  await evaluate("document.querySelector('.transfer-toggle').click()")
  await until("document.querySelector('.transfer-sheet') !== null && document.querySelector('.touchpad') !== null", 'the transfer panel beside the touchpad')

  if (!secure) {
    await until("document.querySelector('.transfer-banner')?.textContent.includes('needs the secure HTTPS connection')", 'the HTTPS-only explanation')
    if (!(await evaluate("[...document.querySelectorAll('.transfer-sheet .transfer-button')].every((b) => b.disabled)"))) {
      throw new Error('transfer actions must be disabled over HTTP')
    }
    await clickInSheet('To PC')
    if (!(await evaluate("[...document.querySelectorAll('.transfer-sheet .transfer-button')].every((b) => b.disabled)"))) {
      throw new Error('sending must be disabled over HTTP')
    }
    await screenshot('8-transfer-http.png')
    pass('over HTTP the panel explains that transfer needs HTTPS, and every transfer action is disabled')
  } else {
    // navigator.clipboard is the in-memory stand-in installed at the start: the check reads what the UI put there.
    if (!(await evaluate("String(navigator.clipboard.writeText).includes('__phoneClipboard')"))) {
      throw new Error('the clipboard stand-in is missing; refusing to touch the real clipboard')
    }
    const canary = 'CANARY-c1 שלום עולם 👋\nשורה שנייה with "quotes" & <b>not html</b>\n\tend'
    const done = (text) => until(`${status}.includes(${JSON.stringify(text)})`, text)

    await clickInSheet('To PC')
    await evaluate("document.querySelector('.transfer-input').focus()")
    await cdp('Input.insertText', { text: canary })
    await until(`document.querySelector('.transfer-input').value === ${JSON.stringify(canary)}`, 'the text in the field')
    await clickInSheet('Copy to PC')
    await done('Copied to the PC clipboard.')
    await host.waitFor((o) => o.includes(`[dry-run] PC clipboard set (${canary.split('\n').length - 1 + canary.length} characters)`), 'the text on the (dry-run) PC clipboard')
    pass('Copy to PC: Hebrew, emoji, quotes and line breaks reach the PC clipboard (CR LF line breaks)')

    await clickInSheet('Paste on PC')
    await done('Pasted on the PC')
    await host.waitFor((o) => o.includes('[dry-run] paste (Ctrl+V)'), 'Ctrl+V on the PC')
    await clickInSheet('Type on PC')
    await done('Typed on the PC.')
    await host.waitFor((o) => o.includes('[dry-run] typed '), 'typing on the PC')
    await screenshot('8-transfer-to-pc.png')
    pass('Paste on PC presses Ctrl+V; Type on PC types; each is its own explicit button')

    await clickInSheet('From PC')
    await clickInSheet('Get from PC')
    await until(`document.querySelector('.transfer-text')?.textContent === ${JSON.stringify(canary)}`, 'the PC clipboard text on the phone')
    if ((await evaluate("document.querySelector('.transfer-text').innerHTML")).includes('<b>')) throw new Error('received text was rendered as HTML')
    await clickInSheet('Copy to iPhone', { gesture: true })
    await done('Copied. You can paste it anywhere')
    const copied = await evaluate('window.__phoneClipboard')
    if (copied !== canary) throw new Error(`the phone clipboard holds ${JSON.stringify(copied)}`)
    await screenshot('9-transfer-from-pc.png')
    await colorScheme('dark')
    await screenshot('10-transfer-from-pc-dark.png')
    await colorScheme('light')
    pass('Get from PC shows the exact text as plain text (no HTML); Copy to iPhone puts it on the phone clipboard')

    const url = 'https://example.com/path?q=1&x=%D7%90'
    await clickInSheet('To PC')
    await clickInSheet('Clear')
    await evaluate("document.querySelector('.transfer-input').focus()")
    await cdp('Input.insertText', { text: url })
    await clickInSheet('Copy to PC')
    await done('Copied to the PC clipboard.')
    await clickInSheet('From PC')
    await clickInSheet('Get from PC')
    await until(`document.querySelector('.transfer-sheet a')?.href === ${JSON.stringify(url)}`, 'an Open link for the URL')
    const link = await evaluate("(() => { const a = document.querySelector('.transfer-sheet a'); return { target: a.target, rel: a.rel } })()")
    if (link.target !== '_blank' || !link.rel.includes('noopener')) throw new Error(`unsafe link ${JSON.stringify(link)}`)
    pass('a single URL gets an Open link (new tab, noopener); other text does not')

    // A large transfer while the touchpad keeps moving the pointer.
    const large = 'שורה בעברית עם טקסט 👋 and English\n'.repeat(4500) // About 233 KB of UTF-8, under the 256 KB limit.
    await clickInSheet('To PC')
    await evaluate(`(() => {
      const field = document.querySelector('.transfer-input')
      Object.getOwnPropertyDescriptor(HTMLTextAreaElement.prototype, 'value').set.call(field, ${JSON.stringify(large)})
      field.dispatchEvent(new Event('input', { bubbles: true }))
    })()`)
    const pad = await center('.touchpad')
    const mark = host.output().length
    await clickInSheet('Copy to PC')
    await touch('touchStart', [[pad.x, pad.y]])
    for (let i = 1; i <= 20; i++) {
      await touch('touchMove', [[pad.x + i * 4, pad.y + (i % 2)]])
      await sleep(16)
    }
    await touch('touchEnd', [])
    await done('Copied to the PC clipboard.')
    await host.waitFor(() => /\[dry-run\] [1-9]\d* move\(s\)/.test(host.output().slice(mark)), 'pointer motion during the transfer', 5000)
    await host.waitFor((o) => o.includes(`[dry-run] PC clipboard set (${large.length + 4500} characters)`), 'the large text on the PC')
    pass(`a ${Math.round(new TextEncoder().encode(large).length / 1024)} KB transfer arrives exactly while the touchpad keeps moving the pointer`)

    if (host.output().includes('CANARY')) throw new Error('transferred text appeared in the host output')
    pass('no transferred text appeared in the host output')
  }

  step('M2.3: photos from the iPhone to the PC (dry run: saved in the check’s own folder, nothing opens on this PC)')
  {
    if (!(await evaluate("document.querySelector('.transfer-sheet') !== null"))) await evaluate("document.querySelector('.transfer-toggle').click()")
    await clickInSheet('Photos')
    await until("document.querySelector('.photo-pick') !== null", 'the Photos tab')
    const tabs = await evaluate("[...document.querySelectorAll('.transfer-header [role=tab]')].map((t) => t.textContent)")
    if (tabs.join(',') !== 'From PC,To PC,Photos') throw new Error(`the Transfer panel's tabs are ${JSON.stringify(tabs)}`)

    if (!secure) {
      await until("document.querySelector('.transfer-banner')?.textContent.includes('Photos need the secure HTTPS connection')", 'the HTTPS-only explanation for photos')
      if (!(await evaluate("document.querySelector('.photo-pick input').disabled"))) throw new Error('choosing photos must be disabled over HTTP')
      await screenshot('10a-photos-http.png')
      pass('over HTTP the Photos tab explains that photos need HTTPS, and choosing them is disabled')
    } else {
      await screenshot('10a-photos-empty.png')
      const photosDir = join(host.stateDir, 'Photos')
      const inputDir = mkdtempSync(join(tmpdir(), 'companion-photos-in-'))
      // Real pictures, made by Chrome itself: a small JPEG, a PNG and a large JPEG of noise (it compresses badly, so it
      // takes many parts), plus a "JPEG" that is really text, which the PC must refuse by its bytes.
      const picture = (width, height, type, noise) => evaluate(`(() => {
        const canvas = document.createElement('canvas')
        canvas.width = ${width}
        canvas.height = ${height}
        const g = canvas.getContext('2d')
        if (${noise}) {
          const image = g.createImageData(${width}, ${height})
          let seed = 12345
          for (let i = 0; i < image.data.length; i++) {
            seed = (seed * 1103515245 + 12345) >>> 0
            image.data[i] = i % 4 === 3 ? 255 : seed >>> 24
          }
          g.putImageData(image, 0, 0)
        } else {
          const gradient = g.createLinearGradient(0, 0, ${width}, ${height})
          gradient.addColorStop(0, '#3d6df2')
          gradient.addColorStop(1, '#f2a33d')
          g.fillStyle = gradient
          g.fillRect(0, 0, ${width}, ${height})
        }
        return canvas.toDataURL('${type}', 0.95).split(',')[1]
      })()`)
      const inputs = [
        ['IMG_0001.jpg', Buffer.from(await picture(640, 480, 'image/jpeg', false), 'base64')],
        ['IMG_0002.png', Buffer.from(await picture(400, 300, 'image/png', false), 'base64')],
        ['IMG_0003.jpg', Buffer.from(await picture(1600, 1200, 'image/jpeg', true), 'base64')],
        ['notes.jpg', Buffer.from('CANARY-photo this is text, not a photo\n'.repeat(50))],
        // M2.4: a video, as an iPhone records it (a QuickTime 'ftyp' box, then data).
        ['IMG_0005.MOV', Buffer.concat([Buffer.from('00000014667479707174202000000000717420200000000877696465', 'hex'), randomBytes(300_000)])],
      ]
      for (const [name, bytes] of inputs) writeFileSync(join(inputDir, name), bytes)
      const large = inputs[2][1].length
      if (large < 1024 * 1024) throw new Error(`the large test photo should take many parts, got ${large} bytes`)
      const sha = (bytes) => createHash('sha256').update(bytes).digest('hex')

      // The iPhone's picker, played by Chrome: the files land on the page's own input, which sends them.
      const mark = host.output().length
      const { root } = await cdp('DOM.getDocument', { depth: 0 })
      const { nodeId } = await cdp('DOM.querySelector', { nodeId: root.nodeId, selector: '.photo-pick input' })
      if ((await evaluate("document.querySelector('.photo-pick input').accept")) !== 'image/*,video/*') throw new Error('the picker must offer photos and videos once the PC says it takes videos')
      await cdp('DOM.setFileInputFiles', { nodeId, files: inputs.map(([name]) => join(inputDir, name)) })
      await until("document.querySelectorAll('.photo-tile').length === 5", 'four photos and a video in the list')
      // The touchpad keeps moving the pointer while the large photo is on its way.
      const pad = await center('.touchpad')
      await touch('touchStart', [[pad.x, pad.y]])
      for (let i = 1; i <= 20; i++) {
        await touch('touchMove', [[pad.x + i * 4, pad.y + (i % 2)]])
        await sleep(16)
      }
      await touch('touchEnd', [])
      await until(`${status}.includes('3 photos and a video are on your PC, shown in their folder.')`, 'three photos and a video saved and shown on the PC', 30000)
      const problem = await evaluate(status)
      if (!problem.includes('that one is none of them')) throw new Error(`the text file should be refused as not a photo: ${problem}`)
      await host.waitFor(() => host.output().slice(mark).includes('[dry-run] would show 4 photo(s) in their folder'), 'the PC showing the photos and the video (dry run)')
      await host.waitFor(() => /\[dry-run\] [1-9]\d* move\(s\)/.test(host.output().slice(mark)), 'pointer motion during the photos')
      await host.waitFor(() => /Photos: .* sent 3 photos and a video \([\d.]+ MB\); they're selected in /.test(host.output().slice(mark)), 'the Activity line for the send')

      const saved = readdirSync(photosDir)
      if (saved.length !== 4 || saved.filter((name) => /^Photo \d{4}-\d{2}-\d{2} \d{6}( \(\d+\))?\.(jpg|png)$/.test(name)).length !== 3 || saved.filter((name) => /^Video \d{4}-\d{2}-\d{2} \d{6}( \(\d+\))?\.mov$/.test(name)).length !== 1) {
        throw new Error(`the PC should keep three photos and a video under names it chose (no temporary file left), got ${JSON.stringify(saved)}`)
      }
      const savedHashes = new Set(saved.map((name) => sha(readFileSync(join(photosDir, name)))))
      for (const [name, bytes] of [...inputs.slice(0, 3), inputs[4]]) {
        if (!savedHashes.has(sha(bytes))) throw new Error(`${name} didn't arrive byte for byte`)
      }
      await screenshot('10b-photos-sent.png')
      await colorScheme('dark')
      await screenshot('10c-photos-sent-dark.png')
      await colorScheme('light')
      pass(`three photos (one of ${Math.round(large / 1024)} KB) and a video arrive byte for byte under names the PC chose (Photo …, Video ….mov), a text file named .jpg is refused by its bytes, the touchpad keeps working meanwhile, and the PC shows them in their folder`)

      // Drag and drop: photos dragged from the Photos app onto Companion (played with Chrome's own drag events).
      await clickInSheet('Done')
      await until("document.querySelector('.transfer-sheet') === null", 'the Transfer panel to close')
      const textOnly = await evaluate(`(() => {
        const data = new DataTransfer()
        data.setData('text/plain', 'just words')
        document.querySelector('.touchpad').dispatchEvent(new DragEvent('dragenter', { bubbles: true, cancelable: true, dataTransfer: data }))
        return document.querySelector('.drop-overlay') !== null
      })()`)
      if (textOnly) throw new Error('dragging text over the app should not offer to send photos')
      const dropMark = host.output().length
      await evaluate(`(async () => {
        const blob = await new Promise((resolve) => {
          const canvas = document.createElement('canvas')
          canvas.width = 320
          canvas.height = 240
          const g = canvas.getContext('2d')
          g.fillStyle = '#1f9d55'
          g.fillRect(0, 0, 320, 240)
          canvas.toBlob(resolve, 'image/jpeg', 0.9)
        })
        window.__photoDrop = new DataTransfer()
        window.__photoDrop.items.add(new File([blob], 'IMG_0004.jpg', { type: 'image/jpeg' }))
        const pad = document.querySelector('.touchpad')
        pad.dispatchEvent(new DragEvent('dragenter', { bubbles: true, cancelable: true, dataTransfer: window.__photoDrop }))
        pad.dispatchEvent(new DragEvent('dragover', { bubbles: true, cancelable: true, dataTransfer: window.__photoDrop }))
      })()`)
      await until("document.querySelector('.drop-overlay')?.textContent.includes('Drop to send to your PC')", 'the drop area while a photo is dragged over the app')
      await screenshot('10d-photos-drag.png')
      const taken = await evaluate(`(() => {
        const drop = new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: window.__photoDrop })
        document.querySelector('.touchpad').dispatchEvent(drop)
        return drop.defaultPrevented
      })()`)
      if (!taken) throw new Error('the app must take the drop, never let the browser open the photo')
      await until("document.querySelector('.drop-overlay') === null && document.querySelector('.photo-grid') !== null", 'the Photos tab after the drop')
      await until(`${status}.includes('The photo is on your PC, and open there now.')`, 'the dropped photo saved and opened on the PC')
      await host.waitFor(() => host.output().slice(dropMark).includes('[dry-run] would open the photo in its app'), 'the PC opening the photo (dry run)')
      if (readdirSync(photosDir).length !== 5) throw new Error('the dropped photo should be saved beside the others')
      await screenshot('10e-photos-dropped.png')
      // The dot the Transfer button shows while photos go and its panel is closed (only its look: the state is unit-tested).
      await clickInSheet('Done')
      await evaluate("document.querySelector('.transfer-toggle').setAttribute('data-busy', 'true')")
      await screenshot('10f-photos-sending-dot.png')
      await evaluate("document.querySelector('.transfer-toggle').removeAttribute('data-busy')")
      pass('a photo dropped on the app opens the Transfer panel on Photos, is saved, and opens on the PC; dragged text shows no drop area')

      const output = host.output()
      if (output.includes('CANARY-photo') || output.includes('IMG_000') || output.includes(inputDir)) throw new Error('a photo name, path or content appeared in the host output')
      pass('no photo name, path or content appeared in the host output')
    }
  }

  step('M2.4: from the PC to the iPhone, and notifications (the PC sends the check’s own files; nothing reaches a push service)')
  {
    if (!secure) {
      const mark = host.output().length
      host.press('s')
      await host.waitFor((o) => o.slice(mark).includes('Sending to the phone needs HTTPS'), 'the console saying sending to the phone needs HTTPS')
      if ((await evaluate("document.querySelectorAll('.inbox-row').length")) !== 0) throw new Error('nothing may come from the PC over HTTP')
      pass('over HTTP nothing is sent to the phone, and the console says it needs HTTPS')
    } else {
      // The files the PC sends: a photo Chrome draws, and a text file.
      const drawn = await evaluate(`(() => {
        const canvas = document.createElement('canvas')
        canvas.width = 480
        canvas.height = 320
        const g = canvas.getContext('2d')
        const gradient = g.createLinearGradient(0, 0, 480, 320)
        gradient.addColorStop(0, '#f25f5c')
        gradient.addColorStop(1, '#247ba0')
        g.fillStyle = gradient
        g.fillRect(0, 0, 480, 320)
        return canvas.toDataURL('image/jpeg', 0.9).split(',')[1]
      })()`)
      writeFileSync(sendPhoto, Buffer.from(drawn, 'base64'))
      writeFileSync(sendNotes, 'CANARY-send notes from the PC\n'.repeat(20))
      // A stand-in for the share sheet that takes photos only (so the text file goes as a download), recording what it gets.
      await evaluate(`(() => {
        window.__sent = []
        window.__got = []
        Object.defineProperty(navigator, 'canShare', { configurable: true, value: (data) => Array.isArray(data?.files) && data.files.every((f) => f.type.startsWith('image/')) })
        Object.defineProperty(navigator, 'share', { configurable: true, value: async (data) => { for (const f of data.files) window.__sent.push({ name: f.name, type: f.type, size: f.size }) } })
        document.addEventListener('click', (event) => {
          const link = event.target
          if (link instanceof HTMLAnchorElement && link.download) {
            window.__got.push({ name: link.download, blob: link.href.startsWith('blob:') })
            event.preventDefault()
          }
        }, true)
      })()`)

      // Nothing open: something new from the PC opens Transfer › From PC by itself.
      if (await evaluate("document.querySelector('.transfer-sheet') !== null")) await clickInSheet('Done')
      await until("document.querySelector('.transfer-sheet') === null", 'the Transfer panel to close')
      const mark = host.output().length
      host.press('s')
      await host.waitFor((o) => o.slice(mark).includes('Sending 2 items to your iPhone.'), 'the console queuing the two files')
      await until(`document.querySelector('.transfer-sheet') !== null && document.querySelectorAll('.inbox-row[data-status="received"]').length === 2`, 'both files from the PC in Transfer › From PC', 20000)
      const tab = await evaluate("document.querySelector('.transfer-header [role=tab][aria-selected=true]')?.textContent")
      if (tab !== 'From PC') throw new Error(`what the PC sends should open on From PC, not ${tab}`)
      const names = await evaluate("[...document.querySelectorAll('.inbox-name')].map((n) => n.textContent)")
      if (!names.includes('Holiday 2026.jpg') || !names.includes('notes.txt')) throw new Error(`the files should keep their names, got ${JSON.stringify(names)}`)
      if (!(await evaluate("document.querySelector('.inbox-row img') !== null"))) throw new Error('the photo should show as a thumbnail')
      await host.waitFor((o) => /Send to iPhone: “[^”]+” received a photo and a file \(\d+ KB\)\./.test(o.slice(mark)), 'the Activity line for what reached the phone')
      await screenshot('10g-from-pc.png')

      // Save: the photo through the share sheet, the text file as a download (a type no browser shows as a page).
      await evaluate("[...document.querySelectorAll('.inbox-row')].find((r) => r.textContent.includes('Holiday 2026.jpg')).querySelector('.inbox-save').click()")
      await until('window.__sent.length === 1', 'the photo in the share sheet')
      const shared = await evaluate('window.__sent[0]')
      if (shared.name !== 'Holiday 2026.jpg' || shared.type !== 'image/jpeg' || shared.size !== readFileSync(sendPhoto).length) throw new Error(`the share sheet should get the photo whole, got ${JSON.stringify(shared)}`)
      await evaluate("[...document.querySelectorAll('.inbox-row')].find((r) => r.textContent.includes('notes.txt')).querySelector('.inbox-save').click()")
      await until('window.__got.length === 1', 'the text file as a download')
      const got = await evaluate('window.__got[0]')
      if (got.name !== 'notes.txt' || !got.blob) throw new Error(`the text file should go as a download, got ${JSON.stringify(got)}`)
      await until("document.querySelectorAll('.inbox-row .inbox-meta')[0].textContent.includes('saved') || document.querySelectorAll('.inbox-row .inbox-meta')[1].textContent.includes('saved')", 'the saved mark')
      await screenshot('10h-from-pc-saved.png')
      const output = host.output()
      if (output.includes('Holiday 2026') || output.includes('CANARY-send') || output.includes(sendDir)) throw new Error('a file name, path or content appeared in the host output')
      pass('what the PC sends opens Transfer › From PC by itself and arrives whole with its name; Save hands the photo to the share sheet and the text file to a download; the host output names nothing')

      // alpha.8: the app in the background (iOS keeps it running there): the PC holds what it sends, and notifies instead.
      const before = await evaluate("document.querySelectorAll('.inbox-row').length")
      const setHidden = (hidden) => evaluate(`(() => {
        Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => '${hidden ? 'hidden' : 'visible'}' })
        document.dispatchEvent(new Event('visibilitychange'))
      })()`)
      await setHidden(true)
      await sleep(300)
      const awayMark = host.output().length
      host.press('s')
      // The PC knows the app is away: the items wait for it (and its owner would be notified), rather than going now.
      await host.waitFor((o) => o.slice(awayMark).includes('2 items wait for your iPhone: open Companion on it to receive them.'), 'the console saying the two files wait for the iPhone')
      await sleep(2500)
      if ((await evaluate("document.querySelectorAll('.inbox-row').length")) !== before) throw new Error('nothing may arrive while the app is in the background')
      await setHidden(false)
      await until(`document.querySelectorAll('.inbox-row[data-status="received"]').length === ${before + 2}`, 'what waited arriving once the app is in front again', 20000)
      pass('with the app in the background nothing arrives (the PC holds it to notify instead); back in front, it comes')

      // Notifications, in Settings: offered by the PC; turning them on is the owner's tap (not played here: it would ask a real push service).
      await clickInSheet('Done')
      await openSettings()
      await until("[...document.querySelectorAll('.sheet-section')].some((h) => h.textContent === 'Notifications')", 'the Notifications section')
      const line = await evaluate("[...document.querySelectorAll('.sheet-section')].find((h) => h.textContent === 'Notifications').nextElementSibling.textContent")
      if (!/Off\. Turn them on|Home Screen app|can’t show/.test(line)) throw new Error(`unexpected Notifications line: ${line}`)
      await evaluate("[...document.querySelectorAll('.sheet-section')].find((h) => h.textContent === 'Notifications').scrollIntoView({ block: 'center' })")
      await screenshot('13d-settings-notifications.png')
      await closeSettings()
      pass(`Settings › Notifications explains itself (${line.split('.')[0]}.)`)

      // The owner's iPhone, 2026-12-27: the test notification came, but none for what the PC sent with Companion in the
      // background. The whole way with the real page and the real host: the browser's subscription is a stand-in (no push
      // service is asked, ever) and the dry run's push transport sends nothing anywhere.
      const browserKey = createECDH('prime256v1')
      browserKey.generateKeys()
      const p256dh = browserKey.getPublicKey().toString('base64url')
      const authSecret = randomBytes(16).toString('base64url')
      await evaluate(`(() => {
        const fake = {
          endpoint: 'https://web.push.apple.com/companion-browser-check',
          options: { applicationServerKey: null },
          toJSON: () => ({ endpoint: 'https://web.push.apple.com/companion-browser-check', keys: { p256dh: '${p256dh}', auth: '${authSecret}' } }),
          unsubscribe: async () => { window.__subscribed = false; return true },
        }
        window.__subscribed = false
        PushManager.prototype.subscribe = async function (options) { fake.options = { applicationServerKey: options.applicationServerKey }; window.__subscribed = true; return fake }
        PushManager.prototype.getSubscription = async function () { return window.__subscribed ? fake : null }
        Object.defineProperty(Notification, 'permission', { configurable: true, get: () => (window.__subscribed ? 'granted' : 'default') })
      })()`)
      await setHidden(true) // A new session reads the stand-in's permission.
      await setHidden(false)
      await until(`${statusText}.startsWith('Connected')`, 'the page connected again')
      await openSettings()
      await until("[...document.querySelectorAll('.sheet button')].some((b) => b.textContent.trim() === 'Turn on notifications')", 'Turn on notifications')
      await evaluate("[...document.querySelectorAll('.sheet button')].find((b) => b.textContent.trim() === 'Turn on notifications').click()")
      await until("[...document.querySelectorAll('.sheet button')].some((b) => b.textContent.trim() === 'Send a test')", 'notifications on (the PC holds the subscription)')
      await closeSettings()

      // The service worker and the PC's message (alpha.8: Declarative Web Push), in a real browser: Chrome's DevTools hand it
      // straight to the worker (no push service), with notifications allowed for the check's own origin only.
      await cdp('Browser.grantPermissions', { origin: host.baseUrl, permissions: ['notifications'] }, null)
      const registered = browser.event('ServiceWorker.workerRegistrationUpdated', (p) => p.registrations.some((r) => r.scopeURL === `${host.baseUrl}/` && !r.isDeleted))
      await cdp('ServiceWorker.enable')
      const registrationId = (await registered).registrations.find((r) => r.scopeURL === `${host.baseUrl}/` && !r.isDeleted).registrationId
      // What the worker itself reports (an exception, a console line), to say why should no notification show.
      const workerTarget = (await cdp('Target.getTargets', {}, null)).targetInfos.find((t) => t.type === 'service_worker' && t.url.startsWith(host.baseUrl))
      if (!workerTarget) throw new Error('the service worker should be running')
      const workerSession = (await cdp('Target.attachToTarget', { targetId: workerTarget.targetId, flatten: true }, null)).sessionId
      const workerSaid = []
      const stopListening = browser.listen((message) => {
        if (message.sessionId === workerSession && /Runtime\.(exceptionThrown|consoleAPICalled)/.test(message.method)) workerSaid.push(JSON.stringify(message.params).slice(0, 400))
      })
      await cdp('Runtime.enable', {}, workerSession)
      // Chrome loses a notification for good when a page or worker asks for the list while it is being shown (2026-12-28: this
      // check asked every 25 ms and failed most of the time, though the worker had shown both). So the check only counts what
      // the worker has finished, and asks for the list, or sends the next message, after that.
      const inWorker = async (expression) => (await cdp('Runtime.evaluate', { expression, returnByValue: true }, workerSession)).result.value
      await inWorker(`(() => {
        self.__done = { showNotification: 0, getNotifications: 0 }
        for (const name of Object.keys(self.__done)) {
          const real = ServiceWorkerRegistration.prototype[name]
          ServiceWorkerRegistration.prototype[name] = function (...args) { return real.apply(this, args).finally(() => { self.__done[name] += 1 }) }
        }
      })()`)
      const handled = (count) => poll(() => inWorker(`Object.values(self.__done).every((n) => n >= ${count})`), `the worker to show message ${count} and tidy up`)
      const message = { web_push: 8030, notification: { title: 'From CHECK-PC', body: 'A photo is waiting. Tap to receive it.', navigate: `${host.baseUrl}/`, tag: 'companion-waiting-98' } }
      await cdp('ServiceWorker.deliverPushMessage', { origin: host.baseUrl, registrationId, data: JSON.stringify(message) })
      await handled(1)
      await cdp('ServiceWorker.deliverPushMessage', { origin: host.baseUrl, registrationId, data: JSON.stringify({ ...message, notification: { ...message.notification, body: '2 photos are waiting. Tap to receive them.', tag: 'companion-waiting-99' } }) })
      await handled(2)
      const showingNow = "navigator.serviceWorker.ready.then((r) => r.getNotifications()).then((list) => list.map((n) => [n.title, n.body, n.tag]))"
      try {
        await until(`${showingNow}.then((list) => list.some(([, body]) => body.startsWith('2 photos')))`, 'the notification the worker shows for the PC\'s message')
      } catch (error) {
        const registrations = (await registered).registrations.map((r) => `${r.registrationId} ${r.scopeURL}${r.isDeleted ? ' (deleted)' : ''}`)
        const state = await evaluate("navigator.serviceWorker.ready.then((r) => JSON.stringify({ active: r.active?.state, waiting: r.waiting?.state, installing: r.installing?.state, scope: r.scope, origin: location.origin }))")
        const permission = await evaluate("navigator.permissions.query({ name: 'notifications' }).then((p) => p.state, (e) => 'error ' + e)")
        const direct = await evaluate("navigator.serviceWorker.ready.then((r) => r.showNotification('direct', { tag: 'x' })).then(() => 'ok', (e) => 'error ' + e)")
        throw new Error(`${error.message} Registrations: ${registrations.join('; ')}. Worker: ${state} (target ${workerTarget?.url ?? 'none'}). Permission: ${permission}; a direct show: ${direct}. Showing: ${JSON.stringify(await evaluate(showingNow))}. The worker said: ${workerSaid.join(' | ') || 'nothing'}`)
      }
      const showing = await evaluate(showingNow)
      if (showing.length !== 1 || showing[0][0] !== 'From CHECK-PC' || showing[0][2] !== 'companion-waiting-99') {
        throw new Error(`unexpected notifications: ${JSON.stringify(showing)}`)
      }
      stopListening()
      await evaluate("navigator.serviceWorker.ready.then((r) => r.getNotifications()).then((list) => list.forEach((n) => n.close()))")
      pass(`the service worker shows the PC's declarative message in Chrome (the newer one only)`)

      // Companion goes to the background (it lets go of its connection), and the owner sends from the PC.
      await setHidden(true)
      const notifyMark = host.output().length
      host.press('s')
      await host.waitFor((o) => o.slice(notifyMark).includes('2 items wait for your iPhone'), 'the console saying the two files wait for the iPhone')
      await host.waitFor((o) => o.slice(notifyMark).includes("[dry-run] would send a notification to the phone's push service"), 'the notification for what waits', 12000)
      await setHidden(false)
      const arrived = await evaluate("document.querySelectorAll('.inbox-row').length")
      await until(`document.querySelectorAll('.inbox-row[data-status="received"]').length >= ${arrived}`, 'what waited arriving once Companion is open again', 20000)
      pass('with notifications on, what the PC sends while Companion is in the background brings a notification, and arrives once Companion is open')
    }
  }

  step('Actions from touchpad mode (M1.3)')
  {
    const tapAt = async (expression) => {
      const point = await evaluate(`(() => { const r = (${expression}).getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
      await touch('touchStart', [[point.x, point.y]])
      await touch('touchEnd', [])
    }
    await cdp('Page.navigate', { url: `${host.baseUrl}/` })
    await until(`${statusText}.startsWith('Connected')`, 'the page connected')
    await tapAt("document.querySelector('.actions-toggle')")
    await until("document.querySelector('.actions-panel') !== null && document.querySelector('.actions-toggle').getAttribute('aria-expanded') === 'true'", 'the Actions panel above the dock')
    const tabs = await evaluate("[...document.querySelectorAll('.actions-panel .keyboard-more-tab')].map((b) => b.textContent.trim())")
    const quick = await evaluate("[...document.querySelectorAll('.actions-panel .keyboard-more-grid[data-page=\"quick\"] button')].map((b) => b.querySelector('.more-label').textContent + ' ' + b.querySelector('.more-hint').textContent)")
    // M2.5: the owner's buttons, Now Playing and the PC come right after Quick (over HTTP, Media is its keys and there are no buttons).
    const expectedTabs = secure ? 'Quick,Buttons,Media,PC,Shortcuts,Keys,F1–F12' : 'Quick,Media,PC,Shortcuts,Keys,F1–F12'
    if (tabs.join(',') !== expectedTabs || quick.join(',') !== 'Copy Ctrl+C,Paste Ctrl+V,Undo Ctrl+Z,Select all Ctrl+A,Switch app Alt+Tab,Desktop Win+D') {
      throw new Error(`unexpected Actions panel: tabs ${tabs.join(', ')}; quick ${quick.join(', ')}`)
    }
    await sleep(300) // The panel's entrance.
    await screenshot('14b-actions.png')
    if (secure) {
      const mark = host.output().length
      await tapAt("[...document.querySelectorAll('.actions-panel .keyboard-more-grid button')].find((b) => b.querySelector('.more-label')?.textContent === 'Copy')")
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] keyboard: 1 shortcut(s), 1 key press(es)'), 'Copy on the PC')
      if (await evaluate("document.activeElement?.tagName === 'TEXTAREA' || document.activeElement?.tagName === 'INPUT'")) throw new Error('Actions must not open the keyboard')
      pass('the dock opens Actions without the keyboard: the Quick page first, each with the keys it presses on the PC (Copy · Ctrl+C …), then the library; Copy reaches the PC')
    } else {
      if (!(await evaluate("document.querySelector('.actions-note')?.textContent.includes('HTTPS') && [...document.querySelectorAll('.actions-panel .more-key')].every((b) => b.disabled)"))) {
        throw new Error('over HTTP the Actions panel must say it needs HTTPS and disable every action')
      }
      pass('over HTTP the Actions panel explains that it needs HTTPS, and every action is disabled')
    }
    // The Keys page here too has Esc, Tab and the arrows; the modifiers for the next key belong to keyboard mode only.
    await tapAt("[...document.querySelectorAll('.actions-panel .keyboard-more-tab')].find((b) => b.textContent.trim() === 'Keys')")
    await until("[...document.querySelectorAll('.actions-panel .more-key')].some((b) => b.textContent.trim() === 'Esc')", 'the Keys page with Esc')
    if (await evaluate("document.querySelector('.actions-panel .modifier-row') !== null")) throw new Error('the Actions panel must not show the modifiers (keyboard mode only)')
    await screenshot('14c-actions-keys.png')
    await tapAt("document.querySelector('.actions-toggle')")
    await until("document.querySelector('.actions-panel') === null", 'a second tap to close Actions')
  }

  step('M2.5: the owner\'s buttons, Now Playing, power and the presentation remote (dry run: nothing opens, plays, locks or shuts down)')
  {
    const tap = (expression) => evaluate(`(() => { const el = ${expression}; if (!el) throw new Error('missing: ' + ${JSON.stringify(expression)}); el.click(); return true })()`)
    const tab = (label) => evaluate(`(() => { const t = [...document.querySelectorAll('.actions-panel [role=tab]')].find((b) => b.textContent.trim() === ${JSON.stringify(label)}); t.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, cancelable: true })); return true })()`)
    await evaluate("document.querySelector('.actions-toggle').click()")
    await until("document.querySelector('.actions-panel') !== null", 'the Actions panel')
    if (!secure) {
      await tab('Media')
      if (await evaluate("document.querySelector('.now-playing') !== null")) throw new Error('Now Playing must need HTTPS')
      await tab('PC')
      if (!(await evaluate("document.querySelector('.present-tile')?.disabled === true && document.querySelector('.power') === null"))) throw new Error('over HTTP the presentation remote is disabled and there is no power')
      pass('over HTTP: no buttons, Media is its keys, the presentation remote is disabled and there are no power buttons')
    } else {
      let mark = host.output().length
      await tab('Buttons')
      await until("document.querySelectorAll('.deck-tile:not(.deck-skeleton)').length === 4", 'the owner\'s four buttons')
      // Each tile draws its icon from the shared set (by its outline), the folder its kind's own.
      const iconIds = new Map(JSON.parse(readFileSync(new URL('../src/shared/buttons/icons-v1.json', import.meta.url), 'utf8')).icons.map((i) => [i.path, i.id]))
      const drawn = await evaluate("[...document.querySelectorAll('.deck-tile')].map((t) => [t.getAttribute('aria-label') + '|' + t.dataset.color, t.querySelector('.deck-chip path')?.getAttribute('d') ?? ''])")
      const tiles = drawn.map(([tile, d]) => `${tile}|${iconIds.get(d) ?? 'none'}`)
      if (tiles.join(';') !== 'Mute mic, Win+Alt+K|purple|mic-off;News|red|news;Sign-off|teal|pen;Downloads|yellow|folder') throw new Error(`unexpected tiles: ${tiles.join('; ')}`)
      await screenshot('25-buttons.png')
      await tap("document.querySelector('.deck-tile[aria-label^=\"Mute mic\"]')")
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] keyboard: 1 shortcut(s)'), 'the keys on the PC')
      await until("document.querySelector('.deck-tile[aria-label^=\"Mute mic\"] .deck-badge[data-state=done]') !== null", 'a tick on the tile')
      await tap("document.querySelector('.deck-tile[aria-label=News]')")
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] would open a website'), 'the website (dry run)')
      await tap("document.querySelector('.deck-tile[aria-label=Sign-off]')")
      await host.waitFor((o) => /Buttons: .* typed a text\./.test(o.slice(mark)), 'the text typed')
      const said = host.output().slice(mark)
      if (said.includes('CANARY-button') || said.includes('news.example') || said.includes('Sign-off') || said.includes('Mute mic')) throw new Error('a press must never log the label, address or text')
      pass('Buttons: the owner\'s four tiles in their colors and icons; keys, a website and a text press on the PC and each tile shows a tick; the PC logs kinds only')

      mark = host.output().length
      await tab('Media')
      await until("document.querySelector('.np-title')?.textContent === 'Night Drive' && document.querySelector('.np-art img') !== null", 'Now Playing with its artwork')
      await sleep(400)
      await screenshot('26-now-playing.png')
      await tap("document.querySelector('.np-play')")
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] media: toggle'), 'play/pause on the PC')
      await until("document.querySelector('.np-play')?.getAttribute('aria-label') === 'Play'", 'paused at once on the phone')
      await evaluate("(() => { const s = document.querySelector('.np-level'); const set = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set; set.call(s, '70'); s.dispatchEvent(new Event('input', { bubbles: true })); return true })()")
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] media: volume'), 'the volume on the PC')
      pass('Now Playing: title, artist and artwork; play/pause and the volume reach the PC, and the screen follows at once')

      // M2.6: the same in the phone's own player. This browser has one too, so the check reads what the page tells it, and
      // presses its buttons with the page in the background, as iOS does from the Lock Screen.
      {
        const row = "document.querySelector('.np-phone')"
        const touchAt = async (expression) => {
          const point = await evaluate(`(() => { const el = ${expression}; el.scrollIntoView({ block: 'nearest' }); const r = el.getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
          await touch('touchStart', [[point.x, point.y]])
          await touch('touchEnd', [])
        }
        const told = `(() => { const m = navigator.mediaSession.metadata; return { title: m?.title, artist: m?.artist, art: m?.artwork[0]?.src ?? '', state: navigator.mediaSession.playbackState, buttons: Object.keys(window.__player).filter((a) => window.__player[a]).sort().join(), playing: window.__sounds.map((s) => !s.paused).join() } })()`
        const press = (action, details = {}) => evaluate(`window.__player[${JSON.stringify(action)}](${JSON.stringify({ action, ...details })})`)
        const setHidden = (hidden) => evaluate(`(() => {
          Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => '${hidden ? 'hidden' : 'visible'}' })
          document.dispatchEvent(new Event('visibilitychange'))
        })()`)
        const heading = await evaluate(`${row}?.querySelector('.np-phone-title')?.textContent`)
        const before = await evaluate(told)
        if (heading !== 'Lock Screen controls' || (await evaluate(`${row}.dataset.phase`)) !== 'off' || before.title || (await evaluate('window.__sounds.length')) !== 0) {
          throw new Error(`the Lock Screen controls must be off, and make no sound, until the owner turns them on: ${JSON.stringify({ heading, before })}`)
        }
        if (await evaluate(`${row}.getBoundingClientRect().bottom > document.querySelector('.actions-panel').getBoundingClientRect().bottom + 1`)) throw new Error('the switch for the Lock Screen controls must be seen without scrolling')
        await touchAt(`${row}.querySelector('.switch')`)
        await until(`${row}.dataset.phase === 'on' && window.__sounds.length === 2 && !window.__sounds[0].paused && window.__sounds[1].paused`, 'the controls up, showing paused, with one sound going on')
        await until('window.__sounds[0].currentTime > 0', 'the sound that keeps the app running to play')
        const sound = await evaluate("(() => { const s = window.__sounds[0]; return { loop: s.loop, muted: s.muted, volume: s.volume, seconds: Math.round(s.duration * 100) / 100 } })()")
        if (!sound.loop || sound.muted || sound.volume !== 1 || sound.seconds !== 10) throw new Error(`the sound that keeps the app running should be a loop at full volume, silent by itself: ${JSON.stringify(sound)}`)
        const up = await evaluate(told)
        if (up.title !== 'Night Drive' || up.artist !== 'The Example Band' || !up.art.startsWith('blob:') || up.state !== 'paused' || up.buttons !== 'nexttrack,pause,play,previoustrack,seekto') throw new Error(`the phone's player should show the PC's track with its buttons: ${JSON.stringify(up)}`)
        await screenshot('26b-lock-screen-controls.png')

        await setHidden(true)
        await sleep(300)
        mark = host.output().length
        await press('play')
        await host.waitFor((o) => o.slice(mark).includes('[dry-run] media: play'), 'play from the background')
        await press('nexttrack')
        await host.waitFor((o) => o.slice(mark).includes('[dry-run] media: next'), 'the next track from the background')
        await until("navigator.mediaSession.metadata?.title === 'Morning Light' && navigator.mediaSession.playbackState === 'playing' && window.__sounds.every((s) => !s.paused)", 'the next track in the phone\'s player')
        await press('seekto', { seekTime: 42 })
        await host.waitFor((o) => o.slice(mark).includes('[dry-run] media: seek'), 'a jump from the background')
        await press('pause')
        await host.waitFor((o) => o.slice(mark).includes('[dry-run] media: pause'), 'pause from the background')
        await until("navigator.mediaSession.playbackState === 'paused' && window.__sounds[1].paused && !window.__sounds[0].paused", 'paused, with the app kept running')
        // Connected, but nobody looks: what the PC sends waits there and is announced, as when the app is away. (Keys from the
        // phone pause the console's commands for 3 s, so press S until it is heard.)
        const waiting = () => host.output().slice(mark).includes('2 items wait for your iPhone: open Companion on it to receive them.')
        for (let tries = 0; tries < 12 && !waiting(); tries++) {
          host.press('s')
          await sleep(500)
        }
        await host.waitFor(waiting, 'the two files waiting for the iPhone')
        const received = 'Send to iPhone: “iPhone · Safari” received'
        await sleep(1500)
        if (host.output().slice(mark).includes(received)) throw new Error('nothing may arrive while the app is in the background')
        await setHidden(false)
        await host.waitFor((o) => o.slice(mark).includes(received), 'the files arriving once the app is in front again', 15000)
        await until("document.querySelector('.transfer-toggle').getAttribute('aria-label') === 'Transfer, something from your PC'", 'the dock saying something came, with the Media page still open')
        if (host.output().slice(mark).includes('Night Drive') || host.output().slice(mark).includes('Morning Light')) throw new Error('titles must never reach the PC\'s log')
        await screenshot('26c-back-in-front.png')
        pass('Lock Screen controls: off until turned on; then the PC\'s track, artwork and buttons in the phone\'s player; from the background play, next, a jump and pause reach the PC on the same connection, and files wait until the app is in front')

        await touchAt(`${row}.querySelector('.switch')`)
        await until(`${row}.dataset.phase === 'off' && navigator.mediaSession.metadata === null && window.__sounds.every((s) => s.paused)`, 'the controls gone')
        await openSettings()
        await evaluate("(() => { const d = document.querySelector('.event-list'); d.open = true; d.scrollIntoView({ block: 'center' }) })()")
        const events = await evaluate("[...document.querySelectorAll('.event-list li span')].map((e) => e.textContent)")
        for (const text of ['Turned on', 'Started', 'Companion went to the background', 'Tapped: play', 'Tapped: next', 'Tapped: pause', 'Companion is in front', 'Turned off', 'Ended: turned off']) {
          if (!events.includes(text)) throw new Error(`Settings › Developer should list "${text}": ${events.join('; ')}`)
        }
        if (/Night Drive|Morning Light|Example Band/.test(events.join())) throw new Error('titles must never be in the list of events')
        await sleep(300) // The sheet slides in.
        await screenshot('26d-lock-screen-events.png')
        await closeSettings()
        pass(`turned off: silent, and gone from the phone's player; Settings › Developer lists what happened (${events.length} events, no titles)`)
      }

      mark = host.output().length
      await tab('PC')
      await until("document.querySelectorAll('.power-button').length === 5", 'five power buttons')
      await screenshot('27-pc.png')
      await tap("document.querySelector('.power-button[data-action=lock]')")
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] power: would lock this PC'), 'a lock (dry run)')
      await tap("document.querySelector('.power-button[data-action=shutdown]')")
      await until("document.querySelector('.power-sheet') !== null", 'a question before shutting down')
      if (host.output().slice(mark).includes('shut down')) throw new Error('nothing may happen before the owner says yes')
      await tap("[...document.querySelectorAll('.power-sheet .sheet-button')].find((b) => b.textContent.trim() === 'Shut down')")
      await until("document.querySelector('.power-pending-text')?.textContent.startsWith('Shutting down in')", 'the countdown')
      await tap("document.querySelector('.power-cancel')")
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] power: the countdown is cancelled'), 'the shutdown cancelled')
      await until("document.querySelector('.power-pending') === null", 'the countdown gone')
      pass('PC: lock at once; shut down asks first, then counts down, and Cancel stops it')

      mark = host.output().length
      await tap("document.querySelector('.present-tile')")
      await until("document.querySelector('.present') !== null && document.querySelector('.actions-panel') === null", 'the presentation remote over the app')
      await tap("document.querySelector('.present-next')")
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] keyboard: 1 shortcut(s), 1 key press(es)'), 'Next (Page Down) on the PC')
      await tap("document.querySelector('.present-timer')")
      await tap("[...document.querySelectorAll('.present-length')].find((b) => b.textContent.trim() === '10 min')")
      await tap("[...document.querySelectorAll('.present-timer-panel .sheet-button')].find((b) => b.textContent.trim() === 'Start timer')")
      await tap("document.querySelector('.present-timer')")
      await until("document.querySelector('.present-timer')?.dataset.talk === 'running'", 'the talk timer running')
      await screenshot('28-presentation.png')
      await tap("document.querySelector('.present-close')")
      await until("document.querySelector('.present') === null", 'the remote closed')
      pass('the presentation remote: Next reaches the PC as a key, the talk timer runs, and it closes back to the app')
    }
    if (await evaluate("document.querySelector('.actions-panel') !== null")) await evaluate("document.querySelector('.actions-toggle').click()")
    await until("document.querySelector('.actions-panel') === null", 'Actions closed')
  }

  step('M1.5: the action row follows the app in front (dry run: A pretends another app is in front)')
  {
    const tapAt = async (expression) => {
      const point = await evaluate(`(() => { const r = (${expression}).getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
      await touch('touchStart', [[point.x, point.y]])
      await touch('touchEnd', [])
    }
    const rowLabels = "[...document.querySelectorAll('.context-row .row-action')].map((b) => b.textContent.trim()).join(',')"
    const chip = "(document.querySelector('.profile-chip')?.textContent ?? '')"
    const rowButton = (label) => `[...document.querySelectorAll('.context-row .row-action')].find((b) => b.textContent.trim() === ${JSON.stringify(label)})`
    const inSheet = (label) => `[...document.querySelectorAll('.row-sheet button')].find((b) => b.getAttribute('aria-label') === ${JSON.stringify(label)} || b.textContent.trim().startsWith(${JSON.stringify(label)}))`
    const clickInRowSheet = async (label) => {
      if (!(await evaluate(`(() => { const b = ${inSheet(label)}; b?.click(); return !!b })()`))) throw new Error(`the row's sheet has no "${label}" button`)
    }
    // Keys from the phone pause the console's commands for 3 s (so pasted text never acts as one): an A
    // pressed meanwhile is ignored, so press again until the dry run answers.
    const appInFront = async (name) => {
      const mark = host.output().length
      for (let tries = 0; tries < 12 && !host.output().slice(mark).includes(`[dry-run] app in front: `); tries++) {
        host.press('a')
        await sleep(500)
      }
      await host.waitFor((o) => o.slice(mark).includes(`[dry-run] app in front: ${name}`), `the dry run to pretend ${name} is in front`)
    }

    await cdp('Page.navigate', { url: `${host.baseUrl}/` })
    await until(`${statusText}.startsWith('Connected')`, 'the page connected')
    if (!secure) {
      if (await evaluate("document.querySelector('.context-row') !== null")) throw new Error('over HTTP there is no keyboard, so no action row')
      pass('over HTTP the action row stays hidden (it needs the keyboard, which needs HTTPS)')
    } else {
      await until(`${chip} === 'GeneralAuto' && ${rowLabels} === 'Copy,Paste,Undo,Switch app,Desktop'`, 'the General row with no known app in front')
      const padBefore = await evaluate("Math.round(document.querySelector('.touchpad').getBoundingClientRect().height)")

      // Automatic: VS Code in front.
      await appInFront('VS Code')
      await until(`${chip} === 'VS CodeAuto' && ${rowLabels} === 'Terminal,Commands,Go to file,Source,Debug'`, 'the VS Code row')
      if ((await evaluate("Math.round(document.querySelector('.touchpad').getBoundingClientRect().height)")) !== padBefore) throw new Error('switching profiles must not resize the touchpad')
      await screenshot('22-row-vscode.png')
      let mark = host.output().length
      await tapAt(rowButton('Terminal'))
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] keyboard: 1 shortcut(s), 1 key press(es)'), 'Terminal (Ctrl+`) on the PC')
      await tapAt("document.querySelector('.actions-toggle')")
      await until("document.querySelector('.actions-panel') !== null && document.querySelector('.context-row') === null", 'Actions open, the row out of the way')
      const tabs = await evaluate("[...document.querySelectorAll('.actions-panel .keyboard-more-tab')].map((b) => b.textContent.trim()).join(',')")
      if (tabs !== 'VS Code,Buttons,Media,PC,Shortcuts,Keys,F1–F12') throw new Error(`Actions should open on the VS Code page, got ${tabs}`)
      await tapAt("document.querySelector('.actions-toggle')")
      await until("document.querySelector('.context-row') !== null", 'the row back after closing Actions')
      pass('the row follows the app in front (General → VS Code) without resizing the touchpad; Terminal reaches the PC; Actions opens on the VS Code page and the row steps aside')

      // Chrome in front; then lock VS Code: its actions are refused while Chrome is in front.
      await appInFront('Chrome')
      await until(`${chip} === 'ChromeAuto' && ${rowLabels} === '←,→,↻,Next tab,New tab,Close tab,Address,Find'`, 'the Chrome row')
      await tapAt("document.querySelector('.profile-chip')")
      await until("document.querySelector('.row-sheet') !== null", "the row's sheet")
      await clickInRowSheet('VS Code')
      await until("[...document.querySelectorAll('.profile-option')].find((b) => b.textContent.startsWith('VS Code'))?.getAttribute('aria-checked') === 'true'", 'VS Code locked')
      await closeSettings()
      await until(`${chip} === 'VS CodeLocked' && document.querySelector('.context-row')?.dataset.away === 'true'`, 'the locked VS Code row, marked away while Chrome is in front')
      mark = host.output().length
      await tapAt(rowButton('Terminal'))
      await until("document.querySelector('.keyboard-notice')?.textContent === 'VS Code isn’t in front on the PC, so nothing was pressed.'", 'the wrong-app notice')
      await sleep(300)
      if (host.output().slice(mark).includes('shortcut(s)')) throw new Error('a VS Code action must not reach Chrome')
      await screenshot('23-row-locked-away.png')
      pass('a locked profile stays, says it is locked, and its actions are refused while another app is in front: nothing reached Chrome')

      // Customize the VS Code row; it survives a restart of the app.
      await tapAt("document.querySelector('.profile-chip')")
      await until("document.querySelector('.row-sheet') !== null", "the row's sheet")
      await clickInRowSheet('Remove Go to file')
      await clickInRowSheet('Move Start or continue debugging left')
      await clickInRowSheet('Add Stop debugging')
      await sleep(200)
      await screenshot('24-row-sheet.png')
      await closeSettings()
      await until(`${rowLabels} === 'Terminal,Commands,Debug,Source,Stop'`, 'the customized row')
      await cdp('Page.reload', {})
      await until(`${statusText}.startsWith('Connected') && ${chip} === 'VS CodeLocked' && ${rowLabels} === 'Terminal,Commands,Debug,Source,Stop'`, 'the customized, locked row after a restart')
      pass('remove, move and add: the VS Code row is customized, and the row, its order and the lock survive a reload')

      // Back to automatic; Ableton Live 12 has its documented metronome key.
      await tapAt("document.querySelector('.profile-chip')")
      await until("document.querySelector('.row-sheet') !== null", "the row's sheet")
      await clickInRowSheet('Automatic')
      await closeSettings()
      await until(`${chip} === 'ChromeAuto'`, 'automatic again: Chrome')
      await appInFront('Ableton Live 12')
      await until(`${chip} === 'LiveAuto' && ${rowLabels} === 'Play/Stop,Record,Metronome,Undo,Redo,View'`, 'the Ableton Live row')
      if (await evaluate(`${rowButton('Metronome')}.dataset.needsKeys !== undefined`)) throw new Error('Live 12 documents O for the metronome: it needs no setup')
      mark = host.output().length
      await tapAt(rowButton('Metronome'))
      await host.waitFor((o) => o.slice(mark).includes('[dry-run] keyboard: 1 shortcut(s), 1 key press(es)'), 'the metronome key on the PC')
      pass('back to automatic follows the PC again; Ableton Live 12 gets Play/Stop, Record, Metronome (O), Undo, Redo, View')

      // Hide the row in Settings, and show it again.
      await openSettings()
      await evaluate("[...document.querySelectorAll('.toggle')].find((t) => t.textContent.startsWith('Actions row')).querySelector('input').click()")
      await closeSettings()
      await until("document.querySelector('.context-row') === null", 'the row hidden')
      await openSettings()
      await evaluate("[...document.querySelectorAll('.toggle')].find((t) => t.textContent.startsWith('Actions row')).querySelector('input').click()")
      await closeSettings()
      await until("document.querySelector('.context-row') !== null", 'the row shown again')
      await appInFront('no known app')
      await until(`${chip} === 'GeneralAuto'`, 'General again')
      pass('Settings › Controls › Actions row hides the row and brings it back')
    }
  }

  step('M2.1: Screen Preview (dry run: a test pattern of two pretend displays, never this PC\'s screen)')
  {
    // A PC with one display (the owner's): while window.__oneDisplay is set, the display lists the PC sends reach the
    // page trimmed to the first display, so the real code renders the one-display layout (no selector). Pictures and
    // everything else pass through untouched. And a stand-in for the iPhone's share sheet: it records the file it is
    // given (name, type, size and its decoded pixel size), never the picture; window.__shareMode makes it cancel, or
    // makes file sharing unsupported, where downloads (an <a download> click) are recorded instead of followed.
    const { identifier: screenScripts } = await cdp('Page.addScriptToEvaluateOnNewDocument', {
      source: `(() => {
        const Native = window.WebSocket
        // Screen Preview's requests and answers, counted (times only), to prove captures never overlap.
        window.__screen = { asked: 0, answered: 0, overlaps: 0, points: [], pointAnswers: [], liveFrames: 0, acks: 0, maxAhead: 0 }
        window.WebSocket = class extends Native {
          constructor(...args) {
            super(...args)
            // A new session: requests sent on the old socket can't be answered on this one (its end dropped them).
            window.__screen.open = []
            window.__screen.answered = window.__screen.asked
          }
          send(data) {
            if (typeof data === 'string' && data.includes('"screen.capture"')) {
              const id = JSON.parse(data).id
              if (window.__screen.asked > window.__screen.answered) {
                window.__screen.overlaps += 1
                window.__screen.overlapLog = [...(window.__screen.overlapLog ?? []), { sending: id, open: [...(window.__screen.open ?? [])] }]
              }
              window.__screen.open = [...(window.__screen.open ?? []), id]
              window.__screen.asked += 1
            }
            if (typeof data === 'string' && data.includes('"screen.point"')) window.__screen.points.push(JSON.parse(data))
            if (typeof data === 'string' && data.includes('"live.ack"')) window.__screen.acks = Math.max(window.__screen.acks, JSON.parse(data).seq)
            if (typeof data === 'string' && /"type":"(screen|live)\./.test(data) && !data.includes('"live.ack"')) {
              const m = JSON.parse(data)
              window.__trace = [...(window.__trace ?? []), Math.round(performance.now()) + ' > ' + m.type + (m.id ? ':' + m.id : '') + (m.quality ? ':' + m.quality : '') + (m.display !== undefined ? ':d' + m.display : '')].slice(-60)
            }
            return super.send(data)
          }
          set onmessage(handler) {
            super.onmessage = (event) => {
              if (typeof event.data === 'string' && /"type":"(screen\.(frame|refused|state)|live\.state)"/.test(event.data)) {
                const m = JSON.parse(event.data)
                window.__trace = [...(window.__trace ?? []), Math.round(performance.now()) + ' < ' + m.type + (m.id ? ':' + m.id : '') + (m.state ? ':' + m.state : '') + (m.error || m.reason ? ':' + (m.error || m.reason) : '')].slice(-60)
              }
              if (typeof event.data === 'string' && /"type":"screen\.(frame|refused)"/.test(event.data)) {
                window.__screen.answered += 1
                const answer = JSON.parse(event.data)
                window.__screen.open = (window.__screen.open ?? []).filter((id) => id !== answer.id)
                window.__screen.answers = [...(window.__screen.answers ?? []), answer.type + ':' + answer.id + (answer.error ? ':' + answer.error : '')].slice(-12)
              }
              if (typeof event.data === 'string' && /"type":"screen\.point(ed|_refused)"/.test(event.data)) window.__screen.pointAnswers.push(JSON.parse(event.data))
              if (typeof event.data === 'string' && event.data.includes('"type":"live.frame"')) {
                const seq = JSON.parse(event.data).seq
                window.__screen.liveFrames += 1
                window.__screen.maxAhead = Math.max(window.__screen.maxAhead, seq - window.__screen.acks)
              }
              if (!window.__oneDisplay || typeof event.data !== 'string') return handler(event)
              const message = JSON.parse(event.data)
              if (Array.isArray(message.displays)) message.displays = message.displays.slice(0, 1)
              return handler(new MessageEvent('message', { data: JSON.stringify(message) }))
            }
          }
        }
        // A decoder that hands each frame over only when the next comes out (or on flush), as an iPad's did (M2.2).
        const NativeDecoder = window.VideoDecoder
        if (NativeDecoder) {
          window.VideoDecoder = class extends NativeDecoder {
            constructor(init) {
              const held = []
              super({
                output: (frame) => {
                  if (!window.__holdOneFrame) return init.output(frame)
                  held.push(frame)
                  while (held.length > 1) init.output(held.shift())
                },
                error: init.error,
              })
              this.held = held
              this.deliver = init.output
            }
            flush() {
              return super.flush().then(() => {
                while (this.held.length > 0) this.deliver(this.held.shift())
              })
            }
          }
        }
        window.__shared = []
        window.__downloads = []
        window.__shareMode = 'share'
        Object.defineProperty(navigator, 'canShare', { configurable: true, value: (data) => window.__shareMode !== 'unsupported' && Array.isArray(data?.files) })
        Object.defineProperty(navigator, 'share', { configurable: true, value: async (data) => {
          const file = data.files[0]
          const bitmap = await createImageBitmap(file)
          window.__shared.push({ name: file.name, type: file.type, size: file.size, width: bitmap.width, height: bitmap.height, keys: Object.keys(data) })
          bitmap.close()
          if (window.__shareMode === 'cancel') throw new DOMException('The share was cancelled', 'AbortError')
        } })
        document.addEventListener('click', (event) => {
          const link = event.target
          if (link instanceof HTMLAnchorElement && link.download) {
            window.__downloads.push({ name: link.download, blob: link.href.startsWith('blob:') })
            event.preventDefault()
          }
        }, true)
      })()`,
    })
    await cdp('Page.navigate', { url: `${host.baseUrl}/` })
    await until(`${statusText}.startsWith('Connected')`, 'the page connected')
    const button = "document.querySelector('.status-bar .screen-button')"
    if (!secure) {
      if (await evaluate(`${button} !== null`)) throw new Error('over HTTP there is no Screen Preview (it needs HTTPS)')
      pass('over HTTP the Screen Preview button stays hidden: the PC grants the screen only over HTTPS')
    } else {
      const image = "document.querySelector('.screen-preview .screen-image')"
      const source = `(${image}?.getAttribute('src') ?? '')`
      const pad = "document.querySelector('.screen-preview .touchpad')"
      const footerText = "document.querySelector('.screen-footer').textContent"
      const zoomed = "document.querySelector('.screen-viewport').dataset.zoomed === 'true'"
      const centerOf = (expression) => evaluate(`(() => { const r = (${expression}).getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
      const tap = async (expression) => {
        const point = await centerOf(expression)
        await touch('touchStart', [[point.x, point.y]])
        await touch('touchEnd', [])
      }
      const press = (expression) => evaluate(`(${expression}).click()`)
      const dryRunInput = /\[dry-run\] (left|right|middle|zoom|[1-9]\d* move)/
      // How the picture keeps up (M2.2: one control beside the footer): Still, Auto Refresh at 1, 2 or 4 a second, Live.
      const pace = (choice) => choice === 'still' ? "document.querySelector('.screen-rate button[aria-label^=\"Still\"]')"
        : choice === 'live' ? "document.querySelector('.screen-rate button[aria-label^=\"Live video\"]')"
        : `document.querySelector('.screen-rate button[aria-label^="Auto Refresh, ${choice} picture"]')`
      const autoOn = "[...document.querySelectorAll('.screen-rate button[aria-label^=\"Auto Refresh\"]')].some((b) => b.getAttribute('aria-checked') === 'true')"

      const mark = host.output().length
      await tap(button)
      await until(`${image}?.complete && ${image}.naturalWidth === 1920 && ${source}.startsWith('blob:')`, 'the first picture (display 1, 1920 × 1080)')
      await host.waitFor((o) => o.slice(mark).includes('Screen Preview: “') && o.slice(mark).includes('” is viewing this PC\'s screen.'), 'the PC to say the phone is viewing its screen')
      // The one-time hint on opening (what a tap does) gives way to the picture's line after a few seconds.
      await until(`${footerText}.startsWith('Display')`, 'the picture footer after the opening hint', 8000)
      const footer = await evaluate(footerText)
      if (!/^Display 1 · 1920 × 1080 · \d\d:\d\d:\d\d · \d+ KB in \d+\.\d s( · shown in \d+ ms)?$/.test(footer)) throw new Error(`unexpected footer: ${footer}`)
      if (!(await evaluate(`${pad} !== null`))) throw new Error('the preview should show its touchpad by default')
      await screenshot('14b-screen-preview.png')
      await colorScheme('dark')
      await screenshot('14c-screen-preview-dark.png')
      await colorScheme('light')
      pass(`the monitor button opens Screen Preview: the first picture full quality (1920 × 1080) from a blob: URL, the touchpad under it; footer "${footer.replace(/\d\d:\d\d:\d\d/, 'hh:mm:ss')}"; the PC says the phone is viewing`)

      // Pinch and pan on the picture: they zoom it and never reach the PC.
      const inputMark = host.output().length
      const box = await centerOf("document.querySelector('.screen-viewport')")
      await touch('touchStart', [[box.x - 40, box.y], [box.x + 40, box.y]])
      for (let i = 1; i <= 6; i++) await touch('touchMove', [[box.x - 40 - i * 15, box.y], [box.x + 40 + i * 15, box.y]])
      await touch('touchEnd', [])
      await until(zoomed, 'the pinch to zoom in')
      const scale = await evaluate(`Number(/scale\\(([0-9.]+)\\)/.exec(${image}.style.transform)[1])`)
      if (!(scale > 2 && scale < 3.5)) throw new Error(`a pinch from 80 to 260 px should zoom about 3.25×, got ${scale}`)
      await touch('touchStart', [[box.x, box.y]])
      for (let i = 1; i <= 5; i++) await touch('touchMove', [[box.x + i * 20, box.y + i * 4]])
      await touch('touchEnd', [])
      await sleep(400)
      if (dryRunInput.test(host.output().slice(inputMark))) throw new Error('touches on the picture must not reach the PC')
      await screenshot('14d-screen-preview-zoomed.png')
      pass(`pinching zooms the picture (${scale.toFixed(2)}×) and a finger pans it; nothing reaches the PC`)

      // After the gestures the page keeps its own scale (they zoomed the picture, not the page), and a real tap right
      // after a pinch presses a button. (Chromium alone swallows a tap that lands within about a second of a fast swipe:
      // its tap suppression for a tap that stops a fling. That is why the buttons below are clicked, not tapped. Found
      // 2026-11-22 when a first version of this check tapped right after a fast pan; on the iPhone it is checked by hand.)
      {
        if ((await evaluate('visualViewport.scale')) !== 1) throw new Error('the gestures on the picture must not zoom the page')
        const point = await centerOf("document.querySelector('.screen-refresh')")
        const before = await evaluate(source)
        await sleep(800)
        await touch('touchStart', [[box.x - 40, box.y], [box.x + 40, box.y]])
        for (let i = 1; i <= 4; i++) await touch('touchMove', [[box.x - 40 - i * 5, box.y], [box.x + 40 + i * 5, box.y]])
        await touch('touchEnd', [])
        await sleep(500)
        await touch('touchStart', [[point.x, point.y]])
        await touch('touchEnd', [])
        await until(`${source} !== ${JSON.stringify(before)} && ${image}.complete`, 'the first tap on Refresh right after a pinch to bring a new picture')
        pass('after the gestures the page keeps its own scale, and the first tap on a button right after a pinch works')
      }

      // The touchpad in the preview moves, clicks and scrolls the PC, and leaves the picture as it is.
      {
        const padMark = host.output().length
        const viewBefore = await evaluate(`${image}.style.transform`)
        const p = await centerOf(pad)
        await touch('touchStart', [[p.x, p.y]])
        for (let i = 1; i <= 8; i++) await touch('touchMove', [[p.x + i * 6, p.y + i * 3]])
        await touch('touchEnd', [])
        await host.waitFor((o) => /\[dry-run\] [1-9]\d* move\(s\)/.test(o.slice(padMark)), 'pointer motion from the preview\'s touchpad', 5000)
        await sleep(400) // A tap after a drag must not be read as its double tap.
        const tapMark = host.output().length
        await touch('touchStart', [[p.x, p.y]])
        await touch('touchEnd', [])
        await host.waitFor((o) => o.slice(tapMark).includes('[dry-run] left down') && o.slice(tapMark).includes('[dry-run] left up'), 'a click from the preview\'s touchpad', 5000)
        await sleep(400)
        const scrollMark = host.output().length
        await touch('touchStart', [[p.x - 20, p.y], [p.x + 20, p.y]])
        for (let i = 1; i <= 8; i++) await touch('touchMove', [[p.x - 20, p.y - i * 12], [p.x + 20, p.y - i * 12]])
        await touch('touchEnd', [])
        await host.waitFor((o) => /[1-9]\d* scroll\(s\)/.test(o.slice(scrollMark)), 'scrolling from the preview\'s touchpad', 5000)
        if ((await evaluate(`${image}.style.transform`)) !== viewBefore) throw new Error('the touchpad must not move or zoom the picture')
        pass('the touchpad under the picture moves the pointer, clicks and scrolls on the PC, and leaves the picture\'s zoom as it was')
      }

      // Save/Share, while zoomed in: the whole picture as the PC sent it, a real JPEG file with a meaningful name.
      {
        await press("document.querySelector('.screen-share')")
        await until('window.__shared.length === 1', 'the share sheet to get the file')
        const file = await evaluate('window.__shared[0]')
        if (!/^Companion screen \d{4}-\d\d-\d\d at \d\d\.\d\d\.\d\d \(display 1\)\.jpg$/.test(file.name) || file.type !== 'image/jpeg') throw new Error(`unexpected file: ${JSON.stringify(file)}`)
        if (file.width !== 1920 || file.height !== 1080) throw new Error(`the shared picture should be the whole display at full size, not the zoomed view: ${JSON.stringify(file)}`)
        if (JSON.stringify(file.keys) !== '["files"]') throw new Error(`the share should carry the file only: ${JSON.stringify(file.keys)}`)
        await until(`${footerText} === 'Shared.'`, 'the preview to say it was shared')
        await evaluate("window.__shareMode = 'cancel'")
        await press("document.querySelector('.screen-share')")
        await until('window.__shared.length === 2', 'the second share')
        await sleep(300)
        const afterCancel = await evaluate(footerText)
        if (/couldn|again|download/i.test(afterCancel)) throw new Error(`a cancelled share should say nothing alarming: ${afterCancel}`)
        if ((await evaluate('window.__downloads.length')) !== 0) throw new Error('a cancelled share must not fall back to a download')
        await evaluate("window.__shareMode = 'unsupported'")
        await press("document.querySelector('.screen-share')")
        await until('window.__downloads.length === 1', 'the download fallback')
        const download = await evaluate('window.__downloads[0]')
        if (download.name !== file.name.replace(/at \d\d\.\d\d\.\d\d/, download.name.match(/at \d\d\.\d\d\.\d\d/)[0]) || !download.blob) throw new Error(`unexpected download: ${JSON.stringify(download)}`)
        await until(`${footerText} === 'Sent as a download: find it in Files › Downloads.'`, 'the preview to say where the download goes')
        if (!(await evaluate(zoomed))) throw new Error('sharing must leave the zoom as it was')
        await evaluate("window.__shareMode = 'share'")
        pass(`Save/Share while zoomed hands over the whole display (${file.width} × ${file.height} JPEG, ${Math.round(file.size / 1024)} KB, "${file.name.replace(/\d{4}-\d\d-\d\d at \d\d\.\d\d\.\d\d/, 'date at time')}"), files only; a cancel is quiet; without file sharing it falls back to a download`)
      }

      // Zoomed far in, the picture and the touchpad stay two separate, fixed regions: the zoom only moves the picture
      // inside its own clipped box, never the touchpad's place or size, and each keeps its own gestures (owner's request,
      // 2026-11-22: the touchpad must not live on the black bands around the picture, which zooming removes).
      {
        const regions = () => evaluate(`(() => {
          const r = (s) => { const b = document.querySelector(s).getBoundingClientRect(); return { left: b.left, top: b.top, width: b.width, height: b.height } }
          const scale = Number(/scale\\(([0-9.]+)\\)/.exec(${image}.style.transform)[1])
          return { box: r('.screen-viewport'), pad: r('.screen-pad'), image: r('.screen-preview .screen-image'), scale, transform: ${image}.style.transform }
        })()`)
        const same = (a, b) => ['left', 'top', 'width', 'height'].every((k) => Math.abs(a[k] - b[k]) < 0.5)
        const pinchOut = async (at, from, to) => {
          await touch('touchStart', [[at.x - from, at.y], [at.x + from, at.y]])
          for (let i = 1; i <= 6; i++) await touch('touchMove', [[at.x - from - ((to - from) * i) / 6, at.y], [at.x + from + ((to - from) * i) / 6, at.y]])
          await touch('touchEnd', [])
          await sleep(200)
        }
        const padHits = () => evaluate(`(() => {
          const p = document.querySelector('.screen-pad').getBoundingClientRect()
          const points = [[p.left + 8, p.top + 8], [p.right - 8, p.top + 8], [p.left + 8, p.bottom - 8], [p.right - 8, p.bottom - 8], [p.left + p.width / 2, p.top + p.height / 2]]
          return points.map(([x, y]) => { const hits = document.elementsFromPoint(x, y); return { pad: hits[0]?.closest('.touchpad') !== null, image: hits.some((e) => e.classList.contains('screen-image')) } })
        })()`)
        const padMoves = async (dx, dy, start) => {
          const moveMark = host.output().length
          const p = start ?? (await centerOf(pad))
          await touch('touchStart', [[p.x, p.y]])
          for (let i = 1; i <= 8; i++) await touch('touchMove', [[p.x + (dx * i) / 8, p.y + (dy * i) / 8]])
          await touch('touchEnd', [])
          await host.waitFor((o) => /\[dry-run\] [1-9]\d* move\(s\)/.test(o.slice(moveMark)), 'pointer motion from the preview\'s touchpad', 5000)
        }

        const at3 = await regions()
        const middle = await centerOf("document.querySelector('.screen-viewport')")
        for (let i = 0; i < 3; i++) await pinchOut(middle, 20, 150)
        const most = await regions()
        if (most.scale < 8) throw new Error(`three wide pinches should zoom the picture close to its limit (about 10.8× here), got ${most.scale}`)
        if (!same(at3.box, most.box) || !same(at3.pad, most.pad)) throw new Error(`zooming must not move or resize the picture's box or the touchpad: ${JSON.stringify({ at3, most })}`)
        if (most.image.width < most.box.width * 5 || most.image.height < most.box.height * 5) throw new Error(`the zoomed picture should be far larger than its box: ${JSON.stringify(most)}`)
        if ((await evaluate("getComputedStyle(document.querySelector('.screen-viewport')).overflow")) !== 'hidden') throw new Error('the picture box must clip the zoomed picture')
        const hits = await padHits()
        if (!hits.every((h) => h.pad && !h.image)) throw new Error(`every point of the touchpad must reach the touchpad, never the zoomed picture: ${JSON.stringify(hits)}`)
        await screenshot('14k-screen-preview-zoomed-with-touchpad.png')

        // The touchpad at the deepest zoom: moves the PC's pointer, and the picture stays exactly as it was.
        await padMoves(60, 30)
        if ((await evaluate(`${image}.style.transform`)) !== most.transform) throw new Error('the touchpad must not move or zoom the picture')

        // Across the boundary: a pinch that starts on the picture keeps belonging to it as the fingers slide over the
        // touchpad (nothing reaches the PC); a drag that starts on the touchpad keeps moving the pointer over the picture.
        const crossMark = host.output().length
        const bottom = most.box.top + most.box.height - 12
        const padTop = most.pad.top + 40
        await touch('touchStart', [[middle.x - 30, bottom], [middle.x + 30, bottom]])
        for (let i = 1; i <= 6; i++) await touch('touchMove', [[middle.x - 30, bottom + ((padTop - bottom) * i) / 6], [middle.x + 30, bottom + ((padTop - bottom) * i) / 6]])
        await touch('touchEnd', [])
        await sleep(500)
        if (dryRunInput.test(host.output().slice(crossMark)) || /[1-9]\d* scroll\(s\)/.test(host.output().slice(crossMark))) throw new Error('a gesture that starts on the picture must not reach the PC, even over the touchpad')
        const beforeUp = await evaluate(`${image}.style.transform`)
        const p = await centerOf(pad)
        await padMoves(0, -(p.y - (most.box.top + most.box.height / 2)), p)
        if ((await evaluate(`${image}.style.transform`)) !== beforeUp) throw new Error('a drag that starts on the touchpad must not move the picture, even over it')

        // Turned while zoomed far in: side by side, never overlapping; the zoom kept; the touchpad still the touchpad.
        await cdp('Emulation.setDeviceMetricsOverride', { width: 844, height: 390, deviceScaleFactor: 2, mobile: true, screenOrientation: { type: 'landscapePrimary', angle: 90 } })
        await sleep(400)
        const turned = await regions()
        if (turned.pad.left < turned.box.left + turned.box.width - 0.5) throw new Error(`turned, the touchpad must be beside the picture, not over it: ${JSON.stringify(turned)}`)
        if (turned.scale < 8) throw new Error(`turning the phone should keep the zoom, got ${turned.scale}`)
        if (!(await padHits()).every((h) => h.pad && !h.image)) throw new Error('turned and zoomed, every point of the touchpad must reach the touchpad')
        await screenshot('14l-screen-preview-zoomed-turned.png')
        await padMoves(50, 0)
        await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 2, mobile: true, screenOrientation: { type: 'portraitPrimary', angle: 0 } })
        await sleep(400)

        // Collapsing the touchpad while zoomed: the picture's box grows, the zoom stays; showing it again restores both regions.
        const upright = await regions()
        await press("document.querySelector('.screen-touchpad-toggle')")
        await until(`${pad} === null`, 'the touchpad collapsed')
        await sleep(300)
        const alone = await evaluate("document.querySelector('.screen-viewport').getBoundingClientRect().height")
        const aloneScale = await evaluate(`Number(/scale\\(([0-9.]+)\\)/.exec(${image}.style.transform)[1])`)
        if (alone < upright.box.height * 2 || aloneScale < 8) throw new Error(`without the touchpad the picture's box should grow and keep the zoom: ${alone} px tall (was ${upright.box.height}), ${aloneScale}×`)
        await press("document.querySelector('.screen-touchpad-toggle')")
        await until(`${pad} !== null`, 'the touchpad back')
        await sleep(300)
        const back = await regions()
        if (!same(back.box, upright.box) || !same(back.pad, upright.pad)) throw new Error(`showing the touchpad again should restore both regions: ${JSON.stringify({ upright, back })}`)
        await padMoves(-40, 20)
        pass(`zoomed to ${most.scale.toFixed(1)}× (the picture ${Math.round(most.image.width)} × ${Math.round(most.image.height)} px inside its ${Math.round(most.box.width)} × ${Math.round(most.box.height)} box): the box and the touchpad keep their place and size, every point of the touchpad reaches the touchpad, it moves the pointer without touching the picture, gestures keep to the area they started in across the boundary, turned they sit side by side with the zoom kept, and collapsing the touchpad grows the picture's box (${Math.round(alone)} px) without losing the zoom`)
      }

      // Refresh: a new picture, the zoom kept (same display).
      const first = await evaluate(source)
      await press("document.querySelector('.screen-refresh')")
      await until(`${source} !== ${JSON.stringify(first)} && ${image}.complete`, 'a new picture after Refresh')
      if (!(await evaluate(zoomed))) throw new Error('a new picture of the same display must keep the zoom')
      pass('Refresh brings a new picture and keeps the zoom')

      // Auto Refresh while the touchpad moves the pointer: pictures keep coming about once a second and the motion
      // keeps reaching the PC; neither waits for the other.
      {
        const sources = new Set()
        await press(pace(1))
        await until(autoOn, 'Auto Refresh on')
        const moveMark = host.output().length
        const p = await centerOf(pad)
        const autoStart = Date.now()
        let step = 0
        await touch('touchStart', [[p.x, p.y]])
        while (Date.now() - autoStart < 3600) {
          step += 1
          await touch('touchMove', [[p.x + (step % 20) * 4, p.y + (step % 10) * 3]])
          sources.add(await evaluate(source))
          await sleep(60)
        }
        await touch('touchEnd', [])
        await sleep(300)
        const moves = [...host.output().slice(moveMark).matchAll(/\[dry-run\] (\d+) move\(s\)/g)].reduce((sum, m) => sum + Number(m[1]), 0)
        if (sources.size < 3 || sources.size > 5) throw new Error(`Auto Refresh should bring about one picture a second while the pointer moves (3 to 5 in 3.6 s), got ${sources.size}`)
        if (moves < step / 2) throw new Error(`the pointer should keep moving during Auto Refresh: ${moves} moves for ${step} finger moves`)
        pass(`Auto Refresh brought ${sources.size} pictures in 3.6 s while the preview's touchpad moved the pointer (${moves} moves reached the PC for ${step} finger moves)`)
      }

      // 4 pictures a second (the owner's choice beside the footer), still one at a time, while the touchpad moves the
      // pointer; then back to once a second. The choice is the phone's setting; Auto Refresh stays on throughout.
      {
        const rateButton = (rate) => pace(rate)
        if ((await evaluate(`${rateButton(1)}.getAttribute('aria-checked')`)) !== 'true') throw new Error('Auto Refresh should start at 1 picture a second')
        await press(rateButton(4))
        await until(`${rateButton(4)}.getAttribute('aria-checked') === 'true'`, '4 pictures a second chosen')
        await sleep(600)
        const marks = await evaluate('({ ...window.__screen })')
        const sources = new Set()
        const moveMark = host.output().length
        const p = await centerOf(pad)
        const started = Date.now()
        let step = 0
        await touch('touchStart', [[p.x, p.y]])
        while (Date.now() - started < 3000) {
          step += 1
          await touch('touchMove', [[p.x + (step % 20) * 4, p.y + (step % 10) * 3]])
          sources.add(await evaluate(source))
          await sleep(30)
        }
        await touch('touchEnd', [])
        const counts = await evaluate('({ ...window.__screen })')
        const asked = counts.asked - marks.asked
        const fast = await evaluate(footerText)
        await screenshot('14m-screen-preview-4-a-second.png')
        await sleep(300)
        const moves = [...host.output().slice(moveMark).matchAll(/\[dry-run\] (\d+) move\(s\)/g)].reduce((sum, m) => sum + Number(m[1]), 0)
        if (asked < 9 || asked > 13) throw new Error(`4 a second should ask for about 12 pictures in 3 s, asked for ${asked}`)
        if (sources.size < 8) throw new Error(`4 a second should show a new picture about every 250 ms, saw ${sources.size} in 3 s`)
        if (counts.overlaps !== 0) throw new Error(`a capture was asked for while another was on its way (${counts.overlaps} times)`)
        if (moves < step / 2) throw new Error(`the pointer should keep moving at 4 pictures a second: ${moves} moves for ${step} finger moves`)
        if (!/^Updating [34]\.\d\/s · \d\d:\d\d:\d\d · \d+ KB in \d\.\d\d s( · shown in \d+ ms)?$/.test(fast)) throw new Error(`the footer should show the rate achieved: ${fast}`)
        if ((await evaluate("JSON.parse(localStorage.getItem('companion.settings.v1')).screenAutoRate")) !== 4) throw new Error('the rate should be kept in the phone\'s settings')

        await press(rateButton(1))
        await sleep(1200)
        const slowMark = (await evaluate('window.__screen')).asked
        await sleep(3000)
        const slow = (await evaluate('window.__screen')).asked - slowMark
        if (slow < 2 || slow > 4) throw new Error(`back at 1 a second, Auto Refresh should ask about 3 times in 3 s, asked ${slow}`)
        if ((await evaluate('window.__screen.overlaps')) !== 0) throw new Error('captures overlapped')
        pass(`4 a second: ${asked} pictures asked for in 3 s, ${sources.size} shown, never two at once, the pointer kept moving (${moves} moves for ${step} finger moves), the footer says "${fast}"; back at 1 a second: ${slow} in 3 s`)
      }
      // Direct clicks (M2.2): a deliberate single tap clicks on the PC there, after the double-tap window; a long press
      // only moves the pointer; double tap, pinch and pan stay the picture's own; View only turns taps off; a picture
      // too old for a click is replaced instead. Auto Refresh is on (once a second) at the start.
      {
        const viewport = "document.querySelector('.screen-viewport')"
        const pointsSent = () => evaluate('window.__screen.points.length')
        const answers = () => evaluate('window.__screen.pointAnswers.length')
        const tapAt = async (p) => {
          await touch('touchStart', [[p.x, p.y]])
          await touch('touchEnd', [])
        }
        const expectedAt = (p) => evaluate(`(() => { const r = ${image}.getBoundingClientRect(); return { x: (${p.x} - r.left) / r.width, y: (${p.y} - r.top) / r.height } })()`)
        const transform = () => evaluate(`${image}.style.transform`)
        const clicked = (from) => /\[dry-run\] pointer placed from the screen preview[\s\S]*\[dry-run\] left down[\s\S]*\[dry-run\] left up/.test(host.output().slice(from))
        const pressed = (from) => /\[dry-run\] (left|right|middle) /.test(host.output().slice(from))

        // Pinching in: back towards the whole picture (a double tap double-clicks unless View only, so it can't).
        const pinchIn = async () => {
          const c = await centerOf(viewport)
          await touch('touchStart', [[c.x - 150, c.y], [c.x + 150, c.y]])
          for (let i = 1; i <= 6; i++) await touch('touchMove', [[c.x - 150 + i * 22, c.y], [c.x + 150 - i * 22, c.y]])
          await touch('touchEnd', [])
        }
        const doubleClicked = (from) => /\[dry-run\] pointer placed from the screen preview[\s\S]*\[dry-run\] left down[\s\S]*\[dry-run\] left up[\s\S]*\[dry-run\] left down[\s\S]*\[dry-run\] left up/.test(host.output().slice(from))
        const lefts = (from) => (host.output().slice(from).match(/\[dry-run\] left down/g) ?? []).length
        let mark = host.output().length
        for (let i = 0; i < 4 && (await evaluate(zoomed)); i++) await pinchIn()
        await until(`!(${zoomed})`, 'the whole picture again (pinched in)')
        await sleep(500)
        if ((await pointsSent()) !== 0 || pressed(mark)) throw new Error('pinching must never click')

        // A single tap: one screen.point (click) at exactly the spot under the finger, after the double-tap window.
        const box = await evaluate(`(() => { const r = ${viewport}.getBoundingClientRect(); return { left: r.left, top: r.top, width: r.width, height: r.height } })()`)
        const p1 = { x: box.left + box.width * 0.3, y: box.top + box.height * 0.6 }
        const want1 = await expectedAt(p1)
        mark = host.output().length
        await tapAt(p1)
        await sleep(120)
        if ((await pointsSent()) !== 0) throw new Error('a single tap must wait out the double-tap window before clicking')
        await until('window.__screen.pointAnswers.length === 1', 'the PC to answer the tap')
        const [sent1] = await evaluate('window.__screen.points')
        const [answer1] = await evaluate('window.__screen.pointAnswers')
        if (sent1.action !== 'click' || !(sent1.frame > 0) || sent1.live !== undefined) throw new Error(`a tap on a still picture is a click naming that picture: ${JSON.stringify(sent1)}`)
        if (Math.abs(sent1.x - want1.x) > 0.002 || Math.abs(sent1.y - want1.y) > 0.002) throw new Error(`the click should be the spot tapped: sent ${JSON.stringify(sent1)}, tapped ${JSON.stringify(want1)}`)
        if (answer1.type !== 'screen.pointed') throw new Error(`the PC should have clicked: ${JSON.stringify(answer1)}`)
        await host.waitFor((o) => clicked(mark) || o.length < 0, 'the PC to move the pointer and click', 5000)
        if (!(await evaluate("document.querySelector('.screen-tap') !== null"))) throw new Error('a tap should show a brief ripple')
        if (await evaluate("document.querySelector('.screen-click, .screen-point-mark, .screen-interact') !== null")) throw new Error('no Click button, lasting ring or mode switch any more')
        await screenshot('14n-screen-preview-tap-to-click.png')

        // A double tap double-clicks at the first tap's spot: one screen.point 'double' (no single click before it), two
        // clicks at one place on the PC, the picture's zoom untouched.
        await until('window.__screen.answered === window.__screen.asked', 'the picture after the click')
        await sleep(300)
        mark = host.output().length
        const before = await transform()
        const p2 = { x: box.left + box.width * 0.6, y: box.top + box.height * 0.4 }
        const want2 = await expectedAt(p2)
        await tapAt(p2)
        await sleep(90)
        await tapAt({ x: p2.x + 6, y: p2.y + 4 })
        await until('window.__screen.pointAnswers.length === 2', 'the PC to answer the double tap')
        const sent2 = (await evaluate('window.__screen.points'))[1]
        if (sent2.action !== 'double') throw new Error(`a double tap is one double click: ${JSON.stringify(await evaluate('window.__screen.points'))}`)
        if (Math.abs(sent2.x - want2.x) > 0.002 || Math.abs(sent2.y - want2.y) > 0.002) throw new Error(`the double click should be where the first tap was: sent ${JSON.stringify(sent2)}, tapped ${JSON.stringify(want2)}`)
        if ((await evaluate('window.__screen.pointAnswers'))[1].type !== 'screen.pointed') throw new Error('the PC should have double-clicked')
        await host.waitFor(() => doubleClicked(mark), 'the PC to double-click', 5000)
        await sleep(500)
        if (lefts(mark) !== 2 || (await pointsSent()) !== 2) throw new Error(`a double tap must press exactly twice, with no single click before it (${lefts(mark)} presses, ${await pointsSent()} points)`)
        if (!(await evaluate("document.querySelector('.screen-tap[data-double]') !== null"))) throw new Error('a double tap should show the double ripple')
        if ((await transform()) !== before) throw new Error('a double tap that double-clicks must not zoom the picture')

        // Two taps too far apart in time are two clicks (each after its own wait), never a double click from the phone.
        mark = host.output().length
        await tapAt(p2)
        await sleep(450)
        await tapAt(p2)
        await until('window.__screen.pointAnswers.length === 4', 'two separate taps answered')
        if ((await evaluate('window.__screen.points')).slice(2).some((p) => p.action !== 'click')) throw new Error('two slow taps are two clicks')
        // (Windows itself may join them into a double click, as it would two mouse clicks 0.45 s apart.)
        await until('window.__screen.answered === window.__screen.asked', 'the pictures after the clicks')
        await sleep(300)

        // A pinch out to zoom in, then a pan: the picture moves, nothing reaches the PC.
        mark = host.output().length
        const m = await centerOf(viewport)
        await touch('touchStart', [[m.x - 20, m.y], [m.x + 20, m.y]])
        for (let i = 1; i <= 6; i++) await touch('touchMove', [[m.x - 20 - i * 15, m.y], [m.x + 20 + i * 15, m.y]])
        await touch('touchEnd', [])
        await until(zoomed, 'zoomed by the pinch')
        await touch('touchStart', [[m.x - 20, m.y], [m.x + 20, m.y]])
        for (let i = 1; i <= 5; i++) await touch('touchMove', [[m.x - 20 - i * 12, m.y], [m.x + 20 + i * 12, m.y]])
        await touch('touchEnd', [])
        await touch('touchStart', [[m.x, m.y]])
        for (let i = 1; i <= 6; i++) await touch('touchMove', [[m.x - i * 10, m.y - i * 4]])
        await touch('touchEnd', [])
        await sleep(700)
        if ((await pointsSent()) !== 4) throw new Error('a pinch or a pan must never click')
        if (dryRunInput.test(host.output().slice(mark)) || /pointer placed/.test(host.output().slice(mark))) throw new Error('picture gestures must not reach the PC')

        // Zoomed in, a tap clicks exactly the spot under the finger.
        const zoomedScale = Number(/scale\(([0-9.]+)\)/.exec(await transform())[1])
        if (zoomedScale < 2) throw new Error(`the picture should be zoomed in by now, got ${zoomedScale}`)
        const p3 = { x: box.left + box.width * 0.7, y: box.top + box.height * 0.3 }
        const want3 = await expectedAt(p3)
        await tapAt(p3)
        await until('window.__screen.pointAnswers.length === 5', 'the zoomed tap answered')
        const sent3 = (await evaluate('window.__screen.points'))[4]
        if (Math.abs(sent3.x - want3.x) > 0.001 || Math.abs(sent3.y - want3.y) > 0.001) throw new Error(`zoomed ${zoomedScale.toFixed(1)}×, the click should be the spot tapped: sent ${JSON.stringify(sent3)}, tapped ${JSON.stringify(want3)}`)

        // A long press moves the pointer there without clicking (hover).
        mark = host.output().length
        await touch('touchStart', [[p3.x, p3.y]])
        await sleep(750)
        await touch('touchEnd', [])
        await until('window.__screen.pointAnswers.length === 6', 'the long press answered')
        const sent4 = (await evaluate('window.__screen.points'))[5]
        if (sent4.action !== 'move') throw new Error(`a long press only moves the pointer: ${JSON.stringify(sent4)}`)
        await host.waitFor((o) => o.slice(mark).includes('pointer placed'), 'the pointer placed by the long press', 5000)
        await sleep(400)
        if (pressed(mark)) throw new Error('a long press must not click')
        if ((await pointsSent()) !== 6) throw new Error('a long press must not also count as a tap')

        // A tap that turns into a pan, and a touch cancelled by the browser: neither clicks.
        mark = host.output().length
        await touch('touchStart', [[p3.x, p3.y]])
        for (let i = 1; i <= 3; i++) await touch('touchMove', [[p3.x + i * 8, p3.y]])
        await touch('touchEnd', [])
        await touch('touchStart', [[p3.x, p3.y]])
        await touch('touchCancel', [])
        await sleep(800)
        if ((await pointsSent()) !== 6 || pressed(mark)) throw new Error('a tap that moved, or a cancelled touch, must not click')

        // The empty band beside a whole picture: nothing sent, and the footer says why.
        await press("document.querySelector('.screen-touchpad-toggle')")
        await sleep(300)
        for (let i = 0; i < 4 && (await evaluate(zoomed)); i++) await pinchIn()
        await until(`!(${zoomed})`, 'the whole picture, with bands above and below it')
        const band = await evaluate(`(() => { const v = ${viewport}.getBoundingClientRect(); const i = ${image}.getBoundingClientRect(); return { x: v.left + v.width / 2, y: (v.top + i.top) / 2, gap: i.top - v.top } })()`)
        if (band.gap < 20) throw new Error(`without the touchpad the whole picture should leave a band above it (${band.gap} px)`)
        await sleep(400)
        await tapAt(band)
        await until(`${footerText}.startsWith('Tap on the picture itself')`, 'the footer to say the tap missed the picture')
        if ((await pointsSent()) !== 6) throw new Error('a tap beside the picture must not click')
        await press("document.querySelector('.screen-touchpad-toggle')")
        await sleep(300)

        // Still pictures: one older than a click allows (3 s) is replaced, not clicked; then the fresh one clicks.
        await press(pace('still'))
        await until(`!(${autoOn})`, 'Still pictures')
        await sleep(400)
        const answered = await answers()
        await until(`window.__screen.answered === window.__screen.asked`, 'the last picture in')
        await sleep(3300)
        const askedBefore = (await evaluate('window.__screen')).asked
        await tapAt(await centerOf(viewport))
        await until(`${footerText}.startsWith('That picture is too old')`, 'the footer to say the picture is too old')
        if ((await pointsSent()) !== 6) throw new Error('a picture older than 3 s must never be clicked on')
        await until(`window.__screen.asked > ${askedBefore} && window.__screen.answered === window.__screen.asked`, 'a fresh picture after the stale tap')
        await sleep(400)
        mark = host.output().length
        await tapAt(await centerOf(viewport))
        await until(`window.__screen.pointAnswers.length === ${answered + 1}`, 'the click on the fresh picture')
        if ((await evaluate('window.__screen.pointAnswers')).at(-1).type !== 'screen.pointed') throw new Error('the fresh picture should be clicked on')
        await host.waitFor((o) => clicked(mark) || o.length < 0, 'the click on the fresh picture', 5000)
        // Without Auto Refresh, a fresh picture follows each click, so the owner sees what it did.
        await until(`window.__screen.answered === window.__screen.asked && window.__screen.asked > ${askedBefore + 1}`, 'a picture after the click')

        // View only: plainly marked, and taps do nothing on the PC (zoom and pan still work).
        await press("document.querySelector('.screen-view-only')")
        await until("document.querySelector('.screen-view-only').getAttribute('aria-pressed') === 'true' && document.querySelector('.screen-mode-badge')?.textContent === 'View only'", 'View only on and marked')
        const sentBefore = await pointsSent()
        mark = host.output().length
        await tapAt(await centerOf(viewport))
        await sleep(700)
        if ((await pointsSent()) !== sentBefore || pressed(mark)) throw new Error('in View only a tap must do nothing on the PC')
        // In View only a double tap zooms (and back out), as before, and still sends nothing.
        {
          const c = await centerOf(viewport)
          await tapAt(c)
          await sleep(80)
          await tapAt(c)
          await until(zoomed, 'View only: a double tap zooms in')
          await sleep(400)
          await tapAt(c)
          await sleep(80)
          await tapAt(c)
          await until(`!(${zoomed})`, 'View only: a double tap zooms back out')
          await sleep(500)
          if ((await pointsSent()) !== sentBefore || pressed(mark)) throw new Error('in View only a double tap must only zoom')
        }
        if ((await evaluate("JSON.parse(localStorage.getItem('companion.settings.v1')).screenViewOnly")) !== true) throw new Error('View only should be kept in the phone\'s settings')

        // Turned (and narrow): the header, the pace and the touchpad toggle fit; nothing scrolls sideways.
        for (const [width, height, angle] of [[844, 390, 90], [375, 667, 0]]) {
          await cdp('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 2, mobile: true, screenOrientation: { type: angle ? 'landscapePrimary' : 'portraitPrimary', angle } })
          await sleep(400)
          const fits = await evaluate(`(() => {
            const inside = (s) => { const r = document.querySelector(s).getBoundingClientRect(); return r.left >= 0 && r.right <= innerWidth + 0.5 && r.top >= 0 && r.bottom <= innerHeight + 0.5 && r.width > 0 }
            return { rate: inside('.screen-rate'), viewOnly: inside('.screen-view-only'), refresh: inside('.screen-refresh'), share: inside('.screen-share'), scrolls: document.documentElement.scrollWidth > innerWidth, box: document.querySelector('.screen-viewport').getBoundingClientRect().height }
          })()`)
          if (!fits.rate || !fits.viewOnly || !fits.refresh || !fits.share || fits.scrolls || fits.box < 120) throw new Error(`the preview at ${width} × ${height} should fit: ${JSON.stringify(fits)}`)
          await screenshot(`14o-screen-preview-${width}x${height}.png`)
        }
        await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 2, mobile: true, screenOrientation: { type: 'portraitPrimary', angle: 0 } })
        await sleep(400)
        await press("document.querySelector('.screen-view-only')")
        await until("document.querySelector('.screen-view-only').getAttribute('aria-pressed') === 'false' && document.querySelector('.screen-mode-badge') === null", 'taps click again')
        if ((await evaluate('window.__screen.overlaps')) !== 0) throw new Error('captures overlapped')
        await press(pace(1))
        await until(autoOn, 'Auto Refresh on again')
        pass(`direct clicks: a single tap clicked exactly where tapped (within 0.2 %, also zoomed ${zoomedScale.toFixed(1)}×) after the double-tap window, with a brief ripple and no Click button; a double tap double-clicked once at the first tap's spot (two presses, no single click before it, zoom untouched); two slow taps were two clicks; a long press only moved the pointer; pinch, pan, a tap that moved and a cancelled touch never reached the PC; in View only a double tap zoomed in and out and sent nothing; a tap beside the picture, a picture older than 3 s and View only clicked nothing; a fresh picture followed a click without Auto Refresh; the controls fit turned and at 375 px`)
      }

      // The app going to the background stops it at once.
      await evaluate("Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'hidden' }); document.dispatchEvent(new Event('visibilitychange'))")
      await until(`!(${autoOn})`, 'Auto Refresh to stop in the background')
      const paused = await evaluate(source)
      await sleep(2200)
      if ((await evaluate(source)) !== paused) throw new Error('no picture may be asked for after the app went to the background')
      await until(`${footerText}.includes('stopped while Companion was in the background')`, 'the footer to say why Auto Refresh stopped', 8000)
      const pausedText = await evaluate(footerText)
      if (!pausedText.includes('stopped while Companion was in the background')) throw new Error(`the footer should say why Auto Refresh stopped: ${pausedText}`)
      // Back in front: the app reconnects, the preview opens again with one fresh picture, and Auto Refresh stays off.
      await evaluate("delete document.visibilityState; document.dispatchEvent(new Event('visibilitychange'))")
      await until(`${statusText}.startsWith('Connected') && ${source} !== ${JSON.stringify(paused)} && ${image}.complete`, 'a fresh picture after coming back')
      await sleep(2200)
      if (await evaluate(autoOn)) throw new Error('Auto Refresh must stay off until the owner turns it on again')
      pass('Auto Refresh stopped at once (and said so) when the app went to the background, and stayed off on return (one fresh picture)')

      // The second display (2560 × 1440): asked for by the owner, so at its native size; Auto Refresh's light pictures
      // are scaled to 1920; Save/Share during Auto Refresh first gets a full one, then shares it at native size.
      {
        await press("[...document.querySelectorAll('.screen-displays button')].find((b) => b.textContent.startsWith('2'))")
        await until(`${image}?.complete && ${image}.naturalWidth === 2560`, 'display 2 at its native 2560 × 1440')
        if (await evaluate(zoomed)) throw new Error('another display should be shown whole')
        await screenshot('14e-screen-preview-display-2.png')
        await press(pace(1))
        await until(`${image}?.complete && ${image}.naturalWidth === 1920`, 'a light Auto Refresh picture of display 2 (1920 × 1080)')
        if (await evaluate("document.querySelector('.screen-share').dataset.ready !== undefined")) throw new Error('an older full picture must not be offered for sharing once newer light ones show')
        const shared = await evaluate('window.__shared.length')
        await press("document.querySelector('.screen-share')")
        await until("document.querySelector('.screen-share').dataset.ready === 'true'", 'a full-quality screenshot made ready for sharing', 10000)
        if ((await evaluate('window.__shared.length')) !== shared) throw new Error('getting a screenshot ready must not open the share sheet by itself')
        const ready = await evaluate(footerText)
        await press("document.querySelector('.screen-share')")
        await until(`window.__shared.length === ${shared + 1}`, 'the prepared screenshot shared')
        const file = await evaluate(`window.__shared[${shared}]`)
        if (file.width !== 2560 || file.height !== 1440 || !file.name.endsWith('(display 2).jpg')) throw new Error(`the prepared screenshot should be display 2 at its native size: ${JSON.stringify(file)}`)
        await press(pace('still'))
        await until(`!(${autoOn})`, 'Auto Refresh off')
        pass(`display 2 shows at its native 2560 × 1440 when asked for and at 1920 × 1080 under Auto Refresh; Share during Auto Refresh got a full one ready ("${ready}"), then shared it at 2560 × 1440`)
      }

      // Live video (M2.2): H.264 from the dry run's real encoder over the session's own socket, decoded by WebCodecs and
      // drawn on a canvas; never more than a few frames ahead of the page; a tap on a live frame clicks there; the
      // touchpad keeps working; quality and display changes restart it; Save/Share still gives a full screenshot;
      // Still stops it. Display 2 is chosen (left of and above the main one: negative desktop coordinates).
      {
        const canvas = "document.querySelector('.screen-preview .screen-live')"
        const decodes = await evaluate(`(async () => typeof VideoDecoder === 'function' && (await VideoDecoder.isConfigSupported({ codec: 'avc1.42c01f' })).supported)()`)
        if (!decodes) throw new Error('this Chrome should decode H.264 with WebCodecs (the iPhone does from iOS 16.4)')
        const counts = () => evaluate('({ ...window.__screen })')
        // The iPad case (owner, 2026-11-22: 720p stuck on "Starting Live…"): a decoder that hands a frame over only when
        // the next one arrives, and a still desktop (the dry run's display 2), whose only frame is the key frame. The
        // PC's settle frame (or the page's flush) must still bring the picture.
        await evaluate('window.__holdOneFrame = true')
        const start = await counts()
        await press(pace('live'))
        try {
          await until(`${canvas}?.style.visibility === 'visible' && document.querySelector('.screen-live-badge') !== null`, 'the first live frame drawn on a still desktop with a decoder that holds a frame', 15000)
        } catch (error) {
          throw new Error(`${error.message} The footer says: ${await evaluate(footerText)}`)
        }
        if ((await evaluate(`[${canvas}.width, ${canvas}.height].join('x')`)) !== '1280x720') throw new Error(`display 2 (2560 × 1440) at 720p should be 1280 × 720, got ${await evaluate(`[${canvas}.width, ${canvas}.height].join('x')`)}`)
        // The canvas shows the pattern, not black: the still square (blue on display 2) in the middle.
        const bright = await evaluate(`(() => { const c = ${canvas}.getContext('2d'); const d = c.getImageData(0, 360, 1280, 1).data; let best = 0; for (let i = 0; i < d.length; i += 4) best = Math.max(best, d[i + 2]); return best })()`)
        if (bright < 180) throw new Error(`the live picture should show the test pattern's square, brightest blue ${bright}`)
        await sleep(1500)
        const stillFrames = (await counts()).liveFrames - start.liveFrames
        if (stillFrames > 4) throw new Error(`a still desktop should send its key frame and one settle frame, not ${stillFrames} frames`)
        // Display 1 changes all the time: frames keep coming at a real rate (the holding decoder only one frame behind).
        await press("[...document.querySelectorAll('.screen-displays button')].find((b) => b.textContent.startsWith('1'))")
        await sleep(1000)
        // Frames keep coming at a real rate, each acknowledged after it was decoded; never more than 3 ahead.
        await sleep(500)
        const a = await counts()
        await sleep(3000)
        const b = await counts()
        const fps = (b.acks - a.acks) / 3
        if (fps < 12) throw new Error(`Live should show well over 12 frames a second here, got ${fps.toFixed(1)}`)
        if (b.maxAhead > 3) throw new Error(`the PC sent more than 3 frames ahead of the page: ${b.maxAhead}`)
        try {
          await until(`/^Live · [0-9]+ fps · 1280 × 720/.test(${footerText})`, 'the footer to say Live and its rate', 8000)
        } catch (error) {
          throw new Error(`${error.message} The footer says: ${await evaluate(footerText)}`)
        }
        const liveFooter = await evaluate(footerText)
        if (!/^Live · \d+ fps · 1280 × 720/.test(liveFooter)) throw new Error(`the footer should say Live and its rate: ${liveFooter}`)
        await screenshot('14p-screen-preview-live.png')

        // Quality over time (owner's iPad, 2026-11-22: sharp at first, blocky after a few seconds). The dry run's display 1
        // switches its whole layout every 5 s, as switching windows does; afterwards the moving square keeps repainting
        // its band of the grid while the top band is left alone. Once a coarse encoder would code those repaints at its
        // worst quantizer: the band's grid lines would blur against the top's. Measured on the canvas, as decoded.
        const sharpness = `(() => {
          const c = ${canvas}.getContext('2d'); const W = ${canvas}.width
          const band = c.getImageData(0, 330, W, 60).data, top = c.getImageData(0, 90, W, 60).data
          const square = []
          for (let x = 0; x < W; x++) for (let y = 0; y < 60; y += 6) { const i = (y * W + x) * 4; if (band[i + 1] > 190 && band[i] < 120) { square.push(x); break } }
          const near = (x) => square.some((s) => Math.abs(s - x) < 140)
          const edges = (d) => { let sum = 0, n = 0; for (let y = 0; y < 60; y++) for (let x = 1; x < W; x++) { if (near(x)) continue; const i = (y * W + x) * 4, j = i - 4; sum += Math.abs((d[i] * 0.3 + d[i + 1] * 0.59 + d[i + 2] * 0.11) - (d[j] * 0.3 + d[j + 1] * 0.59 + d[j + 2] * 0.11)); n++ } return sum / Math.max(1, n) }
          return { band: edges(band), top: edges(top) }
        })()`
        const ratios = []
        const samples = []
        for (let i = 0; i < 8; i++) {
          await sleep(1000)
          const s = await evaluate(sharpness)
          ratios.push(s.band / Math.max(0.01, s.top))
          samples.push(`${s.band.toFixed(1)}/${s.top.toFixed(1)}`)
        }
        await screenshot('14q-screen-preview-live-after-8s.png')
        const worst = Math.min(...ratios)
        if (worst < 0.8) throw new Error(`the picture lost sharpness over time where it was repainted: band/top edge ratios ${ratios.map((r) => r.toFixed(2)).join(', ')}`)

        // A tap on the live picture clicks there (naming the live frame).
        const box = await evaluate(`(() => { const r = ${canvas}.getBoundingClientRect(); return { left: r.left, top: r.top, width: r.width, height: r.height } })()`)
        const at = { x: box.left + box.width * 0.25, y: box.top + box.height * 0.5 }
        const answered = (await evaluate('window.__screen.pointAnswers')).length
        let mark = host.output().length
        await touch('touchStart', [[at.x, at.y]])
        await touch('touchEnd', [])
        await until(`window.__screen.pointAnswers.length === ${answered + 1}`, 'the live tap answered')
        const sent = (await evaluate('window.__screen.points')).at(-1)
        const answer = (await evaluate('window.__screen.pointAnswers')).at(-1)
        if (!(sent.live > 0) || sent.frame !== undefined || sent.action !== 'click') throw new Error(`a tap on Live names the live frame and clicks: ${JSON.stringify(sent)}`)
        if (Math.abs(sent.x - 0.25) > 0.002 || Math.abs(sent.y - 0.5) > 0.002) throw new Error(`the live click should be the spot tapped: ${JSON.stringify(sent)}`)
        if (answer.type !== 'screen.pointed') throw new Error(`the PC should have clicked on the live frame: ${JSON.stringify(answer)}`)
        await host.waitFor((o) => /pointer placed[\s\S]*left down[\s\S]*left up/.test(o.slice(mark)), 'the live click on the PC', 5000)

        // A double tap on the moving picture: one double click on the live frame shown at the second tap.
        await sleep(400)
        mark = host.output().length
        await touch('touchStart', [[at.x, at.y]])
        await touch('touchEnd', [])
        await sleep(90)
        await touch('touchStart', [[at.x, at.y]])
        await touch('touchEnd', [])
        await until(`window.__screen.pointAnswers.length === ${answered + 2}`, 'the live double tap answered')
        const sentDouble = (await evaluate('window.__screen.points')).at(-1)
        if (!(sentDouble.live > 0) || sentDouble.action !== 'double') throw new Error(`a double tap on Live is one double click: ${JSON.stringify(sentDouble)}`)
        if ((await evaluate('window.__screen.pointAnswers')).at(-1).type !== 'screen.pointed') throw new Error('the PC should have double-clicked on the live frame')
        await host.waitFor((o) => /pointer placed[\s\S]*left down[\s\S]*left up[\s\S]*left down[\s\S]*left up/.test(o.slice(mark)), 'the live double click on the PC', 5000)

        // The touchpad moves the pointer while Live streams.
        mark = host.output().length
        const p = await centerOf(pad)
        await touch('touchStart', [[p.x, p.y]])
        for (let i = 1; i <= 20; i++) {
          await touch('touchMove', [[p.x + i * 4, p.y + i * 2]])
          await sleep(30)
        }
        await touch('touchEnd', [])
        await host.waitFor((o) => /\[dry-run\] [1-9]\d* move\(s\)/.test(o.slice(mark)), 'pointer motion during Live', 5000)

        // 1080p: restarts at the larger size; then back to 720p.
        await press("document.querySelector('.screen-quality')")
        await until(`${canvas}?.width === 1920 && ${canvas}.height === 1080 && ${footerText}.includes('1920 × 1080')`, 'Live at 1080p (1920 × 1080)', 15000)
        await press("document.querySelector('.screen-quality')")
        await until(`${canvas}?.width === 1280`, 'back to 720p', 15000)

        // Save/Share during Live: a full screenshot made for it, then shared at native size.
        const shared = await evaluate('window.__shared.length')
        await press("document.querySelector('.screen-share')")
        await until("document.querySelector('.screen-share').dataset.ready === 'true'", 'a full-quality screenshot ready during Live', 10000)
        await press("document.querySelector('.screen-share')")
        try {
          await until(`window.__shared.length === ${shared + 1}`, 'the screenshot shared during Live')
        } catch (error) {
          throw new Error(`${error.message} ${JSON.stringify(await evaluate("({ footer: document.querySelector('.screen-footer').textContent, ready: document.querySelector('.screen-share').dataset.ready, disabled: document.querySelector('.screen-share').disabled, shared: window.__shared.length, mode: window.__shareMode, downloads: window.__downloads.length })"))}`)
        }
        const file = await evaluate(`window.__shared[${shared}]`)
        if (file.width !== 1920 || file.height !== 1080) throw new Error(`Save/Share during Live should give the full picture: ${JSON.stringify(file)}`)
        if (await evaluate(`${canvas}?.style.visibility !== 'visible'`)) throw new Error('Live should keep showing while a screenshot is made')

        // Still: Live stops (nothing more arrives), the canvas goes, a fresh still picture shows.
        await press(pace('still'))
        await until(`${canvas} === null && ${image}?.complete`, 'Live off and a fresh picture shown', 10000)
        await sleep(500)
        const afterStop = (await counts()).liveFrames
        await sleep(800)
        if ((await counts()).liveFrames !== afterStop) throw new Error('no live frame may arrive after Live stopped')
        if ((await counts()).overlaps !== 0) throw new Error(`still captures overlapped: ${JSON.stringify(await evaluate('({ log: window.__screen.overlapLog, trace: window.__trace })'))}`)
        await evaluate('window.__holdOneFrame = false')
        pass(`Live: on a still desktop with a decoder that holds a frame (the iPad case) the picture still showed (${stillFrames} frames: key and settle); H.264 decoded with WebCodecs and drawn (${fps.toFixed(1)} frames a second in headless Chrome, never more than ${b.maxAhead} ahead of the page), footer "${liveFooter}"; sharpness held for 8 s across layout switches (worst band/top ratio ${worst.toFixed(2)}; edges ${samples.join(' ')}); a tap clicked on the live frame at the spot and a double tap double-clicked; the touchpad moved the pointer meanwhile; 1080p restarted it; Save/Share gave a full 1920 × 1080 screenshot during Live; Still stopped it at once`)
      }

      // The layout, with and without the display selector and the touchpad, upright, turned and with less height.
      const phone = { width: 390, height: 844 }
      const sizes = [
        { name: 'upright', width: 390, height: 844, orientation: { type: 'portraitPrimary', angle: 0 } },
        { name: 'turned', width: 844, height: 390, orientation: { type: 'landscapePrimary', angle: 90 } },
        { name: 'shorter', width: 390, height: 560, orientation: { type: 'portraitPrimary', angle: 0 } },
        { name: 'narrow', width: 375, height: 667, orientation: { type: 'portraitPrimary', angle: 0 } },
      ]
      const resize = ({ width, height, orientation }) =>
        cdp('Emulation.setDeviceMetricsOverride', { width, height, deviceScaleFactor: 2, mobile: true, screenOrientation: orientation })
      const checkLayout = async (displays, size, withPad) => {
        await resize(size)
        await sleep(300) // The box's ResizeObserver refits the picture.
        const l = await evaluate(`(() => {
          const rect = (s) => { const r = document.querySelector(s)?.getBoundingClientRect(); return r ? { top: r.top, bottom: r.bottom, left: r.left, right: r.right, width: r.width, height: r.height } : null }
          const box = document.querySelector('.screen-viewport')
          const v = box.getBoundingClientRect()
          const img = document.querySelector('.screen-preview .screen-image')
          const i = img.getBoundingClientRect()
          return {
            innerHeight, header: rect('.screen-header').bottom, selector: rect('.screen-displays'), footer: rect('.screen-footer'), pad: rect('.screen-pad'),
            box: { top: v.top, bottom: v.bottom, left: v.left, right: v.right, width: box.clientWidth, height: box.clientHeight },
            image: { width: i.width, height: i.height, left: i.left - v.left - box.clientLeft, top: i.top - v.top - box.clientTop, ratio: img.naturalWidth / img.naturalHeight },
          }
        })()`)
        const fail = (why) => { throw new Error(`Screen Preview, ${displays}, ${withPad ? 'with' : 'without'} the touchpad, ${size.name} (${size.width} × ${size.height}): ${why}: ${JSON.stringify(l)}`) }
        if ((l.selector !== null) !== (displays === 'two displays')) fail('the display selector should show only with two displays')
        if ((l.pad !== null) !== withPad) fail('the touchpad should show only when it is on')
        const above = l.selector ? l.selector.bottom : l.header
        const last = l.pad ? Math.max(l.box.bottom, l.pad.bottom) : l.box.bottom
        if (l.box.top < above - 0.5) fail('the picture box overlaps what is above it')
        if (l.box.height < 150) fail('the picture box is too small to show anything')
        if (l.footer.height > 40) fail('the footer is one line, not a stretched area')
        if (l.footer.top < last - 0.5 || l.footer.bottom > l.innerHeight + 0.5) fail('the footer belongs under the picture and the touchpad, on screen')
        if (!withPad && l.box.height < 0.6 * (l.footer.top - above)) fail('without the touchpad the picture box should take the space between the header and the footer')
        if (withPad && size.width < size.height) {
          if (l.pad.top < l.box.bottom - 0.5) fail('upright, the touchpad belongs under the picture')
          if (l.pad.height < 139.5) fail('the touchpad should be at least 140 px tall')
          if (l.pad.height >= 140.5 && Math.abs(l.box.width / l.box.height - l.image.ratio) > 0.03) fail('with room to spare, the picture box should have the picture\'s shape (no empty bands)')
        }
        if (withPad && size.width > size.height) {
          if (l.pad.left < l.box.right - 0.5) fail('turned, the touchpad belongs beside the picture')
          if (l.pad.width < 159.5) fail('the touchpad should be at least 160 px wide')
        }
        if (Math.abs(l.image.width / l.image.height - l.image.ratio) > 0.01) fail('the picture lost its aspect ratio')
        if (l.image.width > l.box.width + 1 || l.image.height > l.box.height + 1) fail('the picture should fit the box')
        if (Math.min(l.box.width - l.image.width, l.box.height - l.image.height) > 1.5) fail('the picture should fill the box in one direction')
        if (Math.abs(2 * l.image.left + l.image.width - l.box.width) > 2 || Math.abs(2 * l.image.top + l.image.height - l.box.height) > 2) fail('the picture should be centered')
        return `${l.box.width}×${l.box.height}${l.pad ? ` + pad ${Math.round(l.pad.width)}×${Math.round(l.pad.height)}` : ''}`
      }
      const togglePad = async (on) => {
        if ((await evaluate("document.querySelector('.screen-touchpad-toggle').getAttribute('aria-pressed')")) !== String(on)) await press("document.querySelector('.screen-touchpad-toggle')")
        await until(`(${pad} !== null) === ${on}`, `the touchpad ${on ? 'shown' : 'hidden'}`)
      }
      const layouts = async (displays, shots) => {
        const results = []
        for (const withPad of [true, false]) {
          await togglePad(withPad)
          for (const size of sizes) {
            results.push(`${withPad ? 'pad' : 'no pad'} ${size.name} ${await checkLayout(displays, size, withPad)}`)
            if (shots[`${withPad}-${size.name}`]) await screenshot(shots[`${withPad}-${size.name}`])
          }
        }
        await togglePad(true)
        await resize({ ...phone, orientation: sizes[0].orientation })
        return results
      }
      const two = await layouts('two displays', { 'true-turned': '14h-screen-preview-touchpad-turned.png' })
      pass(`two displays: ${two.join('; ')}: the picture fitted and centered, the touchpad under it upright and beside it turned, the footer under both`)

      // One display (no selector), as on the owner's PC: the real one-display layout, from the PC's own answer.
      await press("document.querySelector('.screen-close')")
      await until("document.querySelector('.screen-preview') === null", 'the preview closed')
      await evaluate('window.__oneDisplay = true')
      await press("document.querySelector('.status-bar .screen-button')")
      await until(`${image}?.complete && ${image}.naturalWidth === 1920 && document.querySelector('.screen-displays') === null`, 'the one-display preview with its picture')
      const one = await layouts('one display', {
        'true-upright': '14f-screen-preview-one-display-upright.png',
        'false-upright': '14g-screen-preview-one-display-no-touchpad.png',
        'false-turned': '14i-screen-preview-one-display-turned-no-touchpad.png',
        'true-narrow': '14j-screen-preview-narrow-375.png',
      })
      await evaluate('window.__oneDisplay = false')
      pass(`one display (no selector): ${one.join('; ')}`)

      // Close: the main touchpad is back, and the PC no longer shows the phone as viewing.
      const closeMark = host.output().length
      await tap("document.querySelector('.screen-close')")
      await until("document.querySelector('.screen-preview') === null && document.querySelector('.touchpad') !== null", 'the touchpad back')
      await host.waitFor((o) => o.slice(closeMark).includes('stopped viewing this PC\'s screen.'), 'the PC to say the phone stopped viewing')
      if (await evaluate("[...document.querySelectorAll('img')].some((i) => i.src.startsWith('blob:'))")) throw new Error('closing must let go of the picture')
      pass('Close returns to the touchpad, lets go of the picture, and the PC stops showing the phone as viewing')
    }
    await cdp('Page.removeScriptToEvaluateOnNewDocument', { identifier: screenScripts })
  }

  step('Keyboard mode')
  // Chrome has no iPhone keyboard, so on the pages that ask for it (?fakeviewport, ?lab=layout) a
  // stand-in for visualViewport plays back the geometry the owner's iPhone reported in S2 and S2b:
  // 365-392 px visible after Safari scrolls 300-330 px, the emoji keyboard's 305 px, landscape's 69 px.
  // Everything else (layout, focus, touches, typing, recording, saving) is the real code.
  const { identifier: fakeViewport } = await cdp('Page.addScriptToEvaluateOnNewDocument', {
    source: `(() => {
      const query = new URLSearchParams(location.search)
      if (!query.has('fakeviewport') && query.get('lab') !== 'layout') return
      // The window's own size until the check sets one: read late, once the phone metrics apply.
      const state = {}
      const read = { width: () => state.width ?? innerWidth, height: () => state.height ?? innerHeight, offsetTop: () => state.offsetTop ?? 0 }
      const fake = new EventTarget()
      for (const key of ['width', 'height', 'offsetTop']) Object.defineProperty(fake, key, { get: read[key] })
      Object.defineProperty(fake, 'pageTop', { get: read.offsetTop })
      for (const key of ['offsetLeft', 'pageLeft']) Object.defineProperty(fake, key, { get: () => 0 })
      Object.defineProperty(fake, 'scale', { get: () => 1 })
      Object.defineProperty(window, 'visualViewport', { configurable: true, get: () => fake })
      window.__viewport = (next) => { Object.assign(state, next); fake.dispatchEvent(new Event('resize')); fake.dispatchEvent(new Event('scroll')) }
    })()`,
  })
  await cdp('Page.navigate', { url: `${host.baseUrl}/?fakeviewport` })
  await until("document.querySelector('.keyboard-toggle') !== null", 'the Keyboard button in the status bar')
  await until(`${statusText}.startsWith('Connected')`, 'the page connected')
  const kbCenter = (expression) => evaluate(`(() => { const r = (${expression}).getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
  const kbTap = async (expression) => {
    const { x, y } = await kbCenter(expression)
    await touch('touchStart', [[x, y]])
    await touch('touchEnd', [])
  }
  const composeLine = "document.querySelector('.compose-field')"
  const emptyLine = `${composeLine}.value === String.fromCharCode(0x200b)`
  const palette = "document.querySelector('.keyboard-more')"
  const paletteTab = (label) => `[...document.querySelectorAll('.keyboard-more-tab')].find((b) => b.textContent.trim() === ${JSON.stringify(label)})`
  const paletteKey = (label) => `[...document.querySelectorAll('.keyboard-more .more-key, .keyboard-more .modifier-key')].find((b) => b.textContent.trim() === ${JSON.stringify(label)})`
  const rectOf = (expression) => evaluate(`(() => { const r = (${expression}).getBoundingClientRect(); return { top: Math.round(r.top), bottom: Math.round(r.bottom), left: Math.round(r.left), right: Math.round(r.right), height: Math.round(r.height) } })()`)
  const paletteLayout = async () => ({ area: await rectOf("document.querySelector('.pad-area')"), palette: await rectOf(palette), pad: await rectOf("document.querySelector('.touchpad')"), row: await rectOf("document.querySelector('.keyboard-panel .compose-row')") })
  // The stack is evenly spaced: palette to touchpad, touchpad to the text row.
  const evenlySpaced = (l) => l.pad.top - l.palette.bottom === l.row.top - l.pad.bottom && l.pad.top > l.palette.bottom && l.pad.bottom === l.area.bottom
  const shortcuts = () => count('shortcut(s)')
  const kbMark = host.output().length
  const kbOutput = () => host.output().slice(kbMark)
  const count = (text) => kbOutput().split(text).length - 1

  await kbTap("document.querySelector('.keyboard-toggle')")
  await until(inKeyboardMode, 'keyboard mode above the dock')
  if (!secure) {
    if (!(await evaluate(`${composeLine}.readOnly && document.querySelector('.compose-placeholder')?.textContent.includes('HTTPS')`))) throw new Error('over HTTP the text field must be read-only and say typing needs HTTPS')
    if (await evaluate("document.querySelector('.key-strip') !== null")) throw new Error('keyboard mode must not show a permanent key row')
    await kbTap("document.querySelector('.compose-more')")
    await until(`${palette} !== null`, 'the palette')
    if (!(await evaluate(`${paletteTab('Keys')} && (${paletteTab('Keys')}.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, cancelable: true })), true)`))) throw new Error('no Keys tab')
    if (!(await evaluate(`${paletteKey('Esc')}.disabled && ${paletteKey('Ctrl')}.disabled`))) throw new Error('over HTTP the palette keys and modifiers must be disabled')
    await kbTap("document.querySelector('.keyboard-more-close')")
    await kbTap("document.querySelector('.compose-done')")
    await until(outOfKeyboardMode, 'back to the full touchpad, with the dock')
    if (kbOutput().includes('[dry-run] keyboard')) throw new Error('keyboard input reached the host over HTTP')
    pass('over HTTP, keyboard mode opens but types nothing: the field is read-only and says typing needs HTTPS; Done returns to the touchpad')
  } else {
    await until(`document.activeElement === ${composeLine}`, 'the Keyboard button to give the text field the focus (on the iPhone, that opens the keyboard)')
    if (await evaluate(`${composeLine}.hasAttribute('autocorrect') || ${composeLine}.hasAttribute('spellcheck') || ${composeLine}.getAttribute('autocapitalize') !== 'off'`)) {
      throw new Error("the text field must leave autocorrect to the iPhone's settings and turn auto-capitalization off")
    }
    if (await evaluate("document.documentElement.dataset.typing !== undefined")) throw new Error('the layout must wait for the keyboard, not only the focus')
    // The owner's iPhone in S2b: 392 px visible after Safari scrolled 303 px.
    await evaluate('window.__viewport({ height: 392, offsetTop: 303 })')
    await until("document.documentElement.dataset.typing === 'true' && Math.round(document.querySelector('.touchpad').getBoundingClientRect().height) === 330", 'a 330 px touchpad above the keyboard')
    await screenshot('15-keyboard-typing.png')
    if (await evaluate("document.querySelector('.key-strip') !== null")) throw new Error('keyboard mode must not show a permanent key row')
    pass('the Keyboard button opens keyboard mode with the field focused; one row (field, …, Done) and no key row, so the touchpad gets 330 px of the 392 above the keyboard')

    await until("document.querySelector('.compose-placeholder')?.textContent === 'Type for the PC'", 'the empty line to show its hint')
    await cdp('Input.insertText', { text: 'Hello שלום 👋' })
    await host.waitFor(() => kbOutput().includes('[dry-run] keyboard: 0 backspace(s), 13 character(s)'), 'the typed text on the PC')
    await until("document.querySelector('.compose-placeholder') === null", 'the hint to go away while the line has text')
    await cdp('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8 })
    await cdp('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8 })
    await host.waitFor(() => kbOutput().includes('[dry-run] keyboard: 1 backspace(s), 0 character(s)'), 'one Backspace for the whole emoji')
    pass('typing goes to the PC as Unicode (Hebrew and emoji), and one Backspace removes a whole emoji')

    // The palette (…): at the top of the touchpad's area, as tall as its page; the touchpad keeps the rest and works.
    await kbTap("document.querySelector('.compose-more')")
    await until(`${palette} !== null && document.querySelector('.pad-area').dataset.palette === 'open'`, 'the palette at the top of the touchpad area')
    let layout = await paletteLayout()
    if (layout.palette.top !== layout.area.top || layout.palette.left !== layout.pad.left || layout.palette.right !== layout.pad.right) {
      throw new Error(`the palette must sit at the top, exactly as wide as the touchpad (no strip of pad around it): ${JSON.stringify(layout)}`)
    }
    if (!evenlySpaced(layout) || layout.pad.height < 64) {
      throw new Error(`the touchpad must take the rest of the area below the palette, evenly spaced: ${JSON.stringify(layout)}`)
    }
    // The text row spans exactly the touchpad's width, its three controls on one line (the dot sits inside the field).
    const rowParts = await evaluate(`['.compose-field', '.compose-more', '.compose-done'].map((s) => { const r = document.querySelector('.keyboard-panel ' + s).getBoundingClientRect(); return { left: Math.round(r.left), right: Math.round(r.right), top: Math.round(r.top), height: Math.round(r.height) } })`)
    const dot = await rectOf("document.querySelector('.keyboard-panel .status-dot')")
    if (rowParts[0].left !== layout.pad.left || rowParts[2].right !== layout.pad.right || rowParts.some((p) => p.top !== rowParts[0].top || p.height !== 44)) {
      throw new Error(`the field, … and Done must span the touchpad's width on one 44 px line: ${JSON.stringify({ rowParts, pad: layout.pad })}`)
    }
    if (dot.left <= rowParts[0].left || dot.right >= rowParts[0].right || Math.abs((dot.top + dot.bottom) / 2 - (rowParts[0].top + 22)) > 1) {
      throw new Error(`the connection dot must sit inside the field, vertically centered: ${JSON.stringify({ dot, field: rowParts[0] })}`)
    }
    if (!(await evaluate(`document.activeElement === ${composeLine}`))) throw new Error('opening the palette must keep the field focused')
    await screenshot('16-keyboard-palette.png')
    await colorScheme('dark')
    await screenshot('16b-keyboard-palette-dark.png')
    await colorScheme('light')
    const shortcutsLayout = layout
    pass(`the palette opens at the top of the touchpad area, as wide as the pad and ${layout.palette.height} px tall for Shortcuts; the touchpad keeps the ${layout.pad.height} px below it`)

    // The rest of the pad is a touchpad: move, then tap, with the palette open.
    await sleep(2100) // The dry run prints motion every 2 s: start in a quiet window.
    let mark = host.output().length
    const padCenter = await center('.touchpad')
    await touch('touchStart', [[padCenter.x, padCenter.y]])
    for (let i = 1; i <= 8; i++) await touch('touchMove', [[padCenter.x + i * 6, padCenter.y + i * 2]])
    await touch('touchEnd', [])
    await host.waitFor(() => /\[dry-run\] [1-9]\d* move\(s\)/.test(host.output().slice(mark)), 'pointer motion from the touchpad below the palette', 5000)
    const upsBefore = count('[dry-run] left up')
    await kbTap("document.querySelector('.touchpad')")
    await host.waitFor(() => count('[dry-run] left up') === upsBefore + 1, 'a click from the touchpad below the palette')
    if (await evaluate(`${palette} === null`)) throw new Error('using the touchpad must not close the palette')

    // A palette button is a palette button: it runs its shortcut and sends no pointer input.
    await sleep(2100)
    mark = host.output().length
    const before = shortcuts()
    await kbTap(`[...document.querySelectorAll('.keyboard-more button')].find((b) => b.textContent.trim() === 'Select all')`)
    await host.waitFor(() => shortcuts() === before + 1, 'Select all on the PC')
    await sleep(2300)
    if (/\[dry-run\] (left|right|middle) |\[dry-run\] [1-9]\d* move\(s\)|[1-9]\d* scroll\(s\)/.test(host.output().slice(mark))) throw new Error('a palette button sent pointer input to the PC')
    pass('with the palette open, the touchpad below it moves the pointer and clicks; palette buttons run their shortcut and send no pointer input')

    // Keys: Esc, Tab and the arrows first, the modifiers above them; the palette's height follows the page.
    await kbTap(paletteTab('Keys'))
    await until(`${paletteKey('Esc')} !== undefined && ${paletteKey('Ctrl')} !== undefined`, 'the Keys page with Esc and the modifiers')
    layout = await paletteLayout()
    if (layout.palette.height === shortcutsLayout.palette.height) throw new Error('the palette should be as tall as the open page')
    if (!evenlySpaced(layout)) throw new Error(`the touchpad must follow the palette's new height: ${JSON.stringify(layout)}`)
    // Four equal modifier buttons across the row, and no hint until one is armed.
    const modifierWidths = await evaluate("[...document.querySelectorAll('.keyboard-more .modifier-key')].map((b) => Math.round(b.getBoundingClientRect().width))")
    const modifierRow = await rectOf("document.querySelector('.keyboard-more .modifier-row')")
    if (modifierWidths.length !== 4 || new Set(modifierWidths).size !== 1 || modifierWidths[0] * 4 + 18 < modifierRow.right - modifierRow.left - 1) {
      throw new Error(`Ctrl, Alt, Shift and Win must share the row evenly: ${JSON.stringify({ modifierWidths, modifierRow })}`)
    }
    if (await evaluate("getComputedStyle(document.querySelector('.modifier-hint')).display !== 'none'")) throw new Error('no hint while nothing is armed')
    await screenshot('16c-keyboard-palette-keys.png')
    for (const label of ['Esc', 'Tab', '←', '↑', '↓', '→']) {
      const n = shortcuts()
      await kbTap(paletteKey(label))
      await host.waitFor(() => shortcuts() === n + 1, `${label} on the PC`)
    }
    if (!(await evaluate(`document.activeElement === ${composeLine} && ${emptyLine}`))) throw new Error('a palette key must keep the field focused and start the line over')

    // A modifier for the next key: outlined, said in words, used once (with a typed letter), then off.
    await kbTap(paletteKey('Ctrl'))
    await until(`${paletteKey('Ctrl')}.getAttribute('aria-pressed') === 'true' && document.querySelector('.modifier-hint').textContent === 'Ctrl + next key'`, 'Ctrl armed for the next key')
    await screenshot('16e-keyboard-palette-armed.png')
    let n = shortcuts()
    await cdp('Input.insertText', { text: 'c' })
    await host.waitFor(() => shortcuts() === n + 1, 'Ctrl+C as a shortcut')
    if (!(await evaluate(emptyLine))) throw new Error('the letter typed with Ctrl armed must not become text')
    await until(`${paletteKey('Ctrl')}.getAttribute('aria-pressed') === 'false' && getComputedStyle(document.querySelector('.modifier-hint')).display === 'none'`, 'Ctrl to end after one key, and its hint to go')
    // Win armed alone says where Start is; Start itself is one tap in Shortcuts, and it ends the armed Win.
    await kbTap(paletteKey('Win'))
    await until("document.querySelector('.modifier-hint').textContent.includes('Start')", 'the hint that Start is in Shortcuts')
    await kbTap(paletteTab('Shortcuts'))
    n = count('[dry-run] keyboard: 1 shortcut(s), 0 key press(es)')
    await kbTap(`[...document.querySelectorAll('.keyboard-more button')].find((b) => b.textContent.trim() === 'Start')`)
    await host.waitFor(() => count('[dry-run] keyboard: 1 shortcut(s), 0 key press(es)') === n + 1, 'Start: Win pressed and released alone')
    await kbTap(paletteTab('Keys'))
    await until(`${paletteKey('Win')}.getAttribute('aria-pressed') === 'false'`, 'Win disarmed by the shortcut')
    pass('Esc, Tab and the arrows are in the palette and keep the field focused; Ctrl for the next key makes "c" Ctrl+C once; Start is one tap and ends an armed Win')

    // F1–F12 and Media still work, and the touchpad keeps working after each page change.
    await kbTap(paletteTab('F1–F12'))
    n = shortcuts()
    await kbTap(paletteKey('F5'))
    await host.waitFor(() => shortcuts() === n + 1, 'F5 on the PC')
    await kbTap(paletteTab('Media'))
    await until(`${paletteKey('Ctrl')} === undefined && [...document.querySelectorAll('.keyboard-more .more-key')].some((b) => b.textContent.includes('Play'))`, 'the Media page, without modifiers')
    layout = await paletteLayout()
    if (!evenlySpaced(layout)) throw new Error(`the touchpad must follow the Media page: ${JSON.stringify(layout)}`)
    await sleep(2100)
    mark = host.output().length
    const mediaPad = await center('.touchpad')
    await touch('touchStart', [[mediaPad.x, mediaPad.y]])
    for (let i = 1; i <= 8; i++) await touch('touchMove', [[mediaPad.x - i * 6, mediaPad.y]])
    await touch('touchEnd', [])
    await host.waitFor(() => /\[dry-run\] [1-9]\d* move\(s\)/.test(host.output().slice(mark)), 'pointer motion after changing pages', 5000)
    pass('F1–F12 and Media work from the palette, and the touchpad keeps moving the pointer after every page change')

    // Close: the touchpad gets the whole area back, the field keeps the focus, nothing stays armed.
    await kbTap(paletteTab('Keys'))
    await kbTap(paletteKey('Alt'))
    await kbTap("document.querySelector('.keyboard-more-close')")
    await until(`${palette} === null && document.querySelector('.pad-area').dataset.palette === undefined`, 'the palette to close')
    if (Math.round(await evaluate("document.querySelector('.touchpad').getBoundingClientRect().height")) !== 330) throw new Error('the touchpad must take the whole area again')
    if (!(await evaluate(`document.activeElement === ${composeLine}`))) throw new Error('the palette must keep the field focused')
    await kbTap("document.querySelector('.compose-more')")
    await kbTap(paletteTab('Keys'))
    if (await evaluate(`${paletteKey('Alt')}.getAttribute('aria-pressed') === 'true'`)) throw new Error('closing the palette must disarm the modifiers')
    await kbTap("document.querySelector('.keyboard-more-close')")
    pass('closing the palette gives the touchpad its whole area back, keeps the field focused, and disarms the modifiers')

    // A short screen (landscape, keyboard closed): the touchpad keeps its minimum, and a long page scrolls inside the palette.
    await cdp('Emulation.setDeviceMetricsOverride', { width: 844, height: 390, deviceScaleFactor: 2, mobile: true })
    await evaluate('window.__viewport({ height: undefined, offsetTop: 0 })')
    await until('document.documentElement.dataset.typing === undefined', 'the full layout in landscape')
    await kbTap("document.querySelector('.compose-more')")
    await kbTap(paletteTab('Shortcuts'))
    layout = await paletteLayout()
    const scrolls = await evaluate("(() => { const g = document.querySelector('.keyboard-more-grid'); return g.scrollHeight > g.clientHeight + 1 })()")
    if (layout.pad.height < 64 || !evenlySpaced(layout) || layout.palette.top !== layout.area.top) throw new Error(`in landscape the touchpad must keep its minimum below the palette: ${JSON.stringify(layout)}`)
    await screenshot('16d-keyboard-palette-landscape.png')
    await kbTap("document.querySelector('.keyboard-more-close')")
    await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 2, mobile: true })
    await evaluate('window.__viewport({ height: 392, offsetTop: 303 })')
    await until("document.documentElement.dataset.typing === 'true' && Math.round(document.querySelector('.touchpad').getBoundingClientRect().height) === 330", 'the typing layout again in portrait')
    pass(`in landscape (${layout.area.height} px for pad and palette) the touchpad keeps ${layout.pad.height} px and the palette ${scrolls ? 'scrolls its page inside' : 'fits its page'}`)

    await cdp('Input.insertText', { text: 'ok' })
    await cdp('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13, text: '\r' })
    await cdp('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13 })
    await host.waitFor(() => kbOutput().includes('[dry-run] keyboard: 0 backspace(s), 1 character(s)'), 'Return as Enter on the PC')
    await until(emptyLine, 'the line to start over after Return')
    await cdp('Input.insertText', { text: 'teh' })
    // What closed the iPhone keyboard in S2b is the mouse emulation after a tap: the pad cancels it.
    await evaluate(`(() => {
      window.__padDefaults = []
      for (const type of ['touchend', 'mousedown']) document.addEventListener(type, (e) => { if (e.target.closest?.('.touchpad')) window.__padDefaults.push(type + ':' + e.defaultPrevented) })
    })()`)
    const kbPad = await center('.touchpad')
    await touch('touchStart', [[kbPad.x, kbPad.y]])
    await touch('touchEnd', [])
    await host.waitFor(() => kbOutput().includes('[dry-run] left up'), 'the touchpad click')
    if (!(await evaluate(`document.activeElement === ${composeLine} && ${emptyLine}`))) throw new Error('a touchpad tap must keep the field focused (in Chrome) and start the line over')
    const padDefaults = await evaluate('window.__padDefaults')
    if (!padDefaults.includes('touchend:true') || padDefaults.some((entry) => entry.endsWith(':false'))) throw new Error(`the pad must cancel the tap's mouse emulation, saw ${JSON.stringify(padDefaults)}`)
    pass('Return is Enter on the PC; a touchpad click starts the line over (a late correction can never delete where the click went) and cancels the mouse emulation that closed the iPhone keyboard in S2b')

    // If a tap still closes the keyboard on the iPhone: keyboard mode stays, and one tap on the field reopens it.
    await evaluate(`${composeLine}.blur()`)
    await evaluate('window.__viewport({ height: undefined, offsetTop: 0 })')
    await until(`document.documentElement.dataset.typing === undefined && ${inKeyboardMode} && getComputedStyle(document.querySelector('.dock')).display !== 'none'`, 'keyboard mode to stay, unpinned and with the dock, when the keyboard closes')
    if (!(await evaluate(`${emptyLine} && !${composeLine}.readOnly && document.querySelector('.compose-placeholder')?.textContent === 'Type for the PC'`))) {
      throw new Error('the line must start over when the keyboard closes, ready to type again, with its hint')
    }
    await screenshot('17-keyboard-reopen.png')
    await colorScheme('dark')
    await screenshot('17b-keyboard-reopen-dark.png')
    await colorScheme('light')
    await kbTap(composeLine)
    await until(`document.activeElement === ${composeLine}`, 'one tap on the field to focus it again')
    await evaluate('window.__viewport({ height: 392, offsetTop: 303 })')
    await until("document.documentElement.dataset.typing === 'true' && Math.round(document.querySelector('.touchpad').getBoundingClientRect().height) === 330", 'the compact touchpad again')
    pass('when the keyboard closes, keyboard mode stays with the full-height touchpad and the field; one tap on the field brings the keyboard back')

    // iOS can hide the keyboard without a blur (back from the background): the full layout and the
    // status bar must come back, or nothing but Done is reachable.
    const statusShown = "getComputedStyle(document.querySelector('.status-bar')).display !== 'none'"
    await evaluate('window.__viewport({ height: undefined, offsetTop: 0 })')
    await until(`document.documentElement.dataset.typing === undefined && document.activeElement === ${composeLine} && ${statusShown}`, 'the full layout and the status bar while the field keeps the focus')
    await evaluate('window.__viewport({ height: 392, offsetTop: 303 })')
    await until("document.documentElement.dataset.typing === 'true'", 'the typing layout once the keyboard is back')
    // A hidden page gives up the focus, so it never comes back focused without a keyboard.
    await evaluate("(() => { Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'hidden' }); document.dispatchEvent(new Event('visibilitychange')) })()")
    await until(`document.activeElement !== ${composeLine} && document.documentElement.dataset.typing === undefined && ${statusShown}`, 'the field to give up the focus when the page is hidden')
    await evaluate("(() => { delete document.visibilityState; document.dispatchEvent(new Event('visibilitychange')) })()")
    await until(`${statusText}.startsWith('Connected')`, 'the page to reconnect when visible again')
    await kbTap(composeLine)
    await until(`document.activeElement === ${composeLine} && document.documentElement.dataset.typing === 'true'`, 'one tap to type again')
    pass('if iOS hides the keyboard without a blur, the full layout and the status bar come back; a hidden page gives up the focus, and one tap types again')

    await kbTap("document.querySelector('.compose-done')")
    await until(`${outOfKeyboardMode} && document.documentElement.dataset.typing === undefined`, 'back to the full touchpad, with the dock')
    if (await evaluate("document.querySelector('.keyboard-notice') !== null")) throw new Error('nothing should have been refused')
    if (/Hello|שלום|teh/.test(host.output())) throw new Error('typed text appeared in the host output')
    await screenshot('18-keyboard-done.png')
    pass('Done returns to the full touchpad and the mouse buttons; no notice, and no typed text in the host output')
  }

  step('Keyboard lab (S2, development only: ?lab)')
  await cdp('Page.navigate', { url: `${host.baseUrl}/?lab` })
  await until("document.querySelector('.lab-panel') !== null && document.querySelector('.touchpad') !== null", 'the keyboard lab below the touchpad')
  await until(`${statusText}.startsWith('Connected')`, 'the lab page connected')
  if (await evaluate("document.querySelector('.transfer-toggle') !== null")) throw new Error('the lab page should not offer the Transfer panel')
  const labButton = (label) => `[...document.querySelectorAll('.lab-panel button')].find((b) => b.textContent.trim() === ${JSON.stringify(label)})`
  const centerOf = (expression) => evaluate(`(() => { const r = (${expression}).getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
  const tapAt = async ({ x, y }) => {
    await touch('touchStart', [[x, y]])
    await touch('touchEnd', [])
  }
  const labField = "document.querySelector('.lab-field')"

  await tapAt(await centerOf(labButton('Start')))
  await until(`${labButton('Stop')} !== undefined`, 'recording to start')
  await evaluate(`${labField}.focus()`)
  await cdp('Input.insertText', { text: 'The quick' })
  await cdp('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8 })
  await cdp('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8 })
  await until(`${labField}.value === 'The quic'`, 'typing and Backspace in the lab field')
  // A synthetic paste carrying text: the lab cancels it and never records its content.
  await evaluate(`(() => { const data = new DataTransfer(); data.setData('text/plain', 'CANARY-paste'); ${labField}.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true })) })()`)
  await tapAt(await centerOf(labButton('Esc')))
  if (!(await evaluate(`document.activeElement === ${labField}`))) throw new Error('a lab test button took the focus from the field')
  await tapAt(await center('.touchpad'))
  await until("document.querySelector('.lab-log')?.textContent.includes('pad')", 'the pad touch in the live log')
  await tapAt(await centerOf(labButton('Stop')))
  await until("document.querySelector('.lab-findings') !== null", 'the findings after Stop')
  await sleep(300)
  if (await evaluate(`${labButton('Stop')} !== undefined`)) throw new Error('the tap on Stop started a new recording')
  const findings = await evaluate("document.querySelector('.lab-findings').textContent")
  if (!findings.includes('input events') || !findings.includes('Touchpad touched 1 time')) throw new Error(`unexpected findings: ${findings}`)
  await screenshot('11-keyboard-lab.png')
  pass('records only its own field (typing, Backspace, a blocked paste, a test button that keeps the focus, a pad touch); Stop by tap does not restart')

  if (secure) {
    await evaluate(`${labButton('Save on PC')}.scrollIntoView({ block: 'center' })`)
    await tapAt(await centerOf(labButton('Save on PC')))
    let saveStatus = ''
    await poll(
      async () => (saveStatus = await evaluate("document.querySelector('.lab-result .transfer-status')?.textContent ?? '(no status)'")) === 'Saved on the PC.',
      'the recording saved on the PC',
      8000,
      () => ` The panel says: ${saveStatus}`,
    )
    const files = readdirSync(host.labDir)
    if (files.length !== 1 || !/^s2-english-\d{8}-\d{6}-\d+\.json$/.test(files[0])) throw new Error(`unexpected lab files: ${files.join(', ')}`)
    const saved = JSON.parse(readFileSync(join(host.labDir, files[0]), 'utf8'))
    const has = (test) => saved.events.some(test)
    if (saved.kind !== 'companion-keyboard-lab' || saved.scenario !== 'english' || saved.final.value !== 'The quic') throw new Error('the saved recording is not the one made')
    if (!has((e) => e.type === 'input' && e.inputType === 'insertText') || !has((e) => e.type === 'pad') || !has((e) => e.type === 'strip')) throw new Error('events missing from the saved recording')
    if (!has((e) => e.type === 'paste' && e.prevented === true) || JSON.stringify(saved).includes('CANARY-paste')) throw new Error('the blocked paste was not recorded safely')
    await host.waitFor((o) => /Keyboard lab recording from .+ saved/.test(o), 'the console line for the saved recording')
    if (host.output().includes('The quic')) throw new Error('lab text appeared in the host output')
    pass(`Save on PC wrote ${files[0]} (${saved.events.length} events) to the --keyboard-lab folder; no lab text in the host output`)
  } else {
    if (!(await evaluate(`${labButton('Save on PC')}.disabled`))) throw new Error('Save on PC must be disabled over HTTP')
    await until("document.querySelector('.lab-result .transfer-hint')?.textContent.includes('HTTPS')", 'the HTTPS explanation')
    if (readdirSync(host.labDir).length !== 0) throw new Error('a recording was saved over HTTP')
    pass('over HTTP the lab records on the phone but cannot save: Save on PC needs HTTPS')
  }

  step('Layout test (S2b, development only: ?lab=layout)')
  await cdp('Page.navigate', { url: `${host.baseUrl}/?lab=layout` })
  await until("document.querySelector('.layout-lab') !== null && document.querySelector('.touchpad') !== null", 'the layout test below the touchpad')
  await until(`${statusText}.startsWith('Connected')`, 'the layout test page connected')
  if (!(await evaluate("typeof window.__viewport === 'function' && window.visualViewport.offsetTop === 0"))) throw new Error('the visualViewport stand-in is missing')
  const layoutButton = (label) => `[...document.querySelectorAll('.layout-lab button')].find((b) => b.textContent.trim() === ${JSON.stringify(label)})`
  const composeField = "document.querySelector('.compose-field')"
  const box = (selector) =>
    evaluate(`(() => { const r = document.querySelector('${selector}').getBoundingClientRect(); return { top: Math.round(r.top), bottom: Math.round(r.bottom), height: Math.round(r.height) } })()`)
  const fieldFocused = () => evaluate(`document.activeElement === ${composeField} && document.documentElement.dataset.typing === 'true'`)
  const setViewport = (next) => evaluate(`window.__viewport(${JSON.stringify(next)})`)
  const tapButton = async (expression) => {
    await evaluate(`(${expression}).scrollIntoView({ block: 'center' })`)
    await tapAt(await centerOf(expression))
  }

  const attributes = await evaluate(
    `(() => { const f = ${composeField}; return { disabled: f.disabled, autocorrect: f.hasAttribute('autocorrect'), spellcheck: f.hasAttribute('spellcheck'), autocapitalize: f.getAttribute('autocapitalize') } })()`,
  )
  if (!attributes.disabled) throw new Error('the text field should be disabled before Start')
  if (attributes.autocorrect || attributes.spellcheck || attributes.autocapitalize !== 'off') {
    throw new Error(`the text field must leave autocorrect to the iPhone's settings and turn auto-capitalization off: ${JSON.stringify(attributes)}`)
  }
  await tapButton(layoutButton('Start'))
  await until(`${layoutButton('Stop')} !== undefined && !${composeField}.disabled`, 'the layout test to start')
  await evaluate(`${composeField}.focus()`)
  await until("document.documentElement.dataset.typing === 'true'", 'the typing layout once the field has the focus')
  await cdp('Input.insertText', { text: 'hello pad' })
  if ((await evaluate("getComputedStyle(document.querySelector('.status-bar')).display")) !== 'none') throw new Error('the status bar should give way while typing')

  // The keyboard opens: 365 px stay visible, after Safari scrolls the page 330 px.
  await setViewport({ height: 365, offsetTop: 330 })
  await until(
    "(() => { const r = document.querySelector('.app').getBoundingClientRect(); return Math.round(r.top) === 330 && Math.round(r.height) === 365 })()",
    'the app pinned to the visible area',
  )
  const typingPad = await box('.touchpad')
  const typingStrip = await box('.key-strip')
  if (typingPad.height !== 253) throw new Error(`the touchpad should take the 253 px left above the keyboard, not ${typingPad.height}`)
  if (typingPad.top < 330 || typingStrip.bottom > 330 + 365) throw new Error(`the layout leaves the visible area: ${JSON.stringify({ typingPad, typingStrip })}`)
  await screenshot('12-layout-typing.png')
  pass('while typing, the app is pinned above the keyboard: the touchpad takes the 253 px that the text field and ten keys leave of 365')

  for (const label of ['Esc', 'Tab', 'Ctrl', 'Alt', '⇧', '⊞', '←', '↑', '↓', '→']) {
    await tapAt(await centerOf(layoutButton(label)))
    if (!(await fieldFocused())) throw new Error(`the ${label} key took the focus from the text field`)
  }
  const padCenter = await center('.touchpad')
  await touch('touchStart', [[padCenter.x, padCenter.y]])
  for (let i = 1; i <= 6; i++) await touch('touchMove', [[padCenter.x + i * 6, padCenter.y]])
  await touch('touchEnd', [])
  await touch('touchStart', [[padCenter.x - 30, padCenter.y], [padCenter.x + 30, padCenter.y]])
  for (let i = 1; i <= 6; i++) await touch('touchMove', [[padCenter.x - 30, padCenter.y - i * 8], [padCenter.x + 30, padCenter.y - i * 8]])
  await touch('touchEnd', [])
  if (!(await fieldFocused())) throw new Error('a touch on the touchpad took the focus from the text field')
  // The taller emoji keyboard while a finger is on the pad: nothing moves until the finger lifts.
  await touch('touchStart', [[padCenter.x, padCenter.y]])
  await setViewport({ height: 305 })
  await sleep(250)
  if ((await box('.touchpad')).height !== typingPad.height) throw new Error('the touchpad resized under a finger')
  await touch('touchEnd', [])
  await until("Math.round(document.querySelector('.touchpad').getBoundingClientRect().height) === 193", 'the touchpad to fit the taller keyboard once the finger lifts')
  pass('the ten keys and one- and two-finger touches keep the field focused (in Chrome); the pad never resizes under a finger, then fits the taller keyboard')

  // Landscape with the keyboard open: S2 saw 69 px. Only the text field stays.
  await setViewport({ height: 69, offsetTop: 0 })
  await until("document.documentElement.dataset.pad === 'hidden' && document.documentElement.dataset.strip === 'hidden'", 'only the text field in 69 px')
  const tight = await box('.compose-field')
  if (tight.height !== 44 || tight.top < 0 || tight.bottom > 69) throw new Error(`the text field should stay usable in 69 px: ${JSON.stringify(tight)}`)
  await screenshot('13-layout-landscape.png')
  await setViewport({ height: 365, offsetTop: 330 })
  await until("document.documentElement.dataset.pad === 'shown'", 'the touchpad back in portrait')

  await tapAt(await centerOf("document.querySelector('.compose-close')"))
  await until(`document.activeElement !== ${composeField} && document.documentElement.dataset.typing === undefined`, 'the keyboard closed with ⌄')
  if ((await evaluate("getComputedStyle(document.querySelector('.app')).position")) === 'fixed') throw new Error('the full layout should return when the keyboard closes')
  await setViewport({ height: 844, offsetTop: 0 })
  await tapButton(layoutButton('⌨ Open keyboard'))
  await until(`document.activeElement === ${composeField}`, '⌨ Open keyboard to give the field the focus')
  await tapAt(await centerOf("document.querySelector('.compose-close')"))
  await until(`document.activeElement !== ${composeField}`, 'the keyboard closed again')
  pass('only the text field remains in 69 px; ⌄ closes the keyboard and restores the full layout; ⌨ Open keyboard focuses the field')

  await tapButton(layoutButton('Stop'))
  await until("document.querySelector('.layout-lab .lab-findings') !== null", 'the layout findings after Stop')
  const layoutFindingsText = await evaluate("document.querySelector('.layout-lab .lab-findings').textContent")
  for (const expected of [
    '3 touch(es) while typing (1 with two fingers); the keyboard stayed open every time.',
    '10 tap(s) while typing; the keyboard stayed open every time.',
    'Every key was tapped.',
    '⌨ Open keyboard gave the field the focus.',
    '253, 193',
    '(hidden when too short)',
  ]) {
    if (!layoutFindingsText.includes(expected)) throw new Error(`the layout findings miss "${expected}": ${layoutFindingsText}`)
  }
  if (layoutFindingsText.includes('during a touch')) throw new Error(`the layout changed during a touch: ${layoutFindingsText}`)
  await evaluate("[...document.querySelectorAll('.layout-lab .lab-check')].find((l) => l.textContent.includes('comfortable to use while typing')).querySelector('input').click()")
  await screenshot('14-layout-results.png')
  pass('the findings report the touches, keys, ⌨ button and touchpad heights')

  if (secure) {
    await tapButton(layoutButton('Save on PC'))
    let layoutSaveStatus = ''
    await poll(
      async () => (layoutSaveStatus = await evaluate("document.querySelector('.layout-lab .transfer-status')?.textContent ?? '(no status)'")) === 'Saved on the PC.',
      'the layout recording saved on the PC',
      8000,
      () => ` The panel says: ${layoutSaveStatus}`,
    )
    const layoutFiles = readdirSync(host.labDir).filter((name) => name.startsWith('s2-layout-'))
    if (layoutFiles.length !== 1 || !/^s2-layout-\d{8}-\d{6}-\d+\.json$/.test(layoutFiles[0])) throw new Error(`unexpected layout files: ${layoutFiles.join(', ')}`)
    const saved = JSON.parse(readFileSync(join(host.labDir, layoutFiles[0]), 'utf8'))
    if (saved.scenario !== 'layout' || saved.field.autocorrect !== 'device' || saved.field.autocapitalize !== 'off' || saved.observations.padComfortable !== true) {
      throw new Error('the saved layout recording is not the one made')
    }
    const pads = saved.events.filter((e) => e.type === 'layout' && e.mode === 'typing').map((e) => e.pad)
    if (![253, 193, 0].every((h) => pads.includes(h))) throw new Error(`the applied touchpad heights are missing: ${pads.join(', ')}`)
    if (!saved.events.some((e) => e.type === 'pad' && e.pointers === 2)) throw new Error('the two-finger touch is missing from the recording')
    await host.waitFor((o) => o.split('Keyboard lab recording from').length - 1 >= 2, 'the console line for the layout recording')
    if (host.output().includes('hello pad')) throw new Error('typed text appeared in the host output')
    pass(`Save on PC wrote ${layoutFiles[0]} (${saved.events.length} events, applied layouts and finger counts); no typed text in the host output`)
  } else {
    if (!(await evaluate(`${layoutButton('Save on PC')}.disabled`))) throw new Error('Save on PC must be disabled over HTTP')
    if (readdirSync(host.labDir).length !== 0) throw new Error('a recording was saved over HTTP')
    pass('over HTTP the layout test runs but cannot save: Save on PC needs HTTPS')
  }
  await cdp('Page.removeScriptToEvaluateOnNewDocument', { identifier: fakeViewport })

  step('Home Screen app: opening while the PC is off (service worker, HTTPS only)')
  await cdp('Page.navigate', { url: `${host.baseUrl}/` })
  await until(`${statusText}.startsWith('Connected')`, 'the page connected')
  if (secure) {
    await until('navigator.serviceWorker.ready.then((r) => r.active?.state === "activated")', 'the service worker to activate')
    await cdp('Page.reload', {})
    await until(`navigator.serviceWorker.controller !== null && ${statusText}.startsWith('Connected')`, 'the page controlled by the service worker')
    const cached = await evaluate(`caches.open('companion-shell-v1').then(async (c) => (await c.keys()).map((r) => new URL(r.url).pathname))`)
    if (!cached.includes('/') || !cached.some((p) => p.startsWith('/assets/')) || cached.some((p) => !/^\/(assets\/.+|manifest\.webmanifest|icon\.svg|icon-\d+\.png|apple-touch-icon\.png)?$/.test(p))) {
      throw new Error(`the service worker cached unexpected entries: ${cached.join(', ')}`)
    }
    if (await evaluate("document.querySelector('meta[name=\"companion-served\"]') !== null")) throw new Error('a page served by the PC must not be marked offline')
    pass(`the service worker keeps only the app shell (${cached.length} entries: the page, its assets, the icons and the manifest)`)

    host.press('q') // The PC goes away.
    hostQuit = true
    await Promise.race([host.exited, sleep(5000)])
    await cdp('Page.reload', {})
    await until("document.querySelector('meta[name=\"companion-served\"][content=\"offline\"]') !== null", 'the cached app, marked offline')
    await until(`${overlayHeading}?.startsWith('Can’t reach')`, 'the app to say it can’t reach the PC', 30000)
    await screenshot('19-pc-unavailable.png')
    pass('with the PC off, the installed app still opens from its cache and says it can’t reach the PC (it keeps retrying)')
  } else {
    if (await evaluate("navigator.serviceWorker?.controller ?? null") !== null) throw new Error('the development transport must not get a service worker')
    pass('over HTTP no service worker is registered (development transport)')
    host.press('q') // The PC goes away while the app is open.
    hostQuit = true
    await Promise.race([host.exited, sleep(5000)])
    await until(`${overlayHeading}?.startsWith('Can’t reach')`, 'the app to say it can’t reach the PC', 30000)
  }

  step('M1.4: the PC can’t be reached: a clear card with Try again, Pair again and the checklist')
  {
    const buttons = await evaluate("[...document.querySelectorAll('.overlay button')].map((b) => b.textContent.trim())")
    if (!buttons.includes('Try again') || !buttons.includes('Pair again')) throw new Error(`the unreachable card should offer Try again and Pair again, got ${buttons.join(', ')}`)
    if (await evaluate("document.querySelector('.overlay .overlay-spinner') !== null")) throw new Error('the unreachable card must not look like an endless Connecting spinner')
    await evaluate("document.querySelector('.overlay .connection-help summary').click()")
    const help = await evaluate("document.querySelector('.overlay .connection-help').textContent")
    // DNS matters only for a public name (Trusted HTTPS); the development transport uses the PC's IP address, and
    // Local HTTPS (M1.9) a .local name the Wi-Fi itself answers, where the certificate's trust matters instead.
    if (!help.includes('same Wi-Fi') || help.includes('DNS rebinding protection') !== Boolean(tls)) throw new Error(`the checklist should cover Wi-Fi${tls ? ' and DNS' : ' (and no DNS advice without a public name)'}: ${help}`)
    if (local && !help.includes('Install it on this iPhone again')) throw new Error(`with Local HTTPS the checklist should say how to trust a new certificate: ${help}`)
    await screenshot('20-unreachable-help.png')
    await evaluate("[...document.querySelectorAll('.overlay button')].find((b) => b.textContent.trim() === 'Try again').click()")
    await until(`${overlayHeading}?.startsWith('Connecting') || ${overlayHeading}?.startsWith('Can’t reach')`, 'Try again to start over')
    await until(`${overlayHeading}?.startsWith('Can’t reach')`, 'the card to come back while the PC is still off', 30000)
    await evaluate("[...document.querySelectorAll('.overlay button')].find((b) => b.textContent.trim() === 'Pair again').click()")
    await until(`${overlayHeading} === 'Pair again'`, 'the pairing choices')
    const choices = await evaluate("[...document.querySelectorAll('.overlay button')].map((b) => b.textContent.trim())")
    if (!choices.includes('Enter code') || !choices.includes('Use the current pairing')) throw new Error(`Pair again should offer the ways to pair and the current pairing, got ${choices.join(', ')}`)
    if (!(await evaluate("localStorage.getItem('companion.device.v1') !== null"))) throw new Error('Pair again must keep the current credential until a new pairing is approved')
    await screenshot('21-pair-again.png')
    if (secure) {
      // The owner's iPhone, 2026-12-28: with the PC out of reach, Scan QR code left a blank screen until the app was reopened
      // (the scanner's code was fetched from the PC on the tap). It has to open, read a code and give an answer without the PC.
      await standInCamera(scannedQr)
      await evaluate("[...document.querySelectorAll('.overlay button')].find((b) => b.textContent.trim() === 'Scan QR code').click()")
      await sleep(1000)
      if (await evaluate("document.querySelector('#root').childElementCount === 0")) throw new Error('Scan QR code with the PC out of reach left a blank screen')
      await until("document.querySelector('.scanner video')?.videoWidth > 0", 'the camera view with the PC out of reach')
      await screenshot('22-scan-unreachable.png')
      await evaluate('window.__showCode = true')
      await until(`${overlayHeading} === 'Can’t reach your PC'`, 'the answer to a code scanned while the PC is out of reach', 30000)
      if (await evaluate("document.querySelector('.scanner') !== null || window.__cameraStopped !== true")) throw new Error('the camera should be off once the code was read')
      pass('with the PC out of reach, Scan QR code still opens the camera, reads the code and says the PC can’t be reached')
    }
    pass(`no endless spinner: Can’t reach <PC> with Try again, Pair again (the credential stays) and a checklist that covers Wi-Fi${tls ? ' and DNS' : local ? ' and the certificate’s trust' : ''}`)
  }

  console.log(`\nBrowser check passed (Chromium ${browserPath.includes('msedge') ? 'Edge' : 'Chrome'}). Screenshots: ${outDir}`)
} catch (error) {
  console.error(`\n✗ ${error.message}`)
  process.exitCode = 1
} finally {
  browser.close()
  if (!hostQuit) host.press('q')
  await Promise.race([host.exited, sleep(5000)])
  host.kill()
}
