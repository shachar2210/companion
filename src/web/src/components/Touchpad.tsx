import { useEffect, useRef } from 'react'
import type { HostConnection } from '../connection'
import type { Diagnostics } from '../diagnostics'
import { DEFAULT_GESTURE_CONFIG, TouchpadGestures } from '../gestures'
import { pointerDelta, scrollDelta } from '../pointerMath'
import type { Settings } from '../settings'

/** Gesture results that depend on UI state (drag lock); motion, scroll and zoom go straight to the connection. */
export interface TouchpadActions {
  tap: (fingers: 1 | 2, count: 1 | 2) => void
  dragStart: () => void
  dragEnd: () => void
}

interface TouchpadProps {
  connection: HostConnection
  diagnostics: Diagnostics
  settings: Settings
  actions: TouchpadActions
}

const tapWindow = (settings: Settings) => (settings.tapToDrag ? DEFAULT_GESTURE_CONFIG.doubleTapWindowMs : 0)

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
    gesturesRef.current?.configure({ doubleTapWindowMs: tapWindow(settings) })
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
          case 'zoom':
            connection.zoom(gesture.steps)
            break
          case 'tap':
            actions.tap(gesture.fingers, gesture.count)
            break
          case 'dragStart':
            actions.dragStart()
            break
          case 'dragEnd':
            actions.dragEnd()
            break
        }
      },
      { ...DEFAULT_GESTURE_CONFIG, doubleTapWindowMs: tapWindow(latest.current.settings) },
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
      gestures.down(e.pointerId, e.clientX, e.clientY, e.timeStamp)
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
    for (const type of safariGestures) element.addEventListener(type, suppress)
    return () => {
      element.removeEventListener('pointerdown', down)
      element.removeEventListener('pointermove', move)
      element.removeEventListener('pointerup', up)
      element.removeEventListener('pointercancel', cancel)
      element.removeEventListener('lostpointercapture', lost)
      element.removeEventListener('contextmenu', suppress)
      for (const type of safariGestures) element.removeEventListener(type, suppress)
      if (timer) clearTimeout(timer)
      gestures.cancel()
      gesturesRef.current = null
    }
  }, [connection, diagnostics])

  return (
    <div ref={surface} className="touchpad" role="application" aria-label="Touchpad">
      <p className="touchpad-hint" aria-hidden="true">
        Move with one finger · Tap to click
        {settings.tapToDrag && (
          <>
            <br />
            Tap, then touch and move to drag
          </>
        )}
        <br />
        Two-finger tap to right-click · Two fingers to scroll
        <br />
        Pinch to zoom
      </p>
    </div>
  )
}
