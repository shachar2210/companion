// Shared by the smoke and browser checks: builds everything, then runs the real host with --dry-run
// (no input is injected) on a random loopback port (no firewall prompt, nothing exposed on the LAN).
import { spawn, spawnSync } from 'node:child_process'
import { mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { buildWebClient, resolveDotnet, root } from './dotnet.mjs'

export function buildAll() {
  if (buildWebClient() !== 0) process.exit(1)
  const { command, env } = resolveDotnet()
  const result = spawnSync(command, ['build', 'src/host/Companion.Host', '-v', 'q', '-nologo'], { cwd: root, stdio: 'inherit', env })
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
 * certificate's name (callers map that name to 127.0.0.1); otherwise the development transport. With
 * `keyboardLab`, keyboard-lab recordings are saved in a throwaway folder (`host.labDir`).
 */
export async function startDryRunHost({ tls, keyboardLab = false } = {}) {
  const { command, env } = resolveDotnet()
  const dll = join(root, 'src/host/Companion.Host/bin/Debug/net10.0-windows/Companion.Host.dll')
  const transport = tls ? ['--tls-cert', tls.cert, '--tls-key', tls.key] : ['--insecure-dev-http']
  // A throwaway state directory: checks never read or change the owner's trusted devices or networks.
  const stateDir = mkdtempSync(join(tmpdir(), 'companion-check-'))
  process.on('exit', () => rmSync(stateDir, { recursive: true, force: true }))
  const labDir = keyboardLab ? mkdtempSync(join(tmpdir(), 'companion-lab-')) : null
  if (labDir) process.on('exit', () => rmSync(labDir, { recursive: true, force: true }))
  const lab = labDir ? ['--keyboard-lab', labDir] : []
  const args = [dll, ...transport, '--dry-run', '--address', '127.0.0.1', '--port', '0', '--state-dir', stateDir, ...lab]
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
  }
  const [, scheme, hostName, port, token] = await host.waitFor(
    (o) => /(https?):\/\/([A-Za-z0-9.-]+):(\d+)\/#pair=([A-Za-z0-9_-]+)/.exec(o),
    'the pairing URL',
  )
  return Object.assign(host, { port: Number(port), token, hostName, baseUrl: `${scheme}://${hostName}:${port}` })
}
