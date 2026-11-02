/**
 * Reads the single-use pairing token from the QR code URL (`#pair=...`) and removes it from the
 * address bar and the current history entry, so it is not bookmarked, shared or reused.
 */
export function takePairingToken(
  location: Pick<Location, 'hash' | 'pathname' | 'search'>,
  history: Pick<History, 'replaceState'>,
): string | null {
  if (!location.hash.startsWith('#pair=')) return null
  const match = /^#pair=([A-Za-z0-9_-]{16,64})$/.exec(location.hash)
  history.replaceState(null, '', location.pathname + location.search)
  return match?.[1] ?? null
}

/** A readable default name for the PC's approval prompt. iPadOS reports itself as a Mac; touch support tells them apart. */
export function deviceNameFromUserAgent(userAgent: string, maxTouchPoints = 0): string {
  if (/iPhone/.test(userAgent)) return 'iPhone'
  if (/iPad/.test(userAgent) || (/Macintosh/.test(userAgent) && maxTouchPoints > 1)) return 'iPad'
  if (/Android/.test(userAgent)) return 'Android phone'
  if (/Macintosh/.test(userAgent)) return 'Mac'
  if (/Windows/.test(userAgent)) return 'Windows browser'
  return 'Phone browser'
}
