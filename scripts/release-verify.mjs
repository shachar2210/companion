// Verifies a release ZIP the way a new user meets it (M2.0): its checksum, its contents, and that the packaged app
// really starts from a clean folder with no data of its own. A successful build doesn't prove any of that.
//
// Usage: npm run verify:release [-- --zip <file>] [--with-local] [--keep]
//   --zip         the ZIP to verify (default: dist/release/Companion-<version>-win-x64.zip); its .sha256 beside it.
//   --with-local  also serve Local HTTPS from the packaged app. Needs the repository's development build, which
//                 makes a throwaway local certificate (the packaged app makes one only when its owner clicks).
//   --keep        keep the extracted folder (its path is printed) instead of deleting it.
//
// Safe on the developer's PC: loopback only, dry-run input, throwaway data folders and throwaway certificates.
// It never reads the owner's certificates, settings or devices, never touches a running Companion, and ends only
// the processes it started. Each start shows Companion's icon in the notification area for a few seconds.
import { spawn, spawnSync } from 'node:child_process'
import { createHash, X509Certificate } from 'node:crypto'
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { request } from 'node:https'
import { connect, createServer } from 'node:net'
import { tmpdir } from 'node:os'
import { basename, join, relative, resolve } from 'node:path'
import { root } from './dotnet.mjs'
import { checkRelease, packagerDetails } from './release-check.mjs'

const arg = (name) => {
  const i = process.argv.indexOf(name)
  return i > 0 ? process.argv[i + 1] : null
}
const sleep = (ms) => new Promise((done) => setTimeout(done, ms))
const step = (text) => console.log(`\n▶ ${text}`)
const pass = (text) => console.log(`  ✓ ${text}`)
const note = (text) => console.log(`  · ${text}`)
const fail = (text) => {
  throw new Error(text)
}

const version = /<Version>([^<]+)<\/Version>/.exec(readFileSync(join(root, 'Directory.Build.props'), 'utf8'))?.[1]
const zip = resolve(arg('--zip') ?? join(root, 'dist', 'release', `Companion-${version}-win-x64.zip`))
const temporary = []
const started = []
const scratch = (prefix) => {
  const dir = mkdtempSync(join(tmpdir(), prefix))
  temporary.push(dir)
  return dir
}

const freePort = () =>
  new Promise((done) => {
    const server = createServer().listen(0, '127.0.0.1', () => {
      const { port } = server.address()
      server.close(() => done(port))
    })
  })

/** Whether anything accepts TCP connections on the loopback port. */
const listening = (port) =>
  new Promise((done) => {
    const socket = connect({ host: '127.0.0.1', port })
    socket.once('connect', () => {
      socket.destroy()
      done(true)
    })
    socket.once('error', () => done(false))
  })

/** Every file under a folder with its size: the app must never write into its own folder. */
const listing = (dir) => {
  const files = []
  const walk = (current) => {
    for (const entry of readdirSync(current, { withFileTypes: true })) {
      const path = join(current, entry.name)
      if (entry.isDirectory()) walk(path)
      else files.push(`${relative(dir, path)} ${statSync(path).size}`)
    }
  }
  walk(dir)
  return files.sort()
}

/** GET over TLS on loopback under the certificate's name. The certificate is throwaway and deliberately not trusted by this PC, so it is read, not verified. */
const get = (port, hostName, path) =>
  new Promise((done, reject) => {
    const req = request({ host: '127.0.0.1', port, path, servername: hostName, headers: { Host: `${hostName}:${port}` }, rejectUnauthorized: false }, (res) => {
      const certificate = res.socket.getPeerX509Certificate()
      let body = ''
      res.setEncoding('utf8')
      res.on('data', (chunk) => (body += chunk))
      res.on('end', () => done({ status: res.statusCode, body, certificate }))
    })
    req.on('error', reject)
    req.end()
  })

const until = async (check, what, timeoutMs = 30000) => {
  const deadline = Date.now() + timeoutMs
  while (Date.now() < deadline) {
    const value = await check()
    if (value) return value
    await sleep(250)
  }
  fail(`timed out waiting for ${what}`)
}

/** Starts the packaged app in the background (no window) on loopback, in a dry run, with its own data folder. */
function start(exe, stateDir, port, extra = []) {
  const child = spawn(exe, ['--background', '--dry-run', '--address', '127.0.0.1', '--port', String(port), '--state-dir', stateDir, ...extra], { stdio: 'ignore' })
  started.push(child)
  return child
}

const stop = async (child) => {
  child.kill() // Only a process this script started.
  await sleep(700)
}

