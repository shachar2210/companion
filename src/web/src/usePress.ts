import { useEffect, useRef, useState, type PointerEvent as ReactPointerEvent } from 'react'
import type { KeyboardController } from './keyboardController'
import { REPEAT_DELAY_MS, REPEAT_INTERVAL_MS } from './keyboardUi'
import type { KeyName } from './keys'

// Hooks behind the touch-down buttons (components/Press.tsx and the key strip).

/**
 * Presses that last: a key repeats while held (arrows, Tab, Delete, the page keys); a modifier is
 * one-shot on a tap and held down on the PC on a long press.
 */
export function usePress(start: () => void, end: (cancelled: boolean) => void) {
  const active = useRef<number | null>(null)
  const down = (e: ReactPointerEvent<HTMLButtonElement>) => {
    e.preventDefault()
    if (active.current !== null) return
    active.current = e.pointerId
    try {
      e.currentTarget.setPointerCapture(e.pointerId)
    } catch {
      // Synthetic or already captured pointers can't be captured again.
    }
    start()
  }
  const finish = (e: ReactPointerEvent<HTMLButtonElement>, cancelled: boolean) => {
    if (active.current !== e.pointerId) return
    active.current = null
    end(cancelled)
  }
  return {
    onPointerDown: down,
    onPointerUp: (e: ReactPointerEvent<HTMLButtonElement>) => finish(e, false),
    onPointerCancel: (e: ReactPointerEvent<HTMLButtonElement>) => finish(e, true),
    onLostPointerCapture: (e: ReactPointerEvent<HTMLButtonElement>) => finish(e, false),
    onMouseDown: (e: { preventDefault: () => void }) => e.preventDefault(),
  }
}

export function useRepeatingKey(keyboard: KeyboardController, key: KeyName, repeat: boolean) {
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const [pressed, setPressed] = useState(false)
  const stop = () => {
    if (timer.current !== null) clearTimeout(timer.current)
    timer.current = null
  }
  useEffect(() => stop, [])
  const handlers = usePress(
    () => {
      setPressed(true)
      keyboard.stripKey(key, 'down')
      if (!repeat) return
      const tick = () => {
        keyboard.stripKey(key, 'repeat')
        timer.current = setTimeout(tick, REPEAT_INTERVAL_MS)
      }
      timer.current = setTimeout(tick, REPEAT_DELAY_MS)
    },
    () => {
      stop()
      setPressed(false)
      keyboard.stripKey(key, 'up')
    },
  )
  return { handlers, pressed }
}
