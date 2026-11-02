export interface Settings {
  /** Pointer units per CSS pixel of finger travel at low speed. */
  pointerSpeed: number
  /** Extra gain at high finger speed: 0 = none, 1 = up to 2x, 3 = up to 4x. */
  acceleration: number
  /** Wheel units per CSS pixel of two-finger travel (120 units = one wheel notch). */
  scrollSpeed: number
  /** Content follows the fingers, as on iOS. */
  naturalScroll: boolean
  /** Tap, then touch again and move to drag. Single-tap clicks then wait briefly for a second touch. */
  tapToDrag: boolean
  showLatency: boolean
  /** Freeze diagnostics (pings 4x per second while on). */
  diagnostics: boolean
}

export const DEFAULT_SETTINGS: Settings = {
  pointerSpeed: 1.5,
  acceleration: 1,
  scrollSpeed: 2.5,
  naturalScroll: true,
  tapToDrag: true,
  showLatency: true,
  diagnostics: false,
}

export const SETTING_RANGES = {
  pointerSpeed: { min: 0.5, max: 4, step: 0.1 },
  acceleration: { min: 0, max: 3, step: 0.1 },
  scrollSpeed: { min: 0.5, max: 6, step: 0.1 },
} as const

const KEY = 'companion.settings.v1'

/** Settings are per phone (this browser's storage for the host's origin). */
export function loadSettings(): Settings {
  try {
    const raw = globalThis.localStorage?.getItem(KEY)
    return raw ? sanitize(JSON.parse(raw)) : DEFAULT_SETTINGS
  } catch {
    return DEFAULT_SETTINGS
  }
}

export function saveSettings(settings: Settings): void {
  try {
    globalThis.localStorage?.setItem(KEY, JSON.stringify(settings))
  } catch {
    // Not persisted; still applies for this session.
  }
}

export function sanitize(value: unknown): Settings {
  const v = (typeof value === 'object' && value !== null ? value : {}) as Record<string, unknown>
  return {
    pointerSpeed: inRange(v.pointerSpeed, SETTING_RANGES.pointerSpeed, DEFAULT_SETTINGS.pointerSpeed),
    acceleration: inRange(v.acceleration, SETTING_RANGES.acceleration, DEFAULT_SETTINGS.acceleration),
    scrollSpeed: inRange(v.scrollSpeed, SETTING_RANGES.scrollSpeed, DEFAULT_SETTINGS.scrollSpeed),
    naturalScroll: typeof v.naturalScroll === 'boolean' ? v.naturalScroll : DEFAULT_SETTINGS.naturalScroll,
    tapToDrag: typeof v.tapToDrag === 'boolean' ? v.tapToDrag : DEFAULT_SETTINGS.tapToDrag,
    showLatency: typeof v.showLatency === 'boolean' ? v.showLatency : DEFAULT_SETTINGS.showLatency,
    diagnostics: typeof v.diagnostics === 'boolean' ? v.diagnostics : DEFAULT_SETTINGS.diagnostics,
  }
}

function inRange(value: unknown, range: { min: number; max: number }, fallback: number): number {
  return typeof value === 'number' && Number.isFinite(value) ? Math.min(Math.max(value, range.min), range.max) : fallback
}
