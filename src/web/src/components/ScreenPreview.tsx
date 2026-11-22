import { useCallback, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type PointerEvent as ReactPointerEvent, type RefObject } from 'react'
import type { ConnectionSnapshot, HostConnection } from '../connection'
import type { ScreenProblem, ScreenSnapshot } from '../screenPreview'
import { fitSize, fitView, panBy, resizeView, toggleZoom, zoomAt, type Point, type Size, type View } from '../screenView'
import { statusLabel, tone } from '../statusTone'

interface ScreenPreviewProps {
  connection: HostConnection
  snapshot: ConnectionSnapshot
  onClose: () => void
}

/**
 * Screen Preview (M2.1): a picture of the PC's screen over the whole app, to check the PC without walking to it. Not a
 * remote desktop: touches here zoom and pan the picture and never reach the PC, and the touchpad is one tap away (Close).
 * Pictures come one at a time on the session's own socket; Auto Refresh asks for about one a second.
 */
export function ScreenPreview({ connection, snapshot, onClose }: ScreenPreviewProps) {
  const screen = connection.screen
  const state = useSyncExternalStore(screen.subscribe, screen.getSnapshot)
  const ready = state.enabled === true && screen.isAvailable

  return (
    <div className="screen-preview" role="dialog" aria-modal="true" aria-label="Screen Preview">
      <header className="screen-header">
        <button type="button" className="icon-button screen-close" aria-label="Close Screen Preview" onClick={onClose}>
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <path fill="currentColor" d="M6.4 5 12 10.6 17.6 5 19 6.4 13.4 12l5.6 5.6-1.4 1.4-5.6-5.6L6.4 19 5 17.6 10.6 12 5 6.4z" />
          </svg>
        </button>
        <div className="screen-title">
          <h2>Screen</h2>
          <span className="screen-connection">
            <span className="status-dot" data-tone={tone(snapshot.status)} aria-hidden="true" />
            {statusLabel(snapshot)}
          </span>
        </div>
        <button
          type="button"
          className="screen-auto"
          aria-pressed={state.auto}
          disabled={!ready}
          onClick={() => screen.setAuto(!state.auto)}
          title="Ask for a new picture about once a second"
        >
          Auto
        </button>
        <button type="button" className="icon-button screen-refresh" aria-label="Refresh" disabled={!ready || state.loading} onClick={() => screen.refresh()}>
          {state.loading ? (
            <span className="screen-spinner" aria-hidden="true" />
          ) : (
            <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
              <path fill="currentColor" d="M12 5a7 7 0 1 0 6.93 8h-2.03A5 5 0 1 1 12 7c1.38 0 2.63.56 3.54 1.46L13 11h6V5l-2.05 2.05A6.97 6.97 0 0 0 12 5z" />
            </svg>
          )}
        </button>
      </header>
      {state.displays.length > 1 && (
        <div className="segmented screen-displays" role="radiogroup" aria-label="Display">
          {state.displays.map((display, index) => (
            <button
              key={index}
              type="button"
              role="radio"
              aria-checked={state.display === index}
              aria-label={`Display ${index + 1}${display.primary ? ' (main)' : ''}, ${display.width} × ${display.height}`}
              onClick={() => screen.selectDisplay(index)}
            >
              {index + 1}
              {display.primary ? ' · main' : ''}
            </button>
          ))}
        </div>
      )}
      <Viewport state={state} />
      <p className="screen-footer" role="status">
        {footer(state)}
      </p>
    </div>
  )
}

