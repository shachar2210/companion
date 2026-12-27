// Builds the portable desktop app (M1.6): Companion.exe with the phone's web app beside it, self-contained
// (the .NET runtime included, since this PC has .NET 10 only in the repository's own .dotnet folder).
//
// Usage: npm run publish:desktop [-- --out <dir>]
//   Default folder: dist/companion (ignored by Git). Run Companion.exe from there, or copy the folder
//   anywhere (for example %LOCALAPPDATA%\Programs\Companion) and pin it to Start. See docs/desktop.md.
//
// The web app is built straight into <out>/wwwroot, never into src/host/Companion.Host/wwwroot, so a
// development host that is running keeps serving its own copy. COMPANION_CHECK_ARTIFACTS=<dir> also keeps
// the .NET intermediate files out of bin/ and obj/.
import { spawnSync } from 'node:child_process'
import { existsSync, readdirSync, statSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { resolveDotnet, root } from './dotnet.mjs'

const outIndex = process.argv.indexOf('--out')
// --release (package-release.mjs): a deterministic build, without paths from this machine in the binaries.
const release = process.argv.includes('--release')
const out = resolve(outIndex > 0 ? process.argv[outIndex + 1] : join(root, 'dist', 'companion'))
const isolated = process.env.COMPANION_CHECK_ARTIFACTS ? resolve(process.env.COMPANION_CHECK_ARTIFACTS) : null

const run = (command, args, options = {}) => {
  console.log(`> ${command} ${args.join(' ')}`)
  const result = spawnSync(command, args, { stdio: 'inherit', cwd: root, ...options })
  if (result.status !== 0) process.exit(result.status ?? 1)
}

const { command: dotnet, env } = resolveDotnet()
run(dotnet, [
  'publish', 'src/host/Companion.Desktop',
  '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
  '-p:DebugType=none', '-p:GenerateDocumentationFile=false',
  // English resources only (the UI is English): no translated framework resource folders.
  '-p:SatelliteResourceLanguages=en',
  ...(release ? ['-p:ContinuousIntegrationBuild=true', '-p:Deterministic=true'] : []),
  '-o', out,
  ...(isolated ? ['--artifacts-path', isolated] : []),
  '-nologo', '-v', 'q',
], { env })

// The phone's web app, built for this copy (Vite's production build).
run(`npm run build --workspace src/web -- --outDir "${join(out, 'wwwroot')}" --emptyOutDir`, [], { shell: true })

const exe = join(out, 'Companion.exe')
for (const required of [exe, join(out, 'wwwroot', 'index.html')]) {
  if (!existsSync(required)) {
    console.error(`missing ${required}`)
    process.exit(1)
  }
}

const size = (dir) => readdirSync(dir, { withFileTypes: true }).reduce((sum, e) => sum + (e.isDirectory() ? size(join(dir, e.name)) : statSync(join(dir, e.name)).size), 0)
console.log(`\nCompanion desktop app: ${exe}`)
console.log(`Folder: ${out} (${Math.round(size(out) / 1024 / 1024)} MB, self-contained, portable)`)
console.log('Double-click Companion.exe: its window opens, and it stays in the notification area (see docs/desktop.md).')
