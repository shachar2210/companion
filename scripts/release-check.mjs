// What a Companion release folder must and must never contain (M1.7). Used by package-release.mjs before it
// zips anything, and by release-check.test.mjs. Read-only: it only lists and reads files.
//
// Never in a release: certificates, private keys, DPAPI files, tokens, settings, logs, debug symbols, or
// anything naming the developer's machine (user folders, the personal dynv6 name, the packager's own user
// name and e-mail, which package-release.mjs passes in at run time and never stores).
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { extname, join, relative, sep } from 'node:path'

/** Files every release must have (relative to the release folder). */
export const required = ['Companion.exe', 'README.txt', 'THIRD-PARTY-NOTICES.txt', join('wwwroot', 'index.html'), join('wwwroot', 'manifest.webmanifest')]

/** File extensions and names that must never ship. */
const forbiddenExtensions = new Set(['.pem', '.key', '.pfx', '.p12', '.crt', '.cer', '.dpapi', '.pdb', '.log', '.env', '.unreadable', '.tmp'])
const forbiddenNames = new Set(['desktop.json', 'renewal.json', 'desktop-errors.log'])

/** Text that must never appear in a shipped file. Checked as UTF-8 and UTF-16, so binaries are covered too. */
export const defaultForbiddenText = [
  'BEGIN PRIVATE KEY',
  'BEGIN EC PRIVATE KEY',
  'BEGIN RSA PRIVATE KEY',
  'companion-example', // The developer's own dynv6 name (S1).
  'C:\\Users\\', // Paths from the build machine.
  'AppData\\Local\\Companion\\', // A state folder path written out (the app builds it at run time).
]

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
  const needles = texts.map((text) => [Buffer.from(text, 'utf8'), Buffer.from(text, 'utf16le')])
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
    const lower = textExtensions.has(extension) ? Buffer.from(bytes.toString('utf8').toLowerCase(), 'utf8') : null
    const hit = needles.findIndex(([utf8, utf16]) =>
      bytes.includes(utf8) || bytes.includes(utf16) || (lower !== null && lower.includes(Buffer.from(utf8.toString('utf8').toLowerCase(), 'utf8'))))
    if (hit >= 0) {
      problems.push(hit < defaultForbiddenText.length
        ? `${name} contains “${defaultForbiddenText[hit]}”`
        : `${name} contains a personal detail of the packager (#${hit - defaultForbiddenText.length + 1})`)
    }
  }

  return problems
}
