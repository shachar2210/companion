import { useEffect, useRef, type CSSProperties } from 'react'
import type { HostConnection } from '../connection'
import type { Diagnostics } from '../diagnostics'
import { DEFAULT_GESTURE_CONFIG, TouchpadGestures, type GestureConfig } from '../gestures'
import { pointerDelta, scrollDelta } from '../pointerMath'
import type { Settings } from '../settings'

/** Gesture results that depend on UI state (drag lock); motion, scroll and zoom go straight to the connection. */
export interface TouchpadActions {
  tap: (fingers: 1 | 2, count: 1 | 2) => void
  dragStart: (dx: number, dy: number) => void
  dragEnd: () => void
}

interface TouchpadProps {
  connection: HostConnection
  diagnostics: Diagnostics
  settings: Settings
  actions: TouchpadActions
}

/** Recognizer settings for the chosen tap-and-drag mode (see settings.ts). */
const tapConfig = ({ tapDrag }: Settings): Pick<GestureConfig, 'doubleTapWindowMs' | 'deferClicks'> => ({
  doubleTapWindowMs: tapDrag === 'off' ? 0 : DEFAULT_GESTURE_CONFIG.doubleTapWindowMs,
  deferClicks: tapDrag === 'exact',
})

/** Whether a touch at clientX starts inside the edge scroll zone. */
function inScrollZone(element: HTMLElement, clientX: number, settings: Settings): boolean {
  if (settings.scrollZone === 'off') return false
  const pad = element.getBoundingClientRect()
  return settings.scrollZone === 'right'
    ? clientX >= pad.right - settings.scrollZoneWidth
    : clientX <= pad.left + settings.scrollZoneWidth
}

/**
 * The touch surface. `touch-action: none` (in CSS) applies to this element only, so the browser
 * does not scroll or zoom while it is in use but the rest of the page stays accessible. Native
 * listeners keep pointer handling off React's render path.
 */
