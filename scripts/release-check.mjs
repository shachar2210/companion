// What a Companion release folder must and must never contain (M1.7). Used by package-release.mjs before it
// zips anything, and by release-check.test.mjs. Read-only: it only lists and reads files.
//
// Never in a release: certificates, private keys, DPAPI files, tokens, settings, logs, debug symbols, or
// anything naming the developer's machine (user folders, any real dynv6 name, the packager's own user name,
// e-mail and certificate names, which package-release.mjs passes in at run time and never stores).
import { spawnSync } from 'node:child_process'
import { X509Certificate } from 'node:crypto'
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { homedir, hostname, userInfo } from 'node:os'
import { basename, extname, join, relative, sep } from 'node:path'

/** Files every release must have (relative to the release folder). */
export const required = ['Companion.exe', 'README.txt', 'ALPHA-TEST-CHECKLIST.txt', 'THIRD-PARTY-NOTICES.txt', join('wwwroot', 'index.html'), join('wwwroot', 'manifest.webmanifest')]

/**
 * The developer console host (M2.0). Companion.exe loads Companion.Host.dll and never these three files, and a
 * tester must not be able to start the wrong program. package-release.mjs removes them; this refuses them.
 */
export const developerTools = ['companion.host.exe', 'companion.host.runtimeconfig.json', 'companion.host.deps.json']

/** File extensions and names that must never ship. */
const forbiddenExtensions = new Set(['.pem', '.key', '.pfx', '.p12', '.crt', '.cer', '.dpapi', '.pdb', '.log', '.env', '.unreadable', '.tmp'])
const forbiddenNames = new Set(['desktop.json', 'renewal.json', 'desktop-errors.log', ...developerTools])

/** Text that must never appear in a shipped file. Checked as UTF-8 and UTF-16, so binaries are covered too. */
export const defaultForbiddenText = [
  'BEGIN PRIVATE KEY',
  'BEGIN EC PRIVATE KEY',
  'BEGIN RSA PRIVATE KEY',
  'C:\\Users\\', // Paths from the build machine.
  'AppData\\Local\\Companion\\', // A state folder path written out (the app builds it at run time).
]

/**
 * Placeholders the instructions show on purpose: "C:\Users\<your Windows user name>\…" tells a tester where to extract.
 * '<' can't follow in a real path (Windows forbids it in names), so only exactly that is allowed; any real path is not.
 */
const placeholderAfter = new Map([['C:\\Users\\', '<']])

/** Whether `bytes` contains `text` (in `encoding`), not counting the placeholder its forbidden-text entry `key` allows. */
function containsText(bytes, text, key, encoding) {
  const needle = Buffer.from(text, encoding)
  const allowed = placeholderAfter.get(key)
  if (allowed === undefined) return bytes.includes(needle)
  const next = Buffer.from(allowed, encoding)
  for (let i = bytes.indexOf(needle); i >= 0; i = bytes.indexOf(needle, i + 1)) {
    if (!bytes.subarray(i + needle.length, i + needle.length + next.length).equals(next)) return true
  }
  return false
}

/**
 * The only `<label>.dynv6.net` names a release may contain: made-up examples in the app's own text. Any other
 * label is somebody's real name (the developer's own is never written here: package-release.mjs adds the names
 * of this PC's certificates at run time). A new example in the app's text must be added here.
 */
export const exampleDynv6Labels = new Set(['pc-example', 'pc-abcdefghjk', 'pc-k7m2x9qa4t', 'unused'])

const isLabelByte = (c) => (c >= 0x61 && c <= 0x7a) || (c >= 0x41 && c <= 0x5a) || (c >= 0x30 && c <= 0x39) || c === 0x2d

/** The labels in front of every ".dynv6.net" in the bytes (UTF-8 and UTF-16); "" for the suffix alone. */
function dynv6Labels(bytes) {
  const labels = []
  for (const [needle, step] of [[Buffer.from('.dynv6.net', 'utf8'), 1], [Buffer.from('.dynv6.net', 'utf16le'), 2]]) {
    for (let i = bytes.indexOf(needle); i >= 0; i = bytes.indexOf(needle, i + 1)) {
      let start = i
      while (start - step >= 0 && isLabelByte(bytes[start - step]) && (step === 1 || bytes[start - step + 1] === 0)) start -= step
      labels.push(bytes.subarray(start, i).toString(step === 1 ? 'latin1' : 'utf16le').toLowerCase())
    }
  }

  return labels
}

