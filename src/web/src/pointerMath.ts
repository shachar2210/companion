import type { Settings } from './settings'

// Finger speeds (CSS px per ms) between which acceleration ramps from none to full.
const SLOW_SPEED = 0.2
const FAST_SPEED = 1.6

/**
 * Converts one-finger travel on the touchpad into pointer units. Slow movements map linearly for
 * precise aiming; faster ones gain up to (1 + acceleration)x so the cursor can cross the screen.
 * Note that Windows may apply its own acceleration on top ("Enhance pointer precision").
 */
export function pointerDelta(
  dx: number,
  dy: number,
  dtMs: number,
  settings: Pick<Settings, 'pointerSpeed' | 'acceleration'>,
): { dx: number; dy: number } {
  const dt = Math.min(Math.max(dtMs, 4), 50)
  const speed = Math.hypot(dx, dy) / dt
  const ramp = Math.min(Math.max((speed - SLOW_SPEED) / (FAST_SPEED - SLOW_SPEED), 0), 1)
  const gain = settings.pointerSpeed * (1 + settings.acceleration * ramp)
  return { dx: dx * gain, dy: dy * gain }
}

/**
 * Converts two-finger travel (CSS px) into wheel units for the protocol, where positive dy scrolls
 * towards the end of the content. With natural scrolling the content follows the fingers.
 */
export function scrollDelta(
  dx: number,
  dy: number,
  settings: Pick<Settings, 'scrollSpeed' | 'naturalScroll'>,
): { dx: number; dy: number } {
  const direction = settings.naturalScroll ? -1 : 1
  return { dx: dx * settings.scrollSpeed * direction, dy: dy * settings.scrollSpeed * direction }
}
