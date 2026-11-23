// node --test scripts/: the release content check (M1.7), on throwaway folders.
import assert from 'node:assert/strict'
import { spawnSync } from 'node:child_process'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { hostname, tmpdir } from 'node:os'
import { join } from 'node:path'
import { test } from 'node:test'
import { checkRelease, packagerDetails } from './release-check.mjs'

function release() {
  const dir = mkdtempSync(join(tmpdir(), 'companion-release-test-'))
  mkdirSync(join(dir, 'wwwroot', 'assets'), { recursive: true })
  writeFileSync(join(dir, 'Companion.exe'), Buffer.from('MZ fake'))
  writeFileSync(join(dir, 'README.txt'), 'Companion for Windows')
  writeFileSync(join(dir, 'ALPHA-TEST-CHECKLIST.txt'), 'Alpha test checklist')
  writeFileSync(join(dir, 'THIRD-PARTY-NOTICES.txt'), 'MIT')
  writeFileSync(join(dir, 'wwwroot', 'index.html'), '<title>Companion</title>')
  writeFileSync(join(dir, 'wwwroot', 'manifest.webmanifest'), '{}')
  writeFileSync(join(dir, 'wwwroot', 'assets', 'index-abc.js'), 'console.log(1)')
  return dir
}

test('a clean release passes', () => {
  const dir = release()
  try {
    assert.deepEqual(checkRelease(dir), [])
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
})

test('missing parts are reported', () => {
  const dir = release()
  try {
    rmSync(join(dir, 'wwwroot'), { recursive: true })
    rmSync(join(dir, 'README.txt'))
    const problems = checkRelease(dir)
    assert.ok(problems.includes('missing README.txt'))
    assert.ok(problems.some((p) => p.includes('phone app')))
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
})

test('keys, certificates, DPAPI files, settings and logs never ship', () => {
  const dir = release()
  try {
    for (const name of ['key.pem', 'fullchain.pem', 'trusted-devices.dpapi', 'desktop.json', 'desktop-errors.log', 'Companion.pdb']) writeFileSync(join(dir, name), 'x')
    const problems = checkRelease(dir)
    assert.equal(problems.filter((p) => p.startsWith('must not ship')).length, 6)
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
})

test('the packager\'s details include this PC\'s name and every Git e-mail', () => {
  const details = packagerDetails(process.cwd())
  assert.ok(hostname().length < 3 || details.includes(hostname()))
  const global = spawnSync('git', ['config', '--global', 'user.email'], { encoding: 'utf8' }).stdout.trim()
  const local = spawnSync('git', ['config', 'user.email'], { encoding: 'utf8' }).stdout.trim()
  for (const email of [global, local]) assert.ok(email.length < 3 || details.includes(email))
})

test('the developer console host never ships; the library the app loads does (M2.0)', () => {
  const dir = release()
  try {
    writeFileSync(join(dir, 'Companion.Host.dll'), Buffer.from('MZ the host, loaded by Companion.exe'))
    assert.deepEqual(checkRelease(dir), [])
    for (const name of ['Companion.Host.exe', 'Companion.Host.runtimeconfig.json', 'Companion.Host.deps.json']) writeFileSync(join(dir, name), 'x')
    assert.deepEqual(checkRelease(dir).sort(), [
      'must not ship: Companion.Host.deps.json',
      'must not ship: Companion.Host.exe',
      'must not ship: Companion.Host.runtimeconfig.json',
    ])
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
})

test('a real dynv6 name is found inside binaries; the app’s own examples and the bare suffix are fine', () => {
  const dir = release()
  try {
    writeFileSync(join(dir, 'ok.dll'), Buffer.concat([Buffer.from('MZ'), Buffer.from('e.g. pc-k7m2x9qa4t.dynv6.net, or "{0}.dynv6.net"', 'utf16le')]))
    assert.deepEqual(checkRelease(dir), [])
    writeFileSync(join(dir, 'bad.dll'), Buffer.concat([Buffer.from('MZ'), Buffer.from('my-home-pc.dynv6.net', 'utf16le')]))
    assert.deepEqual(checkRelease(dir), ['bad.dll contains a dynv6 name that isn\'t one of the examples'])
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
})

test('the instructions\' placeholder path is fine; a real path next to it is still found', () => {
  const dir = release()
  try {
    writeFileSync(join(dir, 'README.txt'), 'Extract to C:\\Users\\<your Windows user name>\\AppData\\Local\\Programs\\Companion')
    assert.deepEqual(checkRelease(dir), [])
    writeFileSync(join(dir, 'README.txt'), 'C:\\Users\\<your Windows user name>\\x and c:\\users\\someone\\src')
    assert.ok(checkRelease(dir).some((p) => p.startsWith('README.txt contains “C:\\Users\\”')))
    writeFileSync(join(dir, 'README.txt'), 'Companion for Windows')
    writeFileSync(join(dir, 'a.dll'), Buffer.concat([Buffer.from('MZ'), Buffer.from('C:\\Users\\<x> C:\\Users\\someone', 'utf16le')]))
    assert.ok(checkRelease(dir).some((p) => p.startsWith('a.dll contains “C:\\Users\\”')))
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
})

test('private keys, build-machine paths and the packager’s details are found, also inside binaries', () => {
  const dir = release()
  try {
    writeFileSync(join(dir, 'a.dll'), Buffer.concat([Buffer.from('MZ'), Buffer.from('C:\\Users\\someone\\src', 'utf16le')]))
    writeFileSync(join(dir, 'b.txt'), '-----BEGIN PRIVATE KEY-----')
    writeFileSync(join(dir, 'c.json'), '{"host":"Someones-PC.dynv6.net"}')
    writeFileSync(join(dir, 'd.js'), 'const who = "packager@example.org"')
    const problems = checkRelease(dir, { personal: ['packager@example.org'] })
    assert.ok(problems.some((p) => p.startsWith('a.dll contains “C:\\Users\\”')))
    assert.ok(problems.some((p) => p.startsWith('b.txt contains “BEGIN PRIVATE KEY”')))
    assert.ok(problems.includes('c.json contains a dynv6 name that isn\'t one of the examples'))
    assert.ok(!problems.join().toLowerCase().includes('someones-pc')) // Never repeats the name itself.
    const personal = problems.find((p) => p.startsWith('d.js'))
    assert.ok(personal?.includes('personal detail'))
    assert.ok(!personal.includes('packager@example.org')) // Never repeats the detail itself.
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
})
