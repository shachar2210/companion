export interface GestureConfig {
  /** Longest touch that still counts as a tap. */
  tapMaxMs: number
  /** Finger travel allowed during a one-finger tap. */
  tapSlopPx: number
  /** Per-finger travel allowed during a two-finger tap before it becomes a scroll. */
  twoFingerSlopPx: number
}

export const DEFAULT_GESTURE_CONFIG: GestureConfig = { tapMaxMs: 220, tapSlopPx: 8, twoFingerSlopPx: 12 }

export type Gesture =
  | { type: 'move'; dx: number; dy: number; dtMs: number }
  | { type: 'scroll'; dx: number; dy: number }
  | { type: 'tap'; fingers: 1 | 2 }

type Mode =
  | 'idle'
  | 'one-pending' // One finger down; could still be a tap. Motion is buffered, not lost.
  | 'one-moving'
  | 'two-pending' // Two fingers down; could be a two-finger tap or the start of a scroll.
  | 'two-lifting' // One finger of a two-finger tap lifted; waiting for the other.
  | 'two-scrolling'
  | 'inert' // Ignore everything until all fingers lift (after a scroll, or with 3+ fingers).

interface Finger {
  x: number
  y: number
  startX: number
  startY: number
  lastT: number
}

/**
 * Turns raw pointer events (CSS px, ms) into touchpad gestures. Pure and DOM-free so it can be
 * unit-tested; the Touchpad component feeds it pointer events.
 *
 * - One finger: tap = left click; drag = pointer motion. Motion during a possible tap is buffered
 *   and sent as soon as the finger leaves the tap slop or tap window, so taps do not nudge the
 *   cursor and slow, precise movements are never lost.
 * - Two fingers: tap = right click; drag = scroll, locked to the dominant axis.
 * - Lifting one finger after a scroll does not move the pointer; cancel discards the gesture.
 */
export class TouchpadGestures {
  private readonly emit: (gesture: Gesture) => void
  private readonly config: GestureConfig
  private readonly fingers = new Map<number, Finger>()
  private mode: Mode = 'idle'
  private windowStart = 0
  private buffered = { dx: 0, dy: 0 }
  private twoFingerStart = { x: 0, y: 0 }
  private lastCentroid = { x: 0, y: 0 }
  private scrollAxis: 'x' | 'y' = 'y'
  private twoFingerTapEligible = false

  constructor(emit: (gesture: Gesture) => void, config: GestureConfig = DEFAULT_GESTURE_CONFIG) {
    this.emit = emit
    this.config = config
  }

  down(id: number, x: number, y: number, t: number): void {
    if (this.fingers.has(id)) return
    this.fingers.set(id, { x, y, startX: x, startY: y, lastT: t })

    if (this.fingers.size === 1) {
      this.mode = 'one-pending'
      this.windowStart = t
      this.buffered = { dx: 0, dy: 0 }
    } else if (this.fingers.size === 2) {
      // Motion buffered so far was the start of a two-finger gesture, not pointing: drop it.
      this.twoFingerTapEligible = this.mode === 'one-pending' && t - this.windowStart <= this.config.tapMaxMs
      this.mode = 'two-pending'
      this.windowStart = t
      for (const finger of this.fingers.values()) {
        finger.startX = finger.x
        finger.startY = finger.y
      }
      this.twoFingerStart = this.lastCentroid = this.centroid()
    } else {
      this.mode = 'inert'
    }
  }

  move(id: number, x: number, y: number, t: number): void {
    const finger = this.fingers.get(id)
    if (!finger) return
    const dx = x - finger.x
    const dy = y - finger.y
    const dtMs = t - finger.lastT
    finger.x = x
    finger.y = y
    finger.lastT = t
    if (dx === 0 && dy === 0) return

    switch (this.mode) {
      case 'one-pending': {
        this.buffered.dx += dx
        this.buffered.dy += dy
        const travelled = Math.hypot(finger.x - finger.startX, finger.y - finger.startY)
        if (travelled > this.config.tapSlopPx || t - this.windowStart > this.config.tapMaxMs) {
          this.mode = 'one-moving'
          this.flushBuffered(t)
        }
        break
      }
      case 'one-moving':
        this.emit({ type: 'move', dx, dy, dtMs })
        break
      case 'two-pending': {
        const moved = [...this.fingers.values()].some(
          (f) => Math.hypot(f.x - f.startX, f.y - f.startY) > this.config.twoFingerSlopPx,
        )
        if (!moved) break
        const centroid = this.centroid()
        const total = { dx: centroid.x - this.twoFingerStart.x, dy: centroid.y - this.twoFingerStart.y }
        this.mode = 'two-scrolling'
        this.scrollAxis = Math.abs(total.dy) >= Math.abs(total.dx) ? 'y' : 'x'
        this.lastCentroid = centroid
        this.emitScroll(total.dx, total.dy)
        break
      }
      case 'two-scrolling': {
        const centroid = this.centroid()
        this.emitScroll(centroid.x - this.lastCentroid.x, centroid.y - this.lastCentroid.y)
        this.lastCentroid = centroid
        break
      }
      case 'two-lifting':
        if (Math.hypot(finger.x - finger.startX, finger.y - finger.startY) > this.config.twoFingerSlopPx) {
          this.mode = 'inert'
        }
        break
      default:
        break
    }
  }

  up(id: number, x: number, y: number, t: number): void {
    if (!this.fingers.has(id)) return
    this.move(id, x, y, t)
    this.fingers.delete(id)

    switch (this.mode) {
      case 'one-pending':
        if (t - this.windowStart <= this.config.tapMaxMs) this.emit({ type: 'tap', fingers: 1 })
        else this.flushBuffered(t)
        break
      case 'two-pending':
        this.mode = this.twoFingerTapEligible && t - this.windowStart <= this.config.tapMaxMs ? 'two-lifting' : 'inert'
        break
      case 'two-lifting':
        if (t - this.windowStart <= this.config.tapMaxMs * 1.5) this.emit({ type: 'tap', fingers: 2 })
        break
      case 'two-scrolling':
        this.mode = 'inert'
        break
      default:
        break
    }

    if (this.fingers.size === 0) this.reset()
  }

  /** The browser took the touches away (pointercancel): discard the gesture without emitting anything. */
  cancel(): void {
    this.reset()
  }

  /** Pointer capture was lost without a pointerup for a finger we still track: treat it as a cancel. */
  lost(id: number): void {
    if (this.fingers.has(id)) this.reset()
  }

  private flushBuffered(t: number): void {
    const { dx, dy } = this.buffered
    this.buffered = { dx: 0, dy: 0 }
    if (dx !== 0 || dy !== 0) this.emit({ type: 'move', dx, dy, dtMs: Math.max(t - this.windowStart, 1) })
  }

  private emitScroll(dx: number, dy: number): void {
    const scroll = this.scrollAxis === 'y' ? { dx: 0, dy } : { dx, dy: 0 }
    if (scroll.dx !== 0 || scroll.dy !== 0) this.emit({ type: 'scroll', ...scroll })
  }

  private centroid(): { x: number; y: number } {
    let x = 0
    let y = 0
    for (const finger of this.fingers.values()) {
      x += finger.x
      y += finger.y
    }
    return { x: x / this.fingers.size, y: y / this.fingers.size }
  }

  private reset(): void {
    this.fingers.clear()
    this.mode = 'idle'
    this.buffered = { dx: 0, dy: 0 }
    this.twoFingerTapEligible = false
  }
}
