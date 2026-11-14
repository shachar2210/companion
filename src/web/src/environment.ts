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

/** How the page reached the host: encrypted HTTPS, or the unencrypted development transport. */
export function transport(protocol: string): { secure: boolean; badge: string; description: string } {
  return protocol === 'https:'
    ? { secure: true, badge: 'HTTPS', description: 'Encrypted connection (HTTPS) on your local network.' }
    : {
        secure: false,
        badge: 'DEV · HTTP',
        description: 'Development build: traffic is unencrypted HTTP on your local network. Use only on a network you trust.',
      }
}

/** Running as an installed Home Screen app (standalone), not in a browser tab. */
export function isStandalone(win: Pick<Window, 'matchMedia'> & { navigator: Navigator & { standalone?: boolean } }): boolean {
  return win.navigator.standalone === true || win.matchMedia?.('(display-mode: standalone)').matches === true
}

/**
 * The name the PC shows for this app in its approval prompt and device list: the device, and where the
 * app runs, because Safari and the Home Screen app keep separate storage and so pair separately
 * ("iPhone · Home Screen", "iPhone · Safari"). No fingerprinting: only what the user agent says.
 */
export function deviceName(userAgent: string, maxTouchPoints: number, standalone: boolean): string {
  const device = deviceNameFromUserAgent(userAgent, maxTouchPoints)
  if (standalone) return `${device} · Home Screen`
  const browser = /CriOS|Chrome\//.test(userAgent) ? 'Chrome' : /FxiOS|Firefox\//.test(userAgent) ? 'Firefox' : /Safari\//.test(userAgent) ? 'Safari' : 'browser'
  return `${device} · ${browser}`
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

/**
 * Reached by a public name (Trusted HTTPS), not by an IP address (the development transport) or this PC's .local name
 * (Local HTTPS, found on the Wi-Fi itself, M1.9): only then can DNS filtering be the problem.
 */
export function usesDns(hostname: string): boolean {
  return hostname !== '' && hostname !== 'localhost' && !/^[\d.]+$/.test(hostname) && !hostname.includes(':') && !hostname.startsWith('[') && !usesLocalName(hostname)
}

/**
 * M1.9: guide to the Home Screen app before pairing. Only an iPhone or iPad in a browser (not the Home Screen app),
 * over HTTPS: the Home Screen app keeps its own storage, so a pairing made in Safari wouldn't carry over to it.
 */
export function homeScreenFirst(protocol: string, userAgent: string, maxTouchPoints: number, standalone: boolean): boolean {
  if (protocol !== 'https:' || standalone) return false
  const device = deviceNameFromUserAgent(userAgent, maxTouchPoints)
  return device === 'iPhone' || device === 'iPad'
}

/** Reached by the PC's .local name (Local HTTPS, M1.9): the Wi-Fi finds the PC, and this iPhone trusts its certificate by hand. */
export function usesLocalName(hostname: string): boolean {
  return /^[a-z0-9-]+\.local\.?$/i.test(hostname)
}
