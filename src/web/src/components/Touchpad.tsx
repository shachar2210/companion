import { useEffect, useRef } from 'react'
import type { HostConnection } from '../connection'
import { TouchpadGestures } from '../gestures'
import { pointerDelta, scrollDelta } from '../pointerMath'
import type { Settings } from '../settings'

interface TouchpadProps {
  connection: HostConnection
  settings: Settings
  onTap: (fingers: 1 | 2) => void
}

/**
 * The touch surface. `touch-action: none` (in CSS) applies to this element only, so the browser
 * does not scroll or zoom while it is in use but the rest of the page stays accessible. Native
 * listeners keep pointer handling off React's render path.
 */
export function Touchpad({ connection, settings, onTap }: TouchpadProps) {
  const surface = useRef<HTMLDivElement>(null)
  const latest = useRef({ settings, onTap })

  useEffect(() => {
    latest.current = { settings, onTap }
  })

  useEffect(() => {
    const element = surface.current
    if (!element) return

    const gestures = new TouchpadGestures((gesture) => {
      const { settings, onTap } = latest.current
      if (gesture.type === 'move') {
        const d = pointerDelta(gesture.dx, gesture.dy, gesture.dtMs, settings)
        connection.move(d.dx, d.dy)
      } else if (gesture.type === 'scroll') {
        const d = scrollDelta(gesture.dx, gesture.dy, settings)
        connection.scroll(d.dx, d.dy)
      } else {
        onTap(gesture.fingers)
      }
    })

    const down = (e: PointerEvent) => {
      if (e.pointerType === 'mouse' && e.button !== 0) return
      e.preventDefault()
      element.setPointerCapture(e.pointerId)
      gestures.down(e.pointerId, e.clientX, e.clientY, e.timeStamp)
    }
    const move = (e: PointerEvent) => gestures.move(e.pointerId, e.clientX, e.clientY, e.timeStamp)
    const up = (e: PointerEvent) => gestures.up(e.pointerId, e.clientX, e.clientY, e.timeStamp)
    const cancel = () => gestures.cancel()
    const lost = (e: PointerEvent) => gestures.lost(e.pointerId)
    const suppress = (e: Event) => e.preventDefault()

    element.addEventListener('pointerdown', down)
    element.addEventListener('pointermove', move)
    element.addEventListener('pointerup', up)
    element.addEventListener('pointercancel', cancel)
    element.addEventListener('lostpointercapture', lost)
    element.addEventListener('contextmenu', suppress)
    return () => {
      element.removeEventListener('pointerdown', down)
      element.removeEventListener('pointermove', move)
      element.removeEventListener('pointerup', up)
      element.removeEventListener('pointercancel', cancel)
      element.removeEventListener('lostpointercapture', lost)
      element.removeEventListener('contextmenu', suppress)
      gestures.cancel()
    }
  }, [connection])

  return (
    <div ref={surface} className="touchpad" role="application" aria-label="Touchpad">
      <p className="touchpad-hint" aria-hidden="true">
        Move with one finger · Tap to click
        <br />
        Two-finger tap to right-click · Two fingers to scroll
      </p>
    </div>
  )
}
