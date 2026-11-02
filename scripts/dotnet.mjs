// Runs the .NET CLI from the repository root, preferring the repo-local SDK in .dotnet/ when it
// exists (see docs/development.md). Usage: node scripts/dotnet.mjs <dotnet arguments>
import { spawnSync } from 'node:child_process'
import { existsSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'

export const root = join(dirname(fileURLToPath(import.meta.url)), '..')

/** The dotnet executable to use, plus an environment in which apphosts find the same runtime. */
export function resolveDotnet() {
  const localRoot = join(root, '.dotnet')
  const local = join(localRoot, process.platform === 'win32' ? 'dotnet.exe' : 'dotnet')
  if (existsSync(local)) {
    return { command: local, env: { ...process.env, DOTNET_ROOT: localRoot } }
  }
  return { command: 'dotnet', env: process.env }
}

/** Builds the web client into the host's wwwroot. A fixed command string: npm is a .cmd shim on Windows. */
export function buildWebClient() {
  return spawnSync('npm run build --workspace src/web', { stdio: 'inherit', cwd: root, shell: true }).status ?? 1
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  const { command, env } = resolveDotnet()
  const result = spawnSync(command, process.argv.slice(2), { stdio: 'inherit', cwd: root, env })
  if (result.error) {
    console.error(`Could not run ${command}: ${result.error.message}`)
    console.error('Install the .NET 10 SDK (see docs/development.md).')
  }
  process.exit(result.status ?? 1)
}