export function Touchpad({ connection, diagnostics, settings, actions }: TouchpadProps) {
  const surface = useRef<HTMLDivElement>(null)
  const gesturesRef = useRef<TouchpadGestures | null>(null)
  const latest = useRef({ settings, actions })

  useEffect(() => {
    latest.current = { settings, actions }
  })

  useEffect(() => {
    gesturesRef.current?.configure(tapConfig(settings))
  }, [settings])

  useEffect(() => {
    const element = surface.current
    if (!element) return

    const gestures = new TouchpadGestures(
      (gesture) => {
        const { settings, actions } = latest.current
        switch (gesture.type) {
          case 'move': {
            const d = pointerDelta(gesture.dx, gesture.dy, gesture.dtMs, settings)
            connection.move(d.dx, d.dy)
            break
          }
          case 'scroll': {
            const d = scrollDelta(gesture.dx, gesture.dy, settings)
            connection.scroll(d.dx, d.dy)
            break
          }
          case 'zoneScroll': {
            const d = scrollDelta(0, gesture.dy, { scrollSpeed: settings.scrollZoneSpeed, naturalScroll: settings.naturalScroll })
            connection.scroll(0, d.dy)
            break
          }
          case 'zoom':
            connection.zoom(gesture.steps)
            break
          case 'tap':
            actions.tap(gesture.fingers, gesture.count)
            break
          case 'dragStart':
            actions.dragStart(gesture.dx, gesture.dy)
            break
          case 'dragEnd':
            actions.dragEnd()
            break
        }
      },
      { ...DEFAULT_GESTURE_CONFIG, ...tapConfig(latest.current.settings) },
    )
    gesturesRef.current = gestures

    // The recognizer runs on event time (PointerEvent.timeStamp). A waiting tap's deadline becomes a
    // timer through the offset to performance.now() seen at the last event, whatever the time base.
    let offset = 0
    let timer: ReturnType<typeof setTimeout> | null = null
    const eventNow = () => performance.now() - offset
    const schedule = () => {
      if (timer) clearTimeout(timer)
      timer = null
      const deadline = gestures.deadline
      if (deadline === null) return
      timer = setTimeout(() => {
        gestures.tick(eventNow())
        schedule()
      }, Math.max(0, deadline - eventNow()))
    }
    const sync = (e: PointerEvent) => {
      offset = performance.now() - e.timeStamp
      // On a shared time base, the offset is how late the page handled the event (main-thread stall).
      if (diagnostics.isEnabled && offset >= 0 && offset < 10_000) diagnostics.recordInputDelay(offset)
    }

    const down = (e: PointerEvent) => {
      if (e.pointerType === 'mouse' && e.button !== 0) return
      e.preventDefault()
      sync(e)
      element.setPointerCapture(e.pointerId)
      gestures.down(e.pointerId, e.clientX, e.clientY, e.timeStamp, inScrollZone(element, e.clientX, latest.current.settings))
      schedule()
    }
    const move = (e: PointerEvent) => {
      sync(e)
      gestures.move(e.pointerId, e.clientX, e.clientY, e.timeStamp)
    }
    const up = (e: PointerEvent) => {
      sync(e)
      gestures.up(e.pointerId, e.clientX, e.clientY, e.timeStamp)
      schedule()
    }
    const cancel = () => {
      gestures.cancel()
      schedule()
    }
    const lost = (e: PointerEvent) => {
      gestures.lost(e.pointerId)
      schedule()
    }
    const suppress = (e: Event) => e.preventDefault()
    // Safari's own pinch-zoom events: the pad's pinch is ours, never the page's.
    const safariGestures = ['gesturestart', 'gesturechange', 'gestureend']

    element.addEventListener('pointerdown', down)
    element.addEventListener('pointermove', move)
    element.addEventListener('pointerup', up)
    element.addEventListener('pointercancel', cancel)
    element.addEventListener('lostpointercapture', lost)
    element.addEventListener('contextmenu', suppress)
    // After a tap, iOS emulates a mouse: a press and a click once the finger lifts. The press's default
    // takes the focus from the keyboard's text field (S2b: a tap closed the keyboard; moves, two-finger
    // touches and a long press didn't). The pad never uses mouse or click events, so cancelling both
    // changes nothing else: touchend's default is that emulation, mousedown's the focus change (the key
    // strip keeps the focus the same way). Pointer events, and so the gestures, are unaffected.
    element.addEventListener('touchend', suppress, { passive: false })
    element.addEventListener('mousedown', suppress)
    for (const type of safariGestures) element.addEventListener(type, suppress)
    return () => {
      element.removeEventListener('pointerdown', down)
      element.removeEventListener('pointermove', move)
      element.removeEventListener('pointerup', up)
      element.removeEventListener('pointercancel', cancel)
      element.removeEventListener('lostpointercapture', lost)
      element.removeEventListener('contextmenu', suppress)
      element.removeEventListener('touchend', suppress)
      element.removeEventListener('mousedown', suppress)
      for (const type of safariGestures) element.removeEventListener(type, suppress)
      if (timer) clearTimeout(timer)
      gestures.cancel()
      gesturesRef.current = null
    }
  }, [connection, diagnostics])

  const zone = settings.scrollZone
  return (
    <div
      ref={surface}
      className="touchpad"
      role="application"
      aria-label="Touchpad"
      data-scroll-zone={zone}
      style={{ '--scroll-zone-width': `${settings.scrollZoneWidth}px` } as CSSProperties}
    >
      {zone !== 'off' && (
        // Visual only: touches are routed by position, so the strip never blocks the pad's own gestures.
        <div className="scroll-zone" data-side={zone} aria-hidden="true">
          <span className="scroll-zone-grip" />
        </div>
      )}
      <p className="touchpad-hint" aria-hidden="true">
        Move with one finger · Tap to click
        {settings.tapDrag !== 'off' && (
          <>
            <br />
            Tap, then touch and move to drag
          </>
        )}
        <br />
        Two-finger tap to right-click · Two fingers to scroll
        <br />
        Pinch to zoom{zone !== 'off' && ' · Slide the edge strip to scroll'}
      </p>
    </div>
  )
}