/** The phone app is served over HTTPS under `hostName`; plain HTTP on the same port gets nothing. */
async function servesPhoneApp(port, hostName, child) {
  const page = await until(async () => {
    if (child.exitCode !== null) fail(`Companion.exe exited with code ${child.exitCode}`)
    const answer = await get(port, hostName, '/').catch(() => null)
    return answer?.status === 200 ? answer : null
  }, 'Companion.exe to serve the phone app')
  const script = /<script type="module"[^>]*src="(\/assets\/index-[^"]+\.js)"/.exec(page.body)?.[1]
  if (!script || !page.body.includes('<title>Companion</title>')) fail('the page is not the built phone app')
  if ((await get(port, hostName, script)).status !== 200) fail(`the app's script ${script} is not served`)
  if (!page.certificate.subjectAltName?.includes(`DNS:${hostName}`)) fail(`the certificate served isn't the one for ${hostName}`)
  const plain = await fetch(`http://127.0.0.1:${port}/`, { signal: AbortSignal.timeout(3000) }).then((r) => r.status, () => 'refused')
  if (plain === 200) fail('the HTTPS port answered a plain HTTP request')
  return { script, certificate: page.certificate }
}

try {
  // ---- 1. The archive
  step(`The archive: ${zip}`)
  if (!existsSync(zip)) fail('no such ZIP: run npm run package:release first, or pass --zip')
  const sha256 = createHash('sha256').update(readFileSync(zip)).digest('hex')
  const recorded = existsSync(`${zip}.sha256`) ? readFileSync(`${zip}.sha256`, 'utf8').trim().split(/\s+/)[0] : null
  if (recorded !== sha256) fail(`the .sha256 file says ${recorded ?? 'nothing (it is missing)'}, the ZIP is ${sha256}`)
  pass(`SHA-256 matches its .sha256 file: ${sha256}`)
  pass(`size: ${(statSync(zip).size / 1024 / 1024).toFixed(1)} MB`)

  // ---- 2. Extracted into a clean folder
  step('Extracted into a new, empty folder')
  const target = scratch('companion-release-verify-')
  const expand = spawnSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', `Expand-Archive -LiteralPath '${zip}' -DestinationPath '${target}'`], { stdio: 'inherit' })
  if (expand.status !== 0) fail('the ZIP could not be extracted')
  const top = readdirSync(target)
  const expected = basename(zip, '.zip')
  if (top.length !== 1 || top[0] !== expected) fail(`the ZIP should hold one folder, ${expected}; it holds: ${top.join(', ')}`)
  const app = join(target, expected)
  const exe = join(app, 'Companion.exe')
  const before = listing(app)
  pass(`one folder, ${expected}: ${before.length} files`)

  const problems = checkRelease(app, { personal: packagerDetails(root) })
  if (problems.length > 0) fail(`the extracted folder isn't clean:\n    ${problems.join('\n    ')}`)
  pass('no keys, certificates, settings, logs, debug symbols, developer tools, build-machine paths or personal details')

  const programs = before.map((line) => line.split(' ')[0]).filter((name) => name.toLowerCase().endsWith('.exe'))
  note(`programs inside: ${programs.join(', ')}`)
  const readme = readFileSync(join(app, 'README.txt'), 'utf8')
  const build = /Companion for Windows (\S+) \(build ([^)]+)\)/.exec(readme)
  if (!build || build[1] !== version) fail(`README.txt should name version ${version}`)
  if (build[2].endsWith('-dirty')) fail(`README.txt names a build from uncommitted changes (${build[2]})`)
  const product = spawnSync('powershell.exe', ['-NoProfile', '-Command', `(Get-Item '${exe}').VersionInfo.ProductVersion`], { encoding: 'utf8' }).stdout.trim()
  if (!product.startsWith(`${version}+${build[2]}`)) fail(`Companion.exe says ${product}; README.txt says ${version} (build ${build[2]})`)
  pass(`version ${version}, build ${build[2]}: README.txt and Companion.exe agree (${product.slice(0, version.length + 13)}…)`)

  // ---- 3. First run on a PC that never had Companion: an empty data folder
  step('First run with empty data (a new PC)')
  const emptyState = scratch('companion-verify-empty-')
  const firstPort = await freePort()
  const first = start(exe, emptyState, firstPort)
  await sleep(8000)
  if (first.exitCode !== null) fail(`Companion.exe exited with code ${first.exitCode} on its first run`)
  pass('started and stays running (it waits for the setup; no window in the background)')
  if (await listening(firstPort)) fail('something listens although no certificate exists: Companion must never serve without HTTPS')
  pass('nothing listens before a certificate exists: no fallback to HTTP')
  if (existsSync(join(emptyState, 'desktop-errors.log'))) fail(`an error was logged:\n${readFileSync(join(emptyState, 'desktop-errors.log'), 'utf8').slice(0, 2000)}`)
  const made = listing(emptyState).map((line) => line.split(' ')[0])
  pass(`no error log; its data folder holds: ${made.length > 0 ? made.join(', ') : 'nothing yet'}`)
  if (made.some((name) => /\.(pem|dpapi)$/i.test(name))) fail('a certificate, key or device list appeared without any setup: something was inherited from this PC')
  pass('no certificate, key, token or trusted device appeared by itself: nothing is inherited from this PC')
  await stop(first)

  // ---- 4. Certificate files (the path Trusted HTTPS shares after its certificate exists)
  step('HTTPS with certificate files (a throwaway certificate)')
  const openssl = ['openssl', 'C:\\Program Files\\Git\\usr\\bin\\openssl.exe', 'C:\\Program Files\\Git\\mingw64\\bin\\openssl.exe'].find((candidate) => spawnSync(candidate, ['version'], { stdio: 'ignore' }).status === 0)
  if (!openssl) {
    note('skipped: OpenSSL (it comes with Git for Windows) was not found to make a throwaway certificate')
  } else {
    const pki = scratch('companion-verify-pki-')
    const name = 'companion-verify.example'
    const made = spawnSync(openssl, [
      'req', '-x509', '-newkey', 'ec', '-pkeyopt', 'ec_paramgen_curve:P-256', '-nodes', '-days', '2', '-subj', `/CN=${name}`,
      '-addext', `subjectAltName=DNS:${name}`, '-addext', 'extendedKeyUsage=serverAuth',
      '-keyout', join(pki, 'key.pem'), '-out', join(pki, 'fullchain.pem'),
    ], { stdio: 'ignore', env: { ...process.env, MSYS_NO_PATHCONV: '1', MSYS2_ARG_CONV_EXCL: '*' } })
    if (made.status !== 0) fail('OpenSSL could not make the throwaway certificate')
    const filesState = scratch('companion-verify-files-')
    const filesPort = await freePort()
    const child = start(exe, filesState, filesPort, ['--tls-cert', join(pki, 'fullchain.pem'), '--tls-key', join(pki, 'key.pem')])
    const { script } = await servesPhoneApp(filesPort, name, child)
    pass(`serves the built phone app (${script}) over HTTPS under the certificate's name; plain HTTP gets nothing`)
    if (existsSync(join(filesState, 'desktop-errors.log'))) fail('an error was logged')
    await stop(child)
  }

  // ---- 5. Local HTTPS, with a throwaway local certificate
  step('Local HTTPS (a throwaway local certificate)')
  if (!process.argv.includes('--with-local')) {
    note('skipped: pass --with-local (it needs the repository\'s development build to make the certificate)')
  } else {
    const { buildAll, startDryRunHost } = await import('./testHost.mjs')
    buildAll()
    const maker = await startDryRunHost({ local: true })
    const localName = maker.hostName
    maker.press('q')
    await Promise.race([maker.exited, sleep(5000)])
    maker.kill()
    if (!existsSync(join(maker.stateDir, 'local-https', 'certificate.dpapi'))) fail('the development host made no local certificate')
    // As the setup leaves it after the owner chose Local HTTPS: the method in the settings, the certificate beside them.
    writeFileSync(join(maker.stateDir, 'desktop.json'), JSON.stringify({ https: 'local' }))
    const localPort = await freePort()
    const child = start(exe, maker.stateDir, localPort)
    const { script, certificate } = await servesPhoneApp(localPort, localName, child)
    if (!localName.endsWith('.local')) fail(`${localName} is not a .local name`)
    const issuer = new X509Certificate(certificate.raw).issuer
    if (!issuer.includes('CN=Companion on ')) fail(`the certificate isn't signed by this PC's own root (${issuer})`)
    pass(`serves the built phone app (${script}) over HTTPS for ${localName}, signed by its own root`)
    if (existsSync(join(maker.stateDir, 'desktop-errors.log'))) fail('an error was logged')
    await stop(child)
  }

  // ---- 6. The folder is as it was
  step('The extracted folder afterwards')
  const after = listing(app)
  if (JSON.stringify(after) !== JSON.stringify(before)) fail('the app changed its own folder')
  pass('unchanged: Companion writes nothing into its own folder')

  console.log(`\nRelease ${version} (build ${build[2]}) verified.`)
  console.log(`  ZIP:     ${zip}`)
  console.log(`  SHA-256: ${sha256}`)
  if (process.argv.includes('--keep')) {
    temporary.splice(temporary.indexOf(target), 1)
    console.log(`  Kept:    ${app}`)
  }
} catch (error) {
  console.error(`\n✗ ${error.message}`)
  process.exitCode = 1
} finally {
  for (const child of started) child.kill()
  await sleep(700)
  for (const dir of temporary) rmSync(dir, { recursive: true, force: true })
}
