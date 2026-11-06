// Checks the published desktop app and measures what Companion costs while it waits (M1.6). Read-only
// for the owner's setup: loopback only, dry-run input, a throwaway state folder, nothing paired for real.
//
// Usage: npm run measure:idle [-- --app <folder with Companion.exe>] [--seconds 60] [--skip-handoff] [--skip-phone]
//   --app defaults to dist/companion (npm run publish:desktop). Without it, only part 2 runs.
//   --skip-handoff: don't check the second launch (it opens the first copy's window on this desktop).
//   --skip-phone: only the desktop app (part 1).
//
// 1. The desktop app (Companion.exe --background --dry-run, on 127.0.0.1, with the S1 certificate when
//    present): it starts without a window, serves the built phone app (no Vite server), refuses a second
//    copy, and its idle CPU time and memory are sampled. Then the process this script started is ended.
// 2. One connected phone: the console host in a dry run, paired with a test phone that sends the phone's
//    heartbeat (a ping every 2 s), sampled the same way. The pairing is approved here in the throwaway
//    test host only.
//
// CPU is the process's CPU time over the window, as a percentage of one core; memory is its working set
// and private bytes at the end. Numbers depend on the PC: run it on yours.
import { spawn, spawnSync } from 'node:child_process'
import { X509Certificate } from 'node:crypto'
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs'
import { request } from 'node:https'
import { request as httpRequest } from 'node:http'
import { createServer } from 'node:net'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { root } from './dotnet.mjs'
import { buildAll, poll, startDryRunHost } from './testHost.mjs'

const arg = (name, fallback) => {
  const i = process.argv.indexOf(name)
  return i > 0 ? process.argv[i + 1] : fallback
}
const seconds = Number(arg('--seconds', '60'))
const app = arg('--app', join(root, 'dist', 'companion'))
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms))
const s1 = join(process.env.LOCALAPPDATA ?? '', 'Companion', 'S1', 'cert')

/** CPU seconds, working set and private bytes of a process (Windows, through PowerShell). */
function sample(pid) {
  const ps = spawnSync('powershell.exe', ['-NoProfile', '-Command', `$p = Get-Process -Id ${pid}; "$($p.TotalProcessorTime.TotalSeconds) $($p.WorkingSet64) $($p.PrivateMemorySize64)"`], { encoding: 'utf8' })
  const [cpu, workingSet, privateBytes] = ps.stdout.trim().split(/\s+/).map(Number)
  if (!Number.isFinite(cpu)) throw new Error(`could not read process ${pid}: ${ps.stderr}`)
  return { cpu, workingSet, privateBytes, at: performance.now() }
}

async function measure(pid, label) {
  await sleep(5000) // Let startup work (JIT, first requests) finish before the window starts.
  const start = sample(pid)
  await sleep(seconds * 1000)
  const end = sample(pid)
  const wall = (end.at - start.at) / 1000
  const percent = ((end.cpu - start.cpu) / wall) * 100
  const mb = (bytes) => `${(bytes / 1024 / 1024).toFixed(0)} MB`
  console.log(`  ${label}: CPU ${percent.toFixed(2)} % of one core over ${wall.toFixed(0)} s (${(end.cpu - start.cpu).toFixed(2)} s CPU); working set ${mb(end.workingSet)}, private ${mb(end.privateBytes)}`)
}

const freePort = () =>
  new Promise((resolve) => {
    const server = createServer().listen(0, '127.0.0.1', () => {
      const { port } = server.address()
      server.close(() => resolve(port))
    })
  })

function get(url, hostName, path) {
  const secure = url.startsWith('https')
  const { port } = new URL(url)
  return new Promise((resolve, reject) => {
    const options = { host: '127.0.0.1', port, path, headers: { Host: `${hostName}:${port}` }, ...(secure && { servername: hostName }) }
    const req = (secure ? request : httpRequest)(options, (res) => {
      let body = ''
      res.setEncoding('utf8')
      res.on('data', (d) => (body += d))
      res.on('end', () => resolve({ status: res.statusCode, body }))
    })
    req.on('error', reject)
    req.end()
  })
}

