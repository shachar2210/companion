// Pairing from inside the app (M1.3): the code typed from the PC screen, and the QR code read by the
// app's own camera view instead of the iPhone's Camera app (which would open Safari, whose storage the
// Home Screen app doesn't share). Pure, so both are tested without a camera or a host.

import { PAIRING_CODE_DIGITS } from './protocol'

/** The single-use token in a pairing link: base64url, as the host issues it (16 random bytes). */
const TOKEN = /^[A-Za-z0-9_-]{16,64}$/

/**
 * The digits of a typed pairing code, or null unless there are exactly PAIRING_CODE_DIGITS of them.
 * Spaces and dashes are ignored, since the PC shows the code in two groups ("4821 0937").
 */
export function parsePairingCode(input: string): string | null {
  const digits = input.replace(/[\s-]/g, '')
  return digits.length === PAIRING_CODE_DIGITS && /^[0-9]+$/.test(digits) ? digits : null
}

/** Shows typed digits in the PC's grouping while they are entered: "4821 09". Non-digits are dropped. */
export function formatPairingCode(input: string): string {
  const digits = input.replace(/[^0-9]/g, '').slice(0, PAIRING_CODE_DIGITS)
  return digits.length > 4 ? `${digits.slice(0, 4)} ${digits.slice(4)}` : digits
}

export type ScanResult =
  | { ok: true; token: string }
  /** Not a link at all (some other QR code). */
  | { ok: false; reason: 'not-a-link' }
  /** A link to a different address: another PC, or this PC under an old address. */
  | { ok: false; reason: 'other-pc' }
  /** This PC's address, but not a pairing link. */
  | { ok: false; reason: 'not-pairing' }

/**
 * Reads a scanned QR code. Only this app's own pairing link counts: the same origin (scheme, host
 * and port) as the page, the root path, no query, and a `#pair=` fragment holding a well-formed
 * token. Whether the token is still valid (single use, expiry) only the PC knows; it answers when
 * the app pairs with it.
 */
export function parsePairingLink(text: string, origin: string): ScanResult {
  let url: URL
  try {
    url = new URL(text.trim())
  } catch {
    return { ok: false, reason: 'not-a-link' }
  }
  if (url.protocol !== 'https:' && url.protocol !== 'http:') return { ok: false, reason: 'not-a-link' }
  if (url.origin !== origin) return { ok: false, reason: 'other-pc' }
  const match = /^#pair=(.+)$/.exec(url.hash)
  if (url.pathname !== '/' || url.search !== '' || url.username !== '' || url.password !== '' || !match || !TOKEN.test(match[1]!)) {
    return { ok: false, reason: 'not-pairing' }
  }
  return { ok: true, token: match[1]! }
}
