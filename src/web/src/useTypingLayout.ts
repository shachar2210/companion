// The typing layout as a React hook (M1.2): while a text field has the focus, the whole app is pinned
// to the area Safari leaves visible above the iPhone keyboard and the touchpad takes the height the
// other rows leave (viewport.ts; measured on the owner's iPhone in S2 and S2b). It switches through
// attributes on the root element and CSS only, so the text field stays the same element and keeps
// its focus, and it never changes while a finger is on the touchpad.

import { useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore } from 'react'
import { LayoutStore, typingLayout, visibleAreaSource, watchPadGestures, type FrameScheduler, type LayoutOptions, type TypingLayout } from './viewport'

const FRAMES: FrameScheduler = {
  request: (callback) => requestAnimationFrame(callback),
  cancel: (id) => cancelAnimationFrame(id),
}

const isPadTouch = (event: Event) => event.target instanceof Element && event.target.closest('.touchpad') !== null

export function clearTypingLayout(root: HTMLElement): void {
  delete root.dataset.typing
  delete root.dataset.pad
  delete root.dataset.strip
  root.style.removeProperty('--vv-top')
  root.style.removeProperty('--vv-height')
}

/**
 * Returns the layout store: call `setTyping(true)` when the text field gets the focus and
 * `setTyping(false)` when it loses it. `onApplied` hears every layout applied (null when not typing)
 * with the touchpad's real height. `options` are read once.
 */
export function useTypingLayout(onApplied?: (applied: TypingLayout | null, pad: number) => void, options?: LayoutOptions): LayoutStore {
  const [store] = useState(() => new LayoutStore(visibleAreaSource(window), FRAMES, options))
  const layout = useSyncExternalStore(store.subscribe, store.getSnapshot)
  const listener = useRef(onApplied)

  useEffect(() => {
    listener.current = onApplied
  })

  useEffect(() => {
    store.start()
    let touching = false
    let release: ReturnType<typeof setTimeout> | null = null
    const detach = watchPadGestures(
      document,
      isPadTouch,
      (active) => {
        touching = active
        if (active) store.hold(true)
        // Released only once the last pointerup has reached every listener, so no layout change lands
        // inside the touch's own events; a new touch meanwhile keeps the hold.
        else
          release ??= setTimeout(() => {
            release = null
            if (!touching) store.hold(false)
          }, 0)
      },
      window,
    )
    return () => {
      detach()
      if (release !== null) clearTimeout(release)
      store.stop()
    }
  }, [store])

  // Applies the layout before the browser paints, then reports what the touchpad really got.
  useLayoutEffect(() => {
    const root = document.documentElement
    if (!layout.typing) {
      clearTypingLayout(root)
      listener.current?.(null, 0)
      return
    }
    const applied = typingLayout(layout.area)
    root.dataset.typing = 'true'
    root.dataset.pad = applied.pad > 0 ? 'shown' : 'hidden'
    root.dataset.strip = applied.strip ? 'shown' : 'hidden'
    root.style.setProperty('--vv-top', `${applied.top}px`)
    root.style.setProperty('--vv-height', `${applied.height}px`)
    listener.current?.(applied, Math.round(document.querySelector('.touchpad')?.getBoundingClientRect().height ?? 0))
  }, [layout])

  useEffect(() => () => clearTypingLayout(document.documentElement), [])

  return store
}
