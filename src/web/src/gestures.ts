export interface GestureConfig {
  /** Longest touch that still counts as a tap. */
  tapMaxMs: number
  /** Finger travel allowed during a one-finger tap. */
  tapSlopPx: number
  /** Per-finger travel allowed during a two-finger tap before the gesture becomes a scroll or a pinch. */
  twoFingerSlopPx: number
  /**
   * Double-tap-and-drag: after a tap, wait this long for a second touch before clicking. 0 turns
   * tap-drag off, and taps click immediately.
   */
  doubleTapWindowMs: number
  /** A second touch must land this close to the tap to continue it (a double tap or a drag). */
  doubleTapRadiusPx: number
  /** Finger-spread ratio for one zoom step: 1.2 = fingers 20% further apart. */
  pinchStepRatio: number
}

export const DEFAULT_GESTURE_CONFIG: GestureConfig = {
  tapMaxMs: 220,
  tapSlopPx: 8,
  twoFingerSlopPx: 12,
  doubleTapWindowMs: 220,
  doubleTapRadiusPx: 48,
  pinchStepRatio: 1.2,
}

export type Gesture =
  | { type: 'move'; dx: number; dy: number; dtMs: number }
  | { type: 'scroll'; dx: number; dy: number }
  | { type: 'zoom'; steps: number }
  | { type: 'tap'; fingers: 1 | 2; count: 1 | 2 }
  | { type: 'dragStart' }
  | { type: 'dragEnd' }

type Mode =
  | 'idle'
  | 'one-pending' // One finger down; could still be a tap. Motion is buffered, not lost.
  | 'one-moving'
  | 'tap-waiting' // A tap happened; no finger down; waiting for a second touch before clicking.
  | 'second-pending' // Second touch after a tap: lifting = double tap, moving = drag.
  | 'dragging' // The left button is held by the gesture until the dragging finger lifts.
  | 'two-pending' // Two fingers down; could be a two-finger tap, a scroll or a pinch.
  | 'two-lifting' // One finger of a two-finger tap lifted; waiting for the other.
  | 'two-scrolling'
  | 'pinching'
  | 'inert' // Ignore everything until all fingers lift (after a scroll/pinch/drag, or with 3+ fingers).

interface Finger {
  x: number
  y: number
  startX: number
  startY: number
  lastT: number
}

// A two-finger gesture is a pinch when the fingers move apart/together clearly more than they move
// together; otherwise it is a scroll. Decided once per gesture, so a scroll never turns into a zoom.
const PINCH_DOMINANCE = 1.5

/**
 * Turns raw pointer events (CSS px, ms) into touchpad gestures. Pure and DOM-free so it can be
 * unit-tested; the Touchpad component feeds it pointer events and calls tick() at `deadline`.
 *
 * - One finger: tap = left click; drag = pointer motion. Motion during a possible tap is buffered and
 *   sent once the finger leaves the tap slop or tap window, so taps don't nudge the cursor and slow,
 *   precise movements are never lost.
 * - Double-tap-and-drag: tap, then touch again near the same spot. Lifting = double click; moving =
 *   a drag with the left button held until the finger lifts. A single tap's click therefore waits
 *   `doubleTapWindowMs` for a possible second touch. A drag must start as a single press: if the
 *   first tap had already clicked, Windows would see a double click (e.g. maximize on a title bar).
 * - Two fingers: tap = right click; parallel movement = scroll (locked to the dominant axis);
 *   spreading or pinching = zoom in whole steps.
 * - Cancel (the browser took the touches) never leaves the button held: an active drag ends.
 */
export class TouchpadGestures {
  private readonly emit: (gesture: Gesture) => void
  private config: GestureConfig
  private readonly fingers = new Map<number, Finger>()
  private mode: Mode = 'idle'
  private windowStart = 0
  private buffered = { dx: 0, dy: 0 }
  private pendingTap: { x: number; y: number; deadline: number } | null = null
  private dragFinger: number | null = null
  private twoFingerStart = { x: 0, y: 0 }
  private twoFingerSpan = 1
  private lastCentroid = { x: 0, y: 0 }
  private scrollAxis: 'x' | 'y' = 'y'
  private zoomEmitted = 0
  private twoFingerTapEligible = false