const textExtensions = new Set(['.txt', '.md', '.json', '.html', '.js', '.css', '.webmanifest', '.svg', '.xml', '.config'])

function* walk(dir) {
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const path = join(dir, entry.name)
    if (entry.isDirectory()) yield* walk(path)
    else yield path
  }
}

/**
 * Checks a release folder; returns the problems (empty: fine). `personal` adds strings that must not appear
 * either (the packager's user name and e-mail); a hit names its position, never the string itself.
 */
export function checkRelease(folder, { personal = [], scanBinaries = true } = {}) {
  const problems = []
  for (const file of required) {
    try {
      statSync(join(folder, file))
    } catch {
      problems.push(`missing ${file}`)
    }
  }

  try {
    if (!readdirSync(join(folder, 'wwwroot', 'assets')).some((name) => name.endsWith('.js'))) problems.push('missing the phone app (wwwroot/assets/*.js)')
  } catch {
    problems.push('missing the phone app (wwwroot/assets)')
  }

  const texts = [...defaultForbiddenText, ...personal.filter((p) => p && p.length >= 3)]
  for (const path of walk(folder)) {
    const name = relative(folder, path)
    const base = name.split(sep).at(-1).toLowerCase()
    const extension = extname(base)
    if (forbiddenExtensions.has(extension) || forbiddenNames.has(base)) {
      problems.push(`must not ship: ${name}`)
      continue
    }

    if (!scanBinaries && !textExtensions.has(extension)) continue
    const bytes = readFileSync(path)
    if (dynv6Labels(bytes).some((label) => label !== '' && !exampleDynv6Labels.has(label))) {
      problems.push(`${name} contains a dynv6 name that isn't one of the examples`)
    }

    const lower = textExtensions.has(extension) ? Buffer.from(bytes.toString('utf8').toLowerCase(), 'utf8') : null
    const hit = texts.findIndex((text) =>
      containsText(bytes, text, text, 'utf8') || containsText(bytes, text, text, 'utf16le') ||
      (lower !== null && containsText(lower, text.toLowerCase(), text, 'utf8')))
    if (hit >= 0) {
      problems.push(hit < defaultForbiddenText.length
        ? `${name} contains “${defaultForbiddenText[hit]}”`
        : `${name} contains a personal detail of the packager (#${hit - defaultForbiddenText.length + 1})`)
    }
  }

  return problems
}

/**
 * The packager's own details, which must not appear anywhere in a release: the Windows user name, this PC's name,
 * every Git e-mail (the repository's and the global one, which can differ), and the names of this PC's own certificates (the managed one in desktop.json, and the S1 files). Read only to be
 * searched for; never stored or printed.
 */
export function packagerDetails(repository) {
  const emails = [[], ['--global']].flatMap((scope) =>
    (spawnSync('git', ['config', ...scope, '--get-all', 'user.email'], { cwd: repository, encoding: 'utf8' }).stdout ?? '')
      .split(/\r?\n/).map((line) => line.trim()))
  const state = join(process.env.LOCALAPPDATA ?? join(homedir(), 'AppData', 'Local'), 'Companion')
  const ownNames = []
  try {
    const hostName = JSON.parse(readFileSync(join(state, 'desktop.json'), 'utf8')).hostName
    if (typeof hostName === 'string') ownNames.push(hostName)
  } catch {
    // No settings, or unreadable: nothing to add.
  }

  try {
    const names = new X509Certificate(readFileSync(join(state, 'S1', 'cert', 'fullchain.pem'))).subjectAltName ?? ''
    ownNames.push(...names.split(',').map((n) => n.trim().replace(/^DNS:/, '')))
  } catch {
    // No certificate here.
  }

  return [userInfo().username, hostname(), ...emails, basename(homedir()), ...ownNames.flatMap((n) => [n, n.split('.')[0]])]
    .filter((p) => p && p.length >= 3 && !['user', 'admin'].includes(p.toLowerCase()))
}