// ---- 1. The desktop app
const exe = join(app, 'Companion.exe')
if (existsSync(exe)) {
  console.log(`\n▶ Desktop app: ${exe}`)
  const port = await freePort()
  const stateDir = mkdtempSync(join(tmpdir(), 'companion-desktop-check-'))
  const certificate = join(s1, 'fullchain.pem')
  const tls = existsSync(certificate) && existsSync(join(s1, 'key.pem'))
  const hostName = tls ? new X509Certificate(readFileSync(certificate)).subjectAltName.replace(/^DNS:/, '').split(',')[0] : '127.0.0.1'
  const transport = tls ? ['--tls-cert', certificate, '--tls-key', join(s1, 'key.pem')] : ['--insecure-dev-http']
  const args = ['--background', '--dry-run', '--address', '127.0.0.1', '--port', String(port), '--state-dir', stateDir, ...transport]
  const child = spawn(exe, args, { stdio: 'ignore' })
  try {
    const base = `${tls ? 'https' : 'http'}://127.0.0.1:${port}`
    await poll(async () => (await get(base, hostName, '/').catch(() => null))?.status === 200, 'Companion.exe to serve the phone app', 30000)
    const page = await get(base, hostName, '/')
    const script = /<script type="module"[^>]*src="(\/assets\/index-[^"]+\.js)"/.exec(page.body)?.[1]
    if (!script || !page.body.includes('<title>Companion</title>')) throw new Error('the page is not the built phone app')
    if ((await get(base, hostName, script)).status !== 200) throw new Error(`the app's script ${script} is not served`)
    console.log(`  ✓ started without a window and serves the built phone app (${script}) over ${tls ? `HTTPS for ${hostName}` : 'HTTP (no S1 certificate here)'}`)

    if (process.argv.includes('--skip-handoff')) {
      console.log('  (second launch not checked: --skip-handoff)')
    } else {
      const second = spawn(exe, args, { stdio: 'ignore' })
      const code = await Promise.race([new Promise((resolve) => second.on('exit', resolve)), sleep(15000).then(() => 'still running')])
      if (code !== 0) throw new Error(`a second launch should hand over to the first and exit (got ${code})`)
      if ((await get(base, hostName, '/')).status !== 200) throw new Error('the first copy should keep running')
      console.log('  ✓ a second launch handed over to the first copy and exited; the first kept serving')
    }

    await measure(child.pid, 'idle, no phone')
  } finally {
    child.kill() // Only the process this script started.
    await sleep(500)
    rmSync(stateDir, { recursive: true, force: true })
  }
} else {
  console.log(`\n(no ${exe}: run npm run publish:desktop first to check the desktop app)`)
}

// ---- 2. One connected phone (the same host, in the console, over loopback)
if (process.argv.includes('--skip-phone')) process.exit(0)
console.log('\n▶ One connected phone (console host, dry run, loopback)')
buildAll()
const host = await startDryRunHost()
try {
  const socket = new WebSocket(`ws://127.0.0.1:${host.port}/ws`)
  const messages = []
  socket.addEventListener('message', (e) => messages.push(JSON.parse(e.data)))
  await new Promise((resolve, reject) => {
    socket.addEventListener('open', resolve, { once: true })
    socket.addEventListener('error', reject, { once: true })
  })
  socket.send(JSON.stringify({ v: 1, type: 'pair.request', token: host.token, deviceName: 'Measurement phone' }))
  await poll(() => messages.some((m) => m.type === 'pair.pending'), 'the pairing request')
  host.press('y') // The throwaway test host only.
  await poll(() => messages.some((m) => m.type === 'session.ready'), 'the session')
  const heartbeat = setInterval(() => socket.send(JSON.stringify({ v: 1, type: 'ping', t: performance.now() })), 2000)
  try {
    await measure(host.pid, 'one phone connected, heartbeat every 2 s')
  } finally {
    clearInterval(heartbeat)
    socket.close()
  }
} finally {
  host.press('q')
  await Promise.race([host.exited, sleep(5000)])
}
console.log('\nDone. Background network activity: see docs/desktop.md (Resource use).')
