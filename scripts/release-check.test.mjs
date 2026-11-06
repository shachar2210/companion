// node --test scripts/: the release content check (M1.7), on throwaway folders.
import assert from 'node:assert/strict'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { test } from 'node:test'
import { checkRelease } from './release-check.mjs'

function release() {
  const dir = mkdtempSync(join(tmpdir(), 'companion-release-test-'))
  mkdirSync(join(dir, 'wwwroot', 'assets'), { recursive: true })
  writeFileSync(join(dir, 'Companion.exe'), Buffer.from('MZ fake'))
  writeFileSync(join(dir, 'README.txt'), 'Companion for Windows')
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

test('private keys, build-machine paths and the packager’s details are found, also inside binaries', () => {
  const dir = release()
  try {
    writeFileSync(join(dir, 'a.dll'), Buffer.concat([Buffer.from('MZ'), Buffer.from('C:\\Users\\someone\\src', 'utf16le')]))
    writeFileSync(join(dir, 'b.txt'), '-----BEGIN PRIVATE KEY-----')
    writeFileSync(join(dir, 'c.json'), '{"host":"companion-example.dynv6.net"}')
    writeFileSync(join(dir, 'd.js'), 'const who = "packager@example.org"')
    const problems = checkRelease(dir, { personal: ['packager@example.org'] })
    assert.ok(problems.some((p) => p.startsWith('a.dll contains “C:\\Users\\”')))
    assert.ok(problems.some((p) => p.startsWith('b.txt contains “BEGIN PRIVATE KEY”')))
    assert.ok(problems.some((p) => p.startsWith('c.json contains “companion-example”')))
    const personal = problems.find((p) => p.startsWith('d.js'))
    assert.ok(personal?.includes('personal detail'))
    assert.ok(!personal.includes('packager@example.org')) // Never repeats the detail itself.
  } finally {
    rmSync(dir, { recursive: true, force: true })
  }
})
