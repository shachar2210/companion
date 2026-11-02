// Drives the real web client in headless Chrome or Edge with iPhone-sized touch emulation, against a
// dry-run host on loopback (see testHost.mjs). Synthetic touches go through the actual pointer-event,
// gesture and socket code, and screenshots are saved for review. This is Chromium, not Safari: it
// checks the client logic and layout, not WebKit behavior. Set CHROME_PATH to pick a browser.
// Usage: npm run check:browser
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

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))
const step = (text) => console.log(`\n▶ ${text}`)
const pass = (text) => console.log(`  ✓ ${text}`)
const outDir = mkdtempSync(join(tmpdir(), 'companion-browser-check-'))

/** Minimal Chrome DevTools Protocol client over the browser's WebSocket. */
async function launchBrowser() {
  const child = spawn(browserPath, ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${join(outDir, 'profile')}`,
    '--no-first-run', '--no-default-browser-check', '--disable-extensions', '--disable-gpu', 'about:blank'], { stdio: ['ignore', 'ignore', 'pipe'] })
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
const host = await startDryRunHost()
const browser = await launchBrowser()
const cdp = browser.send

const evaluate = async (expression) => (await cdp('Runtime.evaluate', { expression, returnByValue: true })).result.value
const until = (expression, what) => poll(() => evaluate(expression), what)
const statusText = "document.querySelector('.status-text')?.textContent ?? ''"
const center = (selector) =>
  evaluate(`(() => { const r = document.querySelector('${selector}').getBoundingClientRect(); return { x: r.x + r.width / 2, y: r.y + r.height / 2 } })()`)
const touch = (type, points) => cdp('Input.dispatchTouchEvent', { type, touchPoints: points.map(([x, y], id) => ({ x, y, id })) })
const colorScheme = (value) => cdp('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value }] })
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
  await cdp('Runtime.enable')
  await cdp('Emulation.setDeviceMetricsOverride', { width: 390, height: 844, deviceScaleFactor: 2, mobile: true })
  await cdp('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 5 })
  await cdp('Emulation.setUserAgentOverride', { userAgent: IPHONE_UA })
  await colorScheme('light')

  step('Unpaired phone')
  await cdp('Page.navigate', { url: `http://127.0.0.1:${host.port}/` })
  await until("document.querySelector('.overlay h1')?.textContent === 'Pair this phone'", 'the pairing prompt')
  await screenshot('1-unpaired.png')
  pass('asks to scan the QR code')

  step('Pairing from the QR URL, approved in the host console')
  await cdp('Page.navigate', { url: 'about:blank' })
  await cdp('Page.navigate', { url: `http://127.0.0.1:${host.port}/#pair=${host.token}` })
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
  await host.waitFor(() => host.count('[dry-run] left down') === 1 && host.count('[dry-run] left up') === 1, 'a left click')
  pass('tap = left click')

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

  before = [downs(), ups()]
  const movesBeforeDrag = host.count('move(s)')
  await tap(pad.x, pad.y)
  await sleep(80)
  await touch('touchStart', [[pad.x, pad.y]])
  for (let i = 1; i <= 10; i++) {
    await touch('touchMove', [[pad.x + i * 8, pad.y]])
    await sleep(16)
  }
  await host.waitFor(() => downs() === before[0] + 1 && ups() === before[1], 'the drag to press the button')
  await touch('touchEnd', [])
  await host.waitFor(() => ups() === before[1] + 1 && host.count('move(s)') > movesBeforeDrag, 'the drag to release the button')
  pass('tap, then touch and move = drag (one press, motion, release on lift)')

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
  await cdp('Page.navigate', { url: `http://127.0.0.1:${host.port}/` })
  await until(`${statusText}.startsWith('Connected')`, 'automatic reconnection')
  await evaluate("document.querySelector('.icon-button').click()")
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
