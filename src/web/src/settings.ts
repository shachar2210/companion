import { LIVE_QUALITIES, SCREEN_AUTO_REFRESH_RATES } from './protocol'

/**
 * How a tap followed by a touch-and-move behaves (see docs/gestures.md):
 * - instant: taps click immediately; a tap-drag clicks first, then drags (the PC keeps that press
 *   from becoming a double click).
 * - exact: a tap-drag starts exactly where you tapped, without a click; single taps click after ~0.2 s.
 * - off: taps click immediately; no tap-drag (use Drag lock or the Left button).
 */
export type TapDragMode = 'instant' | 'exact' | 'off'

export type ScrollZoneSide = 'off' | 'left' | 'right'

/** Where the mouse buttons are: a compact group in the dock (M1.3), the full-width row (M0), or none. */
export type MouseButtonsSetting = 'compact' | 'large' | 'hidden'

export interface Settings {
  /** Pointer units per CSS pixel of finger travel at low speed. */
  pointerSpeed: number
  /** Extra gain at high finger speed: 0 = none, 1 = up to 2x, 3 = up to 4x. */
  acceleration: number
  /** Wheel units per CSS pixel of two-finger travel (120 units = one wheel notch). */
  scrollSpeed: number
  /** Content follows the fingers, as on iOS. */
  naturalScroll: boolean
  tapDrag: TapDragMode
  /** Optional strip along one edge of the pad where one finger scrolls vertically. */
  scrollZone: ScrollZoneSide
  /** Strip width in CSS pixels. */
  scrollZoneWidth: number
  /** Wheel units per CSS pixel of finger travel in the strip. */
  scrollZoneSpeed: number
  mouseButtons: MouseButtonsSetting
  /**
   * The round trip in the status bar (M1.3: off by default, a developer detail; it was `showLatency`,
   * on by default, which is deliberately not carried over).
   */
  latencyInStatusBar: boolean
  /** Freeze diagnostics (pings 4x per second while on). */
  diagnostics: boolean
  /** M2.1: Screen Preview shows a touchpad beside or under the picture (the preview's own toggle). */
  screenTouchpad: boolean
  /** M2.1: Auto Refresh's pictures a second (the preview's own choice): 1 (the default), 2 or 4. */
  screenAutoRate: (typeof SCREEN_AUTO_REFRESH_RATES)[number]
  /** M2.2: taps on the picture do nothing on the PC (the preview's eye button); off by default: a tap clicks. */
  screenViewOnly: boolean
  /** M2.2: Live video's quality. */
  screenLiveQuality: (typeof LIVE_QUALITIES)[number]
}

export const DEFAULT_SETTINGS: Settings = {
  pointerSpeed: 1.5,
  acceleration: 1,
  scrollSpeed: 2.5,
  naturalScroll: true,
  tapDrag: 'instant',
  scrollZone: 'off',
  scrollZoneWidth: 40,
  scrollZoneSpeed: 2.5,
  mouseButtons: 'compact',
  latencyInStatusBar: false,
  diagnostics: false,
  screenTouchpad: true,
  screenAutoRate: 1,
  screenViewOnly: false,
  screenLiveQuality: '720p',
}

export const SETTING_RANGES = {
  pointerSpeed: { min: 0.5, max: 4, step: 0.1 },
  acceleration: { min: 0, max: 3, step: 0.1 },
  scrollSpeed: { min: 0.5, max: 6, step: 0.1 },
  scrollZoneWidth: { min: 24, max: 72, step: 4 },
  scrollZoneSpeed: { min: 0.5, max: 6, step: 0.1 },
} as const

const TAP_DRAG_MODES: readonly TapDragMode[] = ['instant', 'exact', 'off']
const SCROLL_ZONE_SIDES: readonly ScrollZoneSide[] = ['off', 'left', 'right']
const MOUSE_BUTTONS: readonly MouseButtonsSetting[] = ['compact', 'large', 'hidden']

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
    tapDrag: oneOf(v.tapDrag, TAP_DRAG_MODES) ?? migrateTapToDrag(v.tapToDrag),
    scrollZone: oneOf(v.scrollZone, SCROLL_ZONE_SIDES) ?? DEFAULT_SETTINGS.scrollZone,
    scrollZoneWidth: inRange(v.scrollZoneWidth, SETTING_RANGES.scrollZoneWidth, DEFAULT_SETTINGS.scrollZoneWidth),
    scrollZoneSpeed: inRange(v.scrollZoneSpeed, SETTING_RANGES.scrollZoneSpeed, DEFAULT_SETTINGS.scrollZoneSpeed),
    mouseButtons: oneOf(v.mouseButtons, MOUSE_BUTTONS) ?? DEFAULT_SETTINGS.mouseButtons,
    latencyInStatusBar: typeof v.latencyInStatusBar === 'boolean' ? v.latencyInStatusBar : DEFAULT_SETTINGS.latencyInStatusBar,
    diagnostics: typeof v.diagnostics === 'boolean' ? v.diagnostics : DEFAULT_SETTINGS.diagnostics,
    screenTouchpad: typeof v.screenTouchpad === 'boolean' ? v.screenTouchpad : DEFAULT_SETTINGS.screenTouchpad,
    screenAutoRate: oneOf(v.screenAutoRate, SCREEN_AUTO_REFRESH_RATES) ?? DEFAULT_SETTINGS.screenAutoRate,
    screenViewOnly: typeof v.screenViewOnly === 'boolean' ? v.screenViewOnly : DEFAULT_SETTINGS.screenViewOnly,
    screenLiveQuality: oneOf(v.screenLiveQuality, LIVE_QUALITIES) ?? DEFAULT_SETTINGS.screenLiveQuality,
  }
}

/** M0.5 stored a boolean "tapToDrag"; on meant the delayed-click behavior, now superseded by instant clicks. */
function migrateTapToDrag(value: unknown): TapDragMode {
  return value === false ? 'off' : DEFAULT_SETTINGS.tapDrag
}

function oneOf<T extends string | number>(value: unknown, allowed: readonly T[]): T | undefined {
  return allowed.find((a) => a === value)
}

function inRange(value: unknown, range: { min: number; max: number }, fallback: number): number {
  return typeof value === 'number' && Number.isFinite(value) ? Math.min(Math.max(value, range.min), range.max) : fallback
}
