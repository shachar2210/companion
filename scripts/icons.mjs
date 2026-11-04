// Renders the Home Screen icons (M1.3) from one SVG with headless Chrome or Edge, so they can be
// reproduced: node scripts/icons.mjs. iOS needs PNGs (apple-touch-icon) and masks them itself, so these
// are full-bleed squares with the glyph inside the maskable safe zone (the middle 80 %).
import { spawn } from 'node:child_process'
import { existsSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { root } from './dotnet.mjs'

const SVG = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
  <rect width="64" height="64" fill="#3d6df2"/>
  <g transform="translate(32 32) scale(0.8) translate(-32 -32)" fill="none" stroke="#fff" stroke-width="4" stroke-linejoin="round">
    <rect x="14" y="10" width="36" height="44" rx="7"/>
    <path d="M14 40h36M32 40v14"/>
  </g>
</svg>`

const OUTPUTS = [
  ['apple-touch-icon.png', 180],
  ['icon-192.png', 192],
  ['icon-512.png', 512],
]

const browserPath = [
  process.env.CHROME_PATH,
  'C:/Program Files/Google/Chrome/Application/chrome.exe',
  'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',
  '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
  '/usr/bin/google-chrome',
].find((path) => path && existsSync(path))
if (!browserPath) {
  console.error('No Chrome or Edge found; set CHROME_PATH.')
  process.exit(1)
}

const profile = mkdtempSync(join(tmpdir(), 'companion-icons-'))
const child = spawn(browserPath, ['--headless=new', '--remote-debugging-port=0', `--user-data-dir=${profile}`, '--no-first-run', '--disable-gpu', 'about:blank'], {
  stdio: ['ignore', 'ignore', 'pipe'],
})
let stderr = ''
child.stderr.setEncoding('utf8').on('data', (d) => (stderr += d))
const started = Date.now()
let url
while (!(url = /DevTools listening on (ws:\/\/\S+)/.exec(stderr)?.[1])) {
  if (Date.now() - started > 20000) throw new Error('the browser did not start')
  await new Promise((resolve) => setTimeout(resolve, 100))
}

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
  if (message.error) call.reject(new Error(message.error.message))
  else call.resolve(message.result)
})
const send = (method, params = {}, session = sessionId) => {
  const id = ++nextId
  socket.send(JSON.stringify({ id, method, params, ...(session ? { sessionId: session } : {}) }))
  return new Promise((resolve, reject) => pending.set(id, { resolve, reject }))
}

try {
  const { targetId } = await send('Target.createTarget', { url: 'about:blank' }, null)
  sessionId = (await send('Target.attachToTarget', { targetId, flatten: true }, null)).sessionId
  for (const [name, size] of OUTPUTS) {
    await send('Emulation.setDeviceMetricsOverride', { width: size, height: size, deviceScaleFactor: 1, mobile: false })
    const html = `<!doctype html><html><body style="margin:0"><img src="data:image/svg+xml;base64,${Buffer.from(SVG).toString('base64')}" width="${size}" height="${size}" style="display:block"></body></html>`
    await send('Page.navigate', { url: `data:text/html;base64,${Buffer.from(html).toString('base64')}` })
    await new Promise((resolve) => setTimeout(resolve, 300))
    const { data } = await send('Page.captureScreenshot', { format: 'png', clip: { x: 0, y: 0, width: size, height: size, scale: 1 } })
    writeFileSync(join(root, 'src/web/public', name), Buffer.from(data, 'base64'))
    console.log(`  wrote src/web/public/${name} (${size}×${size})`)
  }
} finally {
  socket.close()
  child.kill()
  await new Promise((resolve) => setTimeout(resolve, 300))
  rmSync(profile, { recursive: true, force: true })
}