  constructor(emit: (gesture: Gesture) => void, config: GestureConfig = DEFAULT_GESTURE_CONFIG) {
    this.emit = emit
    this.config = config
  }

  /** When tick() must be called (event-time ms), or null when nothing is waiting. */
  get deadline(): number | null {
    return this.mode === 'tap-waiting' && this.pendingTap ? this.pendingTap.deadline : null
  }

  configure(changes: Partial<GestureConfig>): void {
    this.config = { ...this.config, ...changes }
    if (this.config.doubleTapWindowMs <= 0 && this.mode === 'tap-waiting') {
      this.flushPendingTap()
      this.mode = 'idle'
    }
  }

  /** Resolves a waiting tap whose double-tap window has passed: it was a single click. */
  tick(t: number): void {
    if (this.mode === 'tap-waiting' && this.pendingTap && t >= this.pendingTap.deadline) {
      this.flushPendingTap()
      this.mode = 'idle'
    }
  }

  down(id: number, x: number, y: number, t: number): void {
    this.tick(t)
    if (this.fingers.has(id)) return
    this.fingers.set(id, { x, y, startX: x, startY: y, lastT: t })
    if (this.mode === 'dragging') return // Extra fingers are ignored while dragging.

    if (this.fingers.size === 1) {
      const tap = this.pendingTap
      if (this.mode === 'tap-waiting' && tap && Math.hypot(x - tap.x, y - tap.y) <= this.config.doubleTapRadiusPx) {
        this.mode = 'second-pending'
      } else {
        this.flushPendingTap()
        this.mode = 'one-pending'
      }
      this.windowStart = t
      this.buffered = { dx: 0, dy: 0 }
    } else if (this.fingers.size === 2) {
      // A two-finger gesture: a tap that was waiting for a second touch was just a click, and motion
      // buffered so far was the start of this gesture, not pointing.
      const firstStillTapping = this.mode === 'one-pending' || this.mode === 'second-pending'
      this.flushPendingTap()
      this.twoFingerTapEligible = firstStillTapping && t - this.windowStart <= this.config.tapMaxMs
      this.mode = 'two-pending'
      this.windowStart = t
      for (const finger of this.fingers.values()) {
        finger.startX = finger.x
        finger.startY = finger.y
      }
      this.twoFingerStart = this.lastCentroid = this.centroid()
      this.twoFingerSpan = Math.max(this.span(), 1)
      this.zoomEmitted = 0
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
        if (this.travelled(finger) > this.config.tapSlopPx || t - this.windowStart > this.config.tapMaxMs) {
          this.mode = 'one-moving'
          this.flushBuffered(t)
        }
        break
      }
      case 'second-pending': {
        this.buffered.dx += dx
        this.buffered.dy += dy
        if (this.travelled(finger) > this.config.tapSlopPx) {
          // Tap, then touch and move: a drag. The press happens before the motion that triggered it.
          this.mode = 'dragging'
          this.dragFinger = id
          this.pendingTap = null
          this.emit({ type: 'dragStart' })
          this.flushBuffered(t)
        }
        break
      }
      case 'one-moving':
        this.emit({ type: 'move', dx, dy, dtMs })
        break
      case 'dragging':
        if (id === this.dragFinger) this.emit({ type: 'move', dx, dy, dtMs })
        break
      case 'two-pending': {
        if (![...this.fingers.values()].some((f) => this.travelled(f) > this.config.twoFingerSlopPx)) break
        const centroid = this.centroid()
        const shift = { dx: centroid.x - this.twoFingerStart.x, dy: centroid.y - this.twoFingerStart.y }
        if (Math.abs(this.span() - this.twoFingerSpan) >= PINCH_DOMINANCE * Math.hypot(shift.dx, shift.dy)) {
          this.mode = 'pinching'
          this.emitZoom()
        } else {
          this.mode = 'two-scrolling'
          this.scrollAxis = Math.abs(shift.dy) >= Math.abs(shift.dx) ? 'y' : 'x'
          this.lastCentroid = centroid
          this.emitScroll(shift.dx, shift.dy)
        }
        break
      }
      case 'two-scrolling': {
        const centroid = this.centroid()
        this.emitScroll(centroid.x - this.lastCentroid.x, centroid.y - this.lastCentroid.y)
        this.lastCentroid = centroid
        break
      }
      case 'pinching':
        this.emitZoom()
        break
      case 'two-lifting':
        if (this.travelled(finger) > this.config.twoFingerSlopPx) this.mode = 'inert'
        break
      default:
        break
    }
  }

  up(id: number, x: number, y: number, t: number): void {
    this.tick(t)
    if (!this.fingers.has(id)) return
    this.move(id, x, y, t)
    this.fingers.delete(id)

    switch (this.mode) {
      case 'one-pending':
        if (t - this.windowStart <= this.config.tapMaxMs) this.tapped(x, y, t)
        else this.flushBuffered(t)
        break
      case 'second-pending':
        // Tap, then touch and lift without moving: a double click.
        this.pendingTap = null
        this.emit({ type: 'tap', fingers: 1, count: 2 })
        break
      case 'dragging':
        if (id === this.dragFinger) {
          this.emit({ type: 'dragEnd' })
          this.dragFinger = null
          this.mode = 'inert'
        }
        break
      case 'two-pending':
        this.mode = this.twoFingerTapEligible && t - this.windowStart <= this.config.tapMaxMs ? 'two-lifting' : 'inert'
        break
      case 'two-lifting':
        if (t - this.windowStart <= this.config.tapMaxMs * 1.5) this.emit({ type: 'tap', fingers: 2, count: 1 })
        break
      case 'two-scrolling':
      case 'pinching':
        this.mode = 'inert'
        break
      default:
        break
    }

    if (this.fingers.size === 0 && this.mode !== 'tap-waiting') this.reset()
  }

  /**
   * The browser took the touches away (pointercancel): discard the gesture, but end an active drag
   * (never leave the button held) and keep a completed first tap's click.
   */
  cancel(): void {
    if (this.mode === 'dragging') this.emit({ type: 'dragEnd' })
    else this.flushPendingTap()
    this.reset()
  }

  /** Pointer capture was lost without a pointerup for a finger we still track: treat it as a cancel. */
  lost(id: number): void {
    if (this.fingers.has(id)) this.cancel()
  }

  private tapped(x: number, y: number, t: number): void {
    if (this.config.doubleTapWindowMs <= 0) {
      this.emit({ type: 'tap', fingers: 1, count: 1 })
      return
    }
    this.mode = 'tap-waiting'
    this.pendingTap = { x, y, deadline: t + this.config.doubleTapWindowMs }
  }

  private flushPendingTap(): void {
    if (!this.pendingTap) return
    this.pendingTap = null
    this.emit({ type: 'tap', fingers: 1, count: 1 })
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

  /**
   * Zoom level = log of the spread ratio in steps. Emits whole steps with hysteresis: the level has to
   * move a full step past the last emitted one, so jitter around a boundary cannot flicker in and out.
   */
  private emitZoom(): void {
    const level = Math.log(this.span() / this.twoFingerSpan) / Math.log(this.config.pinchStepRatio)
    let steps = 0
    if (level >= this.zoomEmitted + 1) steps = Math.floor(level - this.zoomEmitted)
    else if (level <= this.zoomEmitted - 1) steps = Math.ceil(level - this.zoomEmitted)
    if (steps === 0) return
    this.zoomEmitted += steps
    this.emit({ type: 'zoom', steps })
  }

  private travelled(finger: Finger): number {
    return Math.hypot(finger.x - finger.startX, finger.y - finger.startY)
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

  private span(): number {
    const [a, b] = [...this.fingers.values()]
    return a && b ? Math.hypot(a.x - b.x, a.y - b.y) : 0
  }

  private reset(): void {
    this.fingers.clear()
    this.mode = 'idle'
    this.buffered = { dx: 0, dy: 0 }
    this.pendingTap = null
    this.dragFinger = null
    this.twoFingerTapEligible = false
    this.zoomEmitted = 0
  }
}
