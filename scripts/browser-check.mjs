// Drives the real web client in headless Chrome or Edge with iPhone-sized touch emulation, against a
// dry-run host on loopback (see testHost.mjs). Synthetic touches go through the actual pointer-event,
// gesture and socket code, and screenshots are saved for review. This is Chromium, not Safari: it
// checks the client logic and layout, not WebKit behavior. Set CHROME_PATH to pick a browser.
// Usage: npm run check:browser
//        npm run check:browser -- --tls-cert <fullchain.pem> --tls-key <key.pem>
//   The second form serves HTTPS/WSS with that certificate; Chrome maps its hostname to 127.0.0.1 and
//   must accept the certificate as publicly trusted.
import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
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

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))
const step = (text) => console.log(`\n▶ ${text}`)
const pass = (text) => console.log(`  ✓ ${text}`)
const outDir = mkdtempSync(join(tmpdir(), 'companion-browser-check-'))

/** Minimal Chrome DevTools Protocol client over the browser's WebSocket. */
async function launchBrowser(extraArgs = []) {
  const child = spawn(browserPath, ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${join(outDir, 'profile')}`,
    '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-gpu', ...extraArgs, 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] })
  let stderr = ''
  child.stderr.setEncoding('utf8').on('data', (d) => (stderr += d))
  const url = await poll(() => /DevTools listening on (ws:\/\/\S+)/.exec(stderr)?.[1], 'the browser to start', 20000)
  const socket = new WebSocket(url)
  await new Promise((resolve) => socket.addEventListener('open', resolve, { once: true }))
  const pending = new Map()
  let nextId = 0
  let sessionId
  socket.addEventListener('message', (event) => {
    const message = JSON.parse(event.data)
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
  return { send, close: () => child.kill() }
}

step('Building web client and host')
buildAll()
const host = await startDryRunHost({ tls })
const browser = await launchBrowser(tls ? [`--host-resolver-rules=MAP ${host.hostName} 127.0.0.1`] : [])
const cdp = browser.send

/** Evaluates in the page; `gesture` makes it count as a user tap (clipboard APIs need one). */
const evaluate = async (expression, { gesture = false } = {}) => {
  const { result, exceptionDetails } = await cdp('Runtime.evaluate', { expression, returnByValue: true, awaitPromise: true, userGesture: gesture })
  if (exceptionDetails) throw new Error(`page error: ${exceptionDetails.exception?.description ?? exceptionDetails.text}`)
  return result.value
}
const until = (expression, what) => poll(() => evaluate(expression), what)
const statusText = "document.querySelector('.status-text')?.textContent ?? ''"
const center = (selector) =>
  evaluate(`(() => { const r = document.querySelector('${selector}').getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
const touch = (type, points) => cdp('Input.dispatchTouchEvent', { type, touchPoints: points.map(([x, y], id) => ({ x, y, id })) })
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
  await cdp('Runtime.enable')
  await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 2, mobile: true })
  await cdp('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 })
  await cdp('Emulation.setUserAgentOverride', { userAgent: IPHONE_UA })
  await colorScheme('light')

  step('Unpaired phone')
  await cdp('Page.navigate', { url: `${host.baseUrl}/` })
  await until("document.querySelector('.overlay h1')?.textContent === 'Pair this phone'", 'the pairing prompt')
  await screenshot('1-unpaired.png')
  pass('asks to scan the QR code')

  step('Pairing from the QR URL, approved in the host console')
  await cdp('Page.navigate', { url: 'about:blank' })
  await cdp('Page.navigate', { url: `${host.baseUrl}/#pair=${host.token}` })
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
  pass('connected; credential stored and latency shown')

  const transport = await evaluate(
    "({ protocol: location.protocol, secure: isSecureContext, badge: document.querySelector('.dev-badge')?.textContent })",
  )
  if (tls) {
    // A page on https: can only reach the host over wss: (ws: would be blocked as mixed content).
    if (transport.protocol !== 'https:' || !transport.secure || transport.badge !== 'HTTPS') {
      throw new Error(`expected a secure HTTPS page with the HTTPS badge, got ${JSON.stringify(transport)}`)
    }
    pass(`served over HTTPS as ${host.hostName} with a certificate Chrome trusts; socket over wss; badge shows HTTPS`)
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

  step('Reload reconnects with the stored credential')
  await cdp('Page.navigate', { url: `${host.baseUrl}/` })
  await until(`${statusText}.startsWith('Connected')`, 'automatic reconnection')
  await evaluate("document.querySelector('[aria-label=\"Settings\"]').click()")
  await sleep(300)
  await screenshot('6-settings.png')
  pass('reconnected without pairing again')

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
  await evaluate("document.querySelector('[aria-label=\"Transfer text\"]').click()")
  await until("document.querySelector('.transfer-sheet') !== null && document.querySelector('.touchpad') !== null", 'the transfer panel beside the touchpad')

  if (!tls) {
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

    await clickInSheet('Paste in PC app')
    await done('Pasted in the PC app')
    await host.waitFor((o) => o.includes('[dry-run] paste (Ctrl+V)'), 'Ctrl+V on the PC')
    await clickInSheet('Type it')
    await done('Typed on the PC.')
    await host.waitFor((o) => o.includes('[dry-run] typed '), 'typing on the PC')
    await screenshot('8-transfer-to-pc.png')
    pass('Paste in PC app presses Ctrl+V; Type it types; each is its own explicit button')

    await clickInSheet('From PC')
    await clickInSheet('Get PC clipboard')
    await until(`document.querySelector('.transfer-text')?.textContent === ${JSON.stringify(canary)}`, 'the PC clipboard text on the phone')
    if ((await evaluate("document.querySelector('.transfer-text').innerHTML")).includes('<b>')) throw new Error('received text was rendered as HTML')
    await clickInSheet('Copy', { gesture: true })
    await done('Copied. You can paste it anywhere')
    const copied = await evaluate('window.__phoneClipboard')
    if (copied !== canary) throw new Error(`the phone clipboard holds ${JSON.stringify(copied)}`)
    await screenshot('9-transfer-from-pc.png')
    await colorScheme('dark')
    await screenshot('10-transfer-from-pc-dark.png')
    await colorScheme('light')
    pass('Get PC clipboard shows the exact text as plain text (no HTML); Copy puts it on the phone clipboard')

    const url = 'https://example.com/path?q=1&x=%D7%90'
    await clickInSheet('To PC')
    await clickInSheet('Clear')
    await evaluate("document.querySelector('.transfer-input').focus()")
    await cdp('Input.insertText', { text: url })
    await clickInSheet('Copy to PC')
    await done('Copied to the PC clipboard.')
    await clickInSheet('From PC')
    await clickInSheet('Get PC clipboard')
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

  console.log(`\nBrowser check passed (Chromium ${browserPath.includes('msedge') ? 'Edge' : 'Chrome'}). Screenshots: ${outDir}`)
} catch (error) {
  console.error(`\n✗ ${error.message}`)
  process.exitCode = 1
} finally {
  browser.close()
  host.press('q')
  await Promise.race([host.exited, sleep(5000)])
  host.kill()
}
