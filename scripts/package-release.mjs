// Builds the portable release ZIP for other Windows PCs (M1.7): Companion-<version>-win-x64.zip.
//
// Usage: npm run package:release [-- --out <dir>] [-- --allow-dirty]
//   Default: dist/release (ignored by Git). Never dist/companion, where a copy may be running.
//   The working tree must be committed, so the build named in the ZIP is the commit it was built from (M2.0).
//   --allow-dirty packages anyway and names the build "<commit>-dirty": for trying the script, never for sharing.
//
// Steps: publish the self-contained app with the phone's web app (publish-desktop.mjs, deterministic build),
// add README.txt, the Alpha tester's checklist and the third-party notices, check the folder (release-check.mjs: no keys, certificates,
// settings, logs or build-machine details), zip it, and write the ZIP's SHA-256. Nothing is uploaded or signed.
import { spawnSync } from 'node:child_process'
import { createHash, X509Certificate } from 'node:crypto'
import { copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from 'node:fs'
import { homedir, userInfo } from 'node:os'
import { basename, join, resolve } from 'node:path'
import { root } from './dotnet.mjs'
import { checkRelease, developerTools } from './release-check.mjs'

const arg = (name) => {
  const i = process.argv.indexOf(name)
  return i > 0 ? process.argv[i + 1] : null
}

const version = /<Version>([^<]+)<\/Version>/.exec(readFileSync(join(root, 'Directory.Build.props'), 'utf8'))?.[1]
if (!version) throw new Error('no <Version> in Directory.Build.props')
const name = `Companion-${version}-win-x64`
const out = resolve(arg('--out') ?? join(root, 'dist', 'release'))
if (resolve(out) === resolve(join(root, 'dist', 'companion'))) throw new Error('dist/companion may hold a running copy: choose another --out')
const folder = join(out, name)
const zip = join(out, `${name}.zip`)

const run = (command, args, options = {}) => {
  console.log(`> ${command} ${args.join(' ')}`)
  const result = spawnSync(command, args, { stdio: 'inherit', cwd: root, ...options })
  if (result.status !== 0) process.exit(result.status ?? 1)
}

// The build's identity: the commit, and nothing but the commit. Modified or new files (ignored ones don't count)
// would make the ZIP name a commit it wasn't built from.
const git = (...args) => spawnSync('git', args, { cwd: root, encoding: 'utf8' })
const head = git('rev-parse', '--short', 'HEAD').stdout.trim()
const changes = git('status', '--porcelain').stdout.split(/\r?\n/).filter((line) => line.trim() !== '')
const allowDirty = process.argv.includes('--allow-dirty')
if (!head) throw new Error('not a Git repository: the release names the commit it was built from')
if (changes.length > 0 && !allowDirty) {
  console.error(`The working tree has ${changes.length} uncommitted change(s):`)
  for (const change of changes.slice(0, 10)) console.error(`  ${change}`)
  console.error('Commit them first, so the release names the commit it was built from (or pass --allow-dirty to try the script).')
  process.exit(1)
}

const commit = changes.length > 0 ? `${head}-dirty` : head

rmSync(folder, { recursive: true, force: true })
rmSync(zip, { force: true })
mkdirSync(out, { recursive: true })

// 1. The app (self-contained, deterministic paths, English resources only) and the phone's web app.
run(process.execPath, [join(root, 'scripts', 'publish-desktop.mjs'), '--out', folder, '--release'])

// The developer console host comes along with the project reference; the app never uses these files.
for (const name of readdirSync(folder)) {
  if (developerTools.includes(name.toLowerCase())) rmSync(join(folder, name))
}

// 2. README.txt, the Alpha tester's checklist and the notices.
for (const file of ['README.txt', 'ALPHA-TEST-CHECKLIST.txt']) {
  writeFileSync(join(folder, file), readFileSync(join(root, 'docs', 'release', file), 'utf8')
    .replaceAll('{{VERSION}}', version)
    .replaceAll('{{COMMIT}}', commit))
}

const notices = [readFileSync(join(root, 'THIRD-PARTY-NOTICES.md'), 'utf8')]
const licenseOf = (label, ...candidates) => {
  const file = candidates.find((c) => c && existsSync(c))
  if (!file) throw new Error(`license text for ${label} not found (looked in ${candidates.join(', ')})`)
  notices.push(`\n\n======== ${label} ========\n\n${readFileSync(file, 'utf8').trim()}\n`)
}

const nuget = process.env.NUGET_PACKAGES ?? join(homedir(), '.nuget', 'packages')
const runtimePack = (id) => {
  const dir = join(nuget, id)
  const versions = existsSync(dir) ? readdirSync(dir).filter((v) => v.startsWith('10.')).sort() : []
  return versions.length ? join(dir, versions.at(-1)) : null
}

const netRuntime = runtimePack('microsoft.netcore.app.runtime.win-x64')
const desktopRuntime = runtimePack('microsoft.windowsdesktop.app.runtime.win-x64')
const aspnetRuntime = runtimePack('microsoft.aspnetcore.app.runtime.win-x64')
licenseOf('.NET (runtime, MIT)', netRuntime && join(netRuntime, 'LICENSE.TXT'))
licenseOf('.NET third-party notices', netRuntime && join(netRuntime, 'THIRD-PARTY-NOTICES.TXT'))
licenseOf('Windows Desktop runtime (Windows Forms, WPF; MIT)', desktopRuntime && join(desktopRuntime, 'LICENSE'), desktopRuntime && join(desktopRuntime, 'LICENSE.TXT'))
licenseOf('ASP.NET Core runtime (MIT) third-party notices', aspnetRuntime && join(aspnetRuntime, 'THIRD-PARTY-NOTICES.TXT'), aspnetRuntime && join(aspnetRuntime, 'LICENSE.TXT'))
licenseOf('QRCoder (MIT)', join(nuget, 'qrcoder', '1.8.1', 'LICENSE.txt'))
licenseOf('React (MIT)', join(root, 'node_modules', 'react', 'LICENSE'))
licenseOf('React DOM (MIT)', join(root, 'node_modules', 'react-dom', 'LICENSE'))
licenseOf('scheduler (MIT)', join(root, 'node_modules', 'scheduler', 'LICENSE'))
licenseOf('jsQR (Apache License 2.0)', join(root, 'node_modules', 'jsqr', 'LICENSE'))
writeFileSync(join(folder, 'THIRD-PARTY-NOTICES.txt'), notices.join(''))
if (existsSync(join(root, 'LICENSE'))) {
  copyFileSync(join(root, 'LICENSE'), join(folder, 'LICENSE.txt'))
} else {
  console.warn('\n! No LICENSE file in the repository: choose the project\'s license before publishing (docs/release-checklist.md).')
}

// 3. Check before anything is zipped. Also looked for (never stored or printed): the packager's own user name and
// e-mail, and the names of this PC's own certificates (the managed one in desktop.json, and the S1 files).
const email = spawnSync('git', ['config', 'user.email'], { cwd: root, encoding: 'utf8' }).stdout.trim()
const state = join(process.env.LOCALAPPDATA ?? join(homedir(), 'AppData', 'Local'), 'Companion')
const ownNames = []
try {
  const hostName = JSON.parse(readFileSync(join(state, 'desktop.json'), 'utf8')).hostName
  if (typeof hostName === 'string') ownNames.push(hostName)
} catch {
  // No settings, or unreadable: nothing to add.
}

for (const pem of [join(state, 'S1', 'cert', 'fullchain.pem')]) {
  try {
    const names = new X509Certificate(readFileSync(pem)).subjectAltName ?? ''
    ownNames.push(...names.split(',').map((n) => n.trim().replace(/^DNS:/, '')))
  } catch {
    // No certificate here.
  }
}

const personal = [userInfo().username, email, basename(homedir()), ...ownNames.flatMap((n) => [n, n.split('.')[0]])]
  .filter((p) => p && p.length >= 3 && !['user', 'admin'].includes(p.toLowerCase()))
const problems = checkRelease(folder, { personal })
if (problems.length > 0) {
  console.error(`\nThe release folder isn't clean:\n  ${problems.join('\n  ')}`)
  process.exit(1)
}

// 4. The ZIP (one top-level folder) and its SHA-256.
run('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', `Compress-Archive -LiteralPath '${folder}' -DestinationPath '${zip}' -CompressionLevel Optimal`])
const sha256 = createHash('sha256').update(readFileSync(zip)).digest('hex')
writeFileSync(`${zip}.sha256`, `${sha256}  ${basename(zip)}\n`)

const mb = (bytes) => `${(bytes / 1024 / 1024).toFixed(0)} MB`
const size = (dir) => readdirSync(dir, { withFileTypes: true }).reduce((sum, e) => sum + (e.isDirectory() ? size(join(dir, e.name)) : statSync(join(dir, e.name)).size), 0)
console.log(`\nRelease ${version} (${commit}), checked: no keys, certificates, settings, logs or build-machine details.`)
console.log(`  Folder: ${folder} (${mb(size(folder))})`)
console.log(`  ZIP:    ${zip} (${mb(statSync(zip).size)})`)
console.log(`  SHA-256 ${sha256}`)
console.log('Not signed and not uploaded. See docs/release-checklist.md before publishing.')
