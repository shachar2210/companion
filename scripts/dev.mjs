// Builds the web client, then runs the host: over HTTPS when a certificate is given
// (`npm run dev -- --tls-cert <file> --tls-key <file>`), otherwise with the unencrypted development
// transport. Extra arguments go to the host, e.g. `npm run dev -- --dry-run` or `-- --address 127.0.0.1`.
import { spawn } from 'node:child_process'
import { buildWebClient, resolveDotnet, root } from './dotnet.mjs'

const webStatus = buildWebClient()
if (webStatus !== 0) {
  process.exit(webStatus)
}

const { command, env } = resolveDotnet()
const hostArgs = process.argv.slice(2)
const transport = hostArgs.includes('--tls-cert') ? [] : ['--insecure-dev-http']
const args = ['run', '--project', 'src/host/Companion.Host', '--', ...transport, ...hostArgs]
const host = spawn(command, args, { stdio: 'inherit', cwd: root, env })

// Ctrl+C reaches the host directly (it shares this console) and shuts it down gracefully.
process.on('SIGINT', () => {})
host.on('exit', (code) => process.exit(code ?? 0))