/** The picture, zoomed and panned by touch, with what is happening over it. */
function Viewport({ state }: { state: ScreenSnapshot }) {
  const box = useRef<HTMLDivElement | null>(null)
  const [boxSize, setBoxSize] = useState<Size>({ width: 0, height: 0 })
  const [view, setViewState] = useState<View>({ scale: 1, x: 0, y: 0 })
  const viewRef = useRef(view)
  const boxRef = useRef(boxSize)
  const image = state.image
  const picture: Size | null = image ? { width: image.width, height: image.height } : null
  const pictureRef = useRef(picture)
  const pictureKey = image ? `${image.display}:${image.width}x${image.height}` : ''

  const setView = useCallback((next: View) => {
    viewRef.current = next
    setViewState(next)
  }, [])

  // Before the layout effects below, which read it.
  useLayoutEffect(() => {
    pictureRef.current = picture
  })

  // The box's size, and keeping the same spot in view when it changes (rotation).
  useLayoutEffect(() => {
    const element = box.current
    if (!element) return
    const measure = () => {
      const next = { width: element.clientWidth, height: element.clientHeight }
      const previous = boxRef.current
      if (next.width === previous.width && next.height === previous.height) return
      boxRef.current = next
      setBoxSize(next)
      if (pictureRef.current) setView(previous.width > 0 ? resizeView(viewRef.current, previous, next, pictureRef.current) : fitView(next, pictureRef.current))
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(element)
    return () => observer.disconnect()
  }, [setView])

  // A picture of another size (another display): show it whole. A new picture of the same display keeps the zoom,
  // so Auto Refresh never pulls the view away from what the owner is reading.
  useLayoutEffect(() => {
    if (pictureRef.current && boxRef.current.width > 0) setView(fitView(boxRef.current, pictureRef.current))
  }, [pictureKey, setView])

  // Safari's own page zoom must not take the pinch (touch-action covers the rest).
  useEffect(() => {
    const element = box.current
    if (!element) return
    const prevent = (event: Event) => event.preventDefault()
    element.addEventListener('gesturestart', prevent)
    return () => element.removeEventListener('gesturestart', prevent)
  }, [])

  const gestures = useGestures(box, viewRef, boxRef, pictureRef, setView)
  const message = image ? null : emptyMessage(state)
  const notice = image ? overlayNotice(state.problem) : null

  return (
    <div className="screen-viewport" ref={box} data-zoomed={view.scale > 1.01 ? 'true' : undefined} {...gestures}>
      {image && boxSize.width > 0 && picture && (
        <img
          className="screen-image"
          src={image.url}
          alt="Your PC's screen"
          draggable={false}
          style={{
            width: `${fitSize(boxSize, picture).width}px`,
            height: `${fitSize(boxSize, picture).height}px`,
            transform: `translate(${view.x}px, ${view.y}px) scale(${view.scale})`,
          }}
        />
      )}
      {message && (
        <div className="screen-message">
          {message.busy ? <div className="overlay-spinner" aria-hidden="true" /> : <div className="overlay-mark" aria-hidden="true" />}
          <strong>{message.title}</strong>
          {message.text && <span>{message.text}</span>}
        </div>
      )}
      {notice && <div className="screen-notice">{notice}</div>}
    </div>
  )
}

/** One finger pans (when zoomed), two pinch, a double tap zooms in or back out. Touches stay here: none reach the PC. */
function useGestures(
  box: RefObject<HTMLDivElement | null>,
  viewRef: RefObject<View>,
  boxRef: RefObject<Size>,
  pictureRef: RefObject<Size | null>,
  setView: (view: View) => void,
) {
  const pointers = useRef(new Map<number, Point>())
  const pinch = useRef<{ distance: number; middle: Point; view: View } | null>(null)
  const tap = useRef<{ at: Point; time: number; moved: boolean } | null>(null)
  const lastTap = useRef<{ at: Point; time: number } | null>(null)

  const local = (event: ReactPointerEvent): Point => {
    const rect = box.current!.getBoundingClientRect()
    return { x: event.clientX - rect.left, y: event.clientY - rect.top }
  }

  const startPinch = () => {
    const [a, b] = [...pointers.current.values()]
    if (!a || !b) return
    pinch.current = { distance: Math.max(1, distance(a, b)), middle: middle(a, b), view: viewRef.current }
  }

  const onPointerDown = (event: ReactPointerEvent) => {
    if (!pictureRef.current) return
    event.currentTarget.setPointerCapture(event.pointerId)
    const at = local(event)
    pointers.current.set(event.pointerId, at)
    if (pointers.current.size === 2) {
      tap.current = null
      startPinch()
    } else if (pointers.current.size === 1) {
      tap.current = { at, time: event.timeStamp, moved: false }
    }
  }

  const onPointerMove = (event: ReactPointerEvent) => {
    const previous = pointers.current.get(event.pointerId)
    const picture = pictureRef.current
    if (!previous || !picture) return
    const at = local(event)
    pointers.current.set(event.pointerId, at)
    if (tap.current && distance(at, tap.current.at) > 10) tap.current.moved = true
    const boxSize = boxRef.current
    if (pointers.current.size >= 2 && pinch.current) {
      const [a, b] = [...pointers.current.values()]
      const now = middle(a!, b!)
      const start = pinch.current
      const zoomed = zoomAt(start.view, distance(a!, b!) / start.distance, start.middle, boxSize, picture)
      setView(panBy(zoomed, now.x - start.middle.x, now.y - start.middle.y, boxSize, picture))
    } else if (pointers.current.size === 1) {
      setView(panBy(viewRef.current, at.x - previous.x, at.y - previous.y, boxSize, picture))
    }
  }

  const onPointerEnd = (event: ReactPointerEvent) => {
    if (!pointers.current.delete(event.pointerId)) return
    if (pointers.current.size === 1) {
      // From two fingers to one: the remaining finger pans on from where it is, without a jump.
      pinch.current = null
      return
    }
    if (pointers.current.size > 0) return
    pinch.current = null
    const ended = tap.current
    tap.current = null
    const picture = pictureRef.current
    if (event.type !== 'pointerup' || !ended || ended.moved || event.timeStamp - ended.time > 300 || !picture) return
    const previous = lastTap.current
    if (previous && ended.time - previous.time < 350 && distance(previous.at, ended.at) < 40) {
      lastTap.current = null
      setView(toggleZoom(viewRef.current, ended.at, boxRef.current, picture))
    } else {
      lastTap.current = { at: ended.at, time: ended.time }
    }
  }

  return { onPointerDown, onPointerMove, onPointerUp: onPointerEnd, onPointerCancel: onPointerEnd, onLostPointerCapture: onPointerEnd }
}

function distance(a: Point, b: Point): number {
  return Math.hypot(a.x - b.x, a.y - b.y)
}

function middle(a: Point, b: Point): Point {
  return { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 }
}

/** What fills the box before there is a picture. */
function emptyMessage(state: ScreenSnapshot): { title: string; text?: string; busy: boolean } {
  if (state.problem) return { ...problemWords(state.problem), busy: false }
  if (state.enabled === null) return { title: 'Opening Screen Preview…', busy: true }
  return { title: "Getting your PC's screen…", busy: true }
}

/** A line over the last picture when something is wrong, so an old picture never passes for a new one. */
function overlayNotice(problem: ScreenProblem | null): string | null {
  if (!problem) return null
  const words = problemWords(problem)
  return problem === 'disconnected' ? `${words.title}. This is the last picture.` : `${words.title}. This is an older picture.`
}

function problemWords(problem: ScreenProblem): { title: string; text: string } {
  switch (problem) {
    case 'disabled':
      return { title: 'Screen Preview is off on your PC', text: 'To use it, turn on Screen Preview in Companion on your PC (Settings). It can only be turned on there.' }
    case 'locked':
      return { title: 'Your PC is locked', text: 'Or Windows is showing a secure screen, such as sign-in or an administrator prompt. Unlock the PC, then tap Refresh.' }
    case 'no_display':
      return { title: 'Your PC has no screen to show', text: 'Windows reports no display right now. Tap Refresh to try again.' }
    case 'too_large':
      return { title: 'The picture was too large to send', text: 'Tap Refresh to try again.' }
    case 'timeout':
      return { title: "Your PC didn't send the picture in time", text: 'Tap Refresh to try again.' }
    case 'disconnected':
      return { title: 'Not connected to your PC', text: 'Screen Preview goes on once Companion is connected again.' }
    default:
      return { title: "Your PC couldn't show its screen", text: 'Tap Refresh to try again.' }
  }
}

function footer(state: ScreenSnapshot): string {
  if (state.autoPaused) return 'Auto Refresh stopped while Companion was in the background.'
  const image = state.image
  if (!image) return state.auto ? 'Auto Refresh is on.' : ''
  const display = state.displays[image.display]
  const size = display ? `${display.width} × ${display.height}` : `${image.width} × ${image.height}`
  const time = new Date(image.receivedAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' })
  return `Display ${image.display + 1} · ${size} · ${state.auto ? 'updating · ' : ''}${time}`
}
