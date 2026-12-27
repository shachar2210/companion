// Shared by the smoke and browser checks: builds everything, then runs the real host with --dry-run
// (no input is injected) on a random loopback port (no firewall prompt, nothing exposed on the LAN).
//
// COMPANION_CHECK_ARTIFACTS=<dir> builds into <dir> instead (the web client into <dir>/wwwroot, the host
// with --artifacts-path) and runs the host from there with --web-root, leaving bin/ and wwwroot/ alone:
// a host the owner is running keeps its files, and keeps serving the page it was started with.
import { spawn, spawnSync } from 'node:child_process'
import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'
import { buildWebClient, resolveDotnet, root } from './dotnet.mjs'

const isolated = process.env.COMPANION_CHECK_ARTIFACTS ? resolve(process.env.COMPANION_CHECK_ARTIFACTS) : null

export function buildAll() {
  const web = isolated
    ? spawnSync(`npm run build --workspace src/web -- --outDir "${join(isolated, 'wwwroot')}" --emptyOutDir`, { stdio: 'inherit', cwd: root, shell: true }).status
    : buildWebClient()
  if (web !== 0) process.exit(1)
  const { command, env } = resolveDotnet()
  const args = ['build', 'src/host/Companion.Host', '-v', 'q', '-nologo', ...(isolated ? ['--artifacts-path', isolated] : [])]
  const result = spawnSync(command, args, { cwd: root, stdio: 'inherit', env })
  if (result.status !== 0) process.exit(result.status ?? 1)
}

/** Polls `check` until it returns something truthy, and resolves with that value. */
export function poll(check, what, timeoutMs = 8000, context = () => '') {
  return new Promise((resolve, reject) => {
    const started = Date.now()
    const timer = setInterval(async () => {
      const value = await check()
      if (value) {
        clearInterval(timer)
        resolve(value)
      } else if (Date.now() - started > timeoutMs) {
        clearInterval(timer)
        reject(new Error(`Timed out waiting for ${what}.${context()}`))
      }
    }, 25)
  })
}

/**
 * Starts the host in dry-run mode on loopback. With `tls: { cert, key }` it serves HTTPS under the
 * certificate's name (callers map that name to 127.0.0.1); with `local` (M1.9) HTTPS with this run's own local
 * certificate, made in the throwaway state directory; otherwise the development transport. With
 * `keyboardLab`, keyboard-lab recordings are saved in a throwaway folder (`host.labDir`).
 */
export async function startDryRunHost({ tls, local = false, keyboardLab = false, screenPreview = false, sendFiles = [], buttonsFile } = {}) {
  const { command, env } = resolveDotnet()
  const dll = isolated
    ? join(isolated, 'bin/Companion.Host/debug/Companion.Host.dll')
    : join(root, 'src/host/Companion.Host/bin/Debug/net10.0-windows/Companion.Host.dll')
  const transport = tls ? ['--tls-cert', tls.cert, '--tls-key', tls.key] : local ? ['--local-https'] : ['--insecure-dev-http']
  // A throwaway state directory: checks never read or change the owner's trusted devices or networks.
  const stateDir = mkdtempSync(join(tmpdir(), 'companion-check-'))
  process.on('exit', () => rmSync(stateDir, { recursive: true, force: true }))
  const labDir = keyboardLab ? mkdtempSync(join(tmpdir(), 'companion-lab-')) : null
  if (labDir) process.on('exit', () => rmSync(labDir, { recursive: true, force: true }))
  const lab = labDir ? ['--keyboard-lab', labDir] : []
  const webRoot = isolated ? ['--web-root', join(isolated, 'wwwroot')] : []
  // M2.1: Screen Preview allowed for this run. A dry run shows the phone a test pattern, never this PC's screen.
  const screen = screenPreview ? ['--screen-preview'] : []
  // M2.4: files the host sends to the phone when the check presses S (read only then, so they may be made later).
  const send = sendFiles.flatMap((file) => ['--send', file])
  // M2.5: the owner's buttons for this run (a JSON file in Companion's own format); pressing one opens nothing (dry run).
  const buttons = buttonsFile ? ['--buttons', buttonsFile] : []
  const args = [dll, ...transport, '--dry-run', '--address', '127.0.0.1', '--port', '0', '--state-dir', stateDir, ...lab, ...screen, ...send, ...buttons, ...webRoot]
  const child = spawn(command, args, {
    cwd: root,
    env,
    stdio: ['pipe', 'pipe', 'inherit'],
  })
  let output = ''
  child.stdout.setEncoding('utf8')
  child.stdout.on('data', (chunk) => {
    output += chunk
  })

  const host = {
    output: () => output,
    count: (text) => output.split(text).length - 1,
    /** Resolves with the first truthy `check(output)`, e.g. `(o) => /re/.exec(o)`. */
    waitFor: (check, what, timeoutMs) => poll(() => check(output), what, timeoutMs, () => `\n--- host output ---\n${output}`),
    /** Sends a console key (the host reads one character per command). */
    press: (key) => child.stdin.write(`${key}\n`),
    exited: new Promise((resolve) => child.on('exit', resolve)),
    stateDir,
    labDir,
    kill: () => child.kill(),
    pid: child.pid,
  }
  const [, scheme, hostName, port, token] = await host.waitFor(
    (o) => /(https?):\/\/([A-Za-z0-9.-]+):(\d+)\/#pair=([A-Za-z0-9_-]+)/.exec(o),
    'the pairing URL',
  )
  return Object.assign(host, { port: Number(port), token, hostName, baseUrl: `${scheme}://${hostName}:${port}` })
}
