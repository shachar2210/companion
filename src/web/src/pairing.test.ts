import { describe, expect, it } from 'vitest'
import { formatPairingCode, parsePairingCode, parsePairingLink } from './pairing'

const ORIGIN = 'https://companion-example.dynv6.net:47615'
const TOKEN = 'q3Jx9Vb2LmT0yKf8Hc1sZw'

describe('the typed pairing code', () => {
  it('accepts the eight digits as the PC shows them, with or without the space', () => {
    expect(parsePairingCode('4821 0937')).toBe('48210937')
    expect(parsePairingCode('48210937')).toBe('48210937')
    expect(parsePairingCode(' 4821-0937 ')).toBe('48210937')
  })

  it('refuses anything else, so a typo never reaches the PC as a wasted attempt', () => {
    for (const input of ['', '4821 093', '4821 09371', '4821 O937', '٤٨٢١٠٩٣٧', '48210937a']) expect(parsePairingCode(input), input).toBeNull()
  })

  it('groups digits while they are typed and drops everything else', () => {
    expect(formatPairingCode('4')).toBe('4')
    expect(formatPairingCode('4821')).toBe('4821')
    expect(formatPairingCode('48210')).toBe('4821 0')
    expect(formatPairingCode('4821 0937 55')).toBe('4821 0937')
    expect(formatPairingCode('48a2-1')).toBe('4821')
  })
})

describe('a scanned QR code', () => {
  it('yields the token of this PC’s pairing link', () => {
    expect(parsePairingLink(`${ORIGIN}/#pair=${TOKEN}`, ORIGIN)).toEqual({ ok: true, token: TOKEN })
    expect(parsePairingLink(`  ${ORIGIN}/#pair=${TOKEN}\n`, ORIGIN)).toEqual({ ok: true, token: TOKEN })
  })

  it('refuses another PC, or this PC under another address or port', () => {
    for (const link of [
      `https://other.dynv6.net:47615/#pair=${TOKEN}`,
      `https://192.168.1.21:47615/#pair=${TOKEN}`,
      `https://companion-example.dynv6.net:47616/#pair=${TOKEN}`,
      `http://companion-example.dynv6.net:47615/#pair=${TOKEN}`,
    ]) {
      expect(parsePairingLink(link, ORIGIN), link).toEqual({ ok: false, reason: 'other-pc' })
    }
  })

  it('refuses anything on this PC that isn’t exactly a pairing link', () => {
    for (const link of [
      `${ORIGIN}/`,
      `${ORIGIN}/?lab#pair=${TOKEN}`,
      `${ORIGIN}/other#pair=${TOKEN}`,
      `${ORIGIN}/#pair=short`,
      `${ORIGIN}/#pair=${TOKEN}&x=1`,
      `${ORIGIN}/#pair=${TOKEN}<script>`,
    ]) {
      expect(parsePairingLink(link, ORIGIN), link).toEqual({ ok: false, reason: 'not-pairing' })
    }
  })

  it('refuses text and other kinds of links', () => {
    for (const text of ['hello', 'WIFI:S:home;T:WPA;P:secret;;', 'javascript:alert(1)', 'data:text/html,hi', '']) {
      expect(parsePairingLink(text, ORIGIN), text).toEqual({ ok: false, reason: 'not-a-link' })
    }
  })
})
