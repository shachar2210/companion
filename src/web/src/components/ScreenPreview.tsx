import { useCallback, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type CSSProperties, type PointerEvent as ReactPointerEvent, type RefObject } from 'react'
import type { ConnectionSnapshot, HostConnection } from '../connection'
import type { Diagnostics } from '../diagnostics'
import { SCREEN_AUTO_REFRESH_RATES } from '../protocol'
import type { PointCheck, Pointing, ScreenImage, ScreenProblem, ScreenSnapshot } from '../screenPreview'
import { browserShareEnvironment, shareScreenshot, shareWords } from '../screenShare'
import { boxAt, fitSize, fitView, panBy, pictureAt, resizeView, toggleZoom, zoomAt, type Point, type Size, type View } from '../screenView'
import type { Settings } from '../settings'
import { statusLabel, tone } from '../statusTone'
import { Touchpad, type TouchpadActions } from './Touchpad'

interface ScreenPreviewProps {
  connection: HostConnection
  snapshot: ConnectionSnapshot
  onClose: () => void
  /** The phone's settings: the touchpad's (speed, gestures) and whether the preview shows one. */
  settings: Settings
  onSettingsChange: (settings: Settings) => void
  diagnostics: Diagnostics
  /** The main touchpad's taps and drags (drag lock and all), shared so both pads behave the same. */
  touchpadActions: TouchpadActions
}

/**
 * Screen Preview (M2.1): a picture of the PC's screen over the whole app, to check the PC without walking to it. Not a
 * remote desktop: touches on the picture zoom and pan it and never reach the PC. Beside or under it (optional), the
 * same touchpad as the main screen moves the PC's pointer, so the owner can watch and point at once; Auto Refresh shows
 * the result 1, 2 or 4 times a second (the owner's choice, slower by itself when the PC, the connection or this phone
 * can't keep up). Save/Share exports the PC's picture itself, whatever the zoom.
 *
 * Two modes for the picture: View (the default) only zooms and pans. Interact adds one thing: a deliberate single tap puts
 * the PC's pointer on that spot (never a click); the owner checks it in the next picture and clicks with Click (or a tap
 * on the touchpad), which acts wherever the pointer is then. Pinch, pan and double tap work the same in both modes.
 */
export function ScreenPreview({ connection, snapshot, onClose, settings, onSettingsChange, diagnostics, touchpadActions }: ScreenPreviewProps) {
  const screen = connection.screen
  const state = useSyncExternalStore(screen.subscribe, screen.getSnapshot)
  const ready = state.enabled === true && screen.isAvailable
  // View or Interact: starts in View every time the preview opens, so a tap never moves the pointer by surprise.
  const [interact, setInteract] = useState(false)
  const [notice, setNotice] = useState<string | null>(null)
  const noticeTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  useEffect(() => () => {
    if (noticeTimer.current) clearTimeout(noticeTimer.current)
  }, [])

  // The owner's Auto Refresh rate, kept in the phone's settings.
  const rate = settings.screenAutoRate
  useEffect(() => screen.setAutoRate(rate), [screen, rate])

  const say = (text: string | null) => {
    if (noticeTimer.current) clearTimeout(noticeTimer.current)
    setNotice(text)
    noticeTimer.current = text ? setTimeout(() => setNotice(null), 5000) : null
  }

  // What the PC did with the last pointing, said once per answer.
  const pointing = state.pointing
  const pointingKey = pointing ? `${pointing.id}:${pointing.state}` : ''
  useEffect(() => {
    if (!pointing || pointing.state === 'pending') return
    say(pointing.state === 'moved' ? 'Pointer moved: check it in the next picture, then tap Click.' : pointWords(pointing.error))
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per answer
  }, [pointingKey])

  // A deliberate single tap on the picture in Interact mode (gestures decided it wasn't a double tap, pinch or pan).
  const tapPicture = (image: ScreenImage, at: { x: number; y: number } | null) => {
    if (!at) {
      say('Tap on the picture itself to move the pointer there.')
      return
    }
    const outcome = screen.pointAt(image, at.x, at.y)
    const words = tapWords(outcome)
    if (words) say(words)
  }

  const toggleInteract = () => {
    const next = !interact
    setInteract(next)
    say(next ? 'Interact: tap the picture to move the pointer there, then tap Click.' : null)
  }

  // Share straight from the tap (iOS needs the tap's activation), the picture already here; or get one ready first.
  const share = () => {
    const picture = state.shareable
    if (!picture) {
      screen.prepareShare()
      return
    }
    void shareScreenshot(picture, state.displays.length, browserShareEnvironment()).then((outcome) => {
      if (outcome === 'shared' || outcome === 'downloaded') screen.shared()
      say(shareWords(outcome))
    })
  }

  // The picture's shape sizes its box when the touchpad shares the space (portrait: under it; landscape: beside it).
  const shape = state.image ?? state.displays[state.display]
  const ratio = shape ? shape.width / shape.height : 16 / 9
  const padShown = settings.screenTouchpad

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
            <span className="screen-connection-text">{statusLabel(snapshot)}</span>
          </span>
        </div>
        <button
          type="button"
          className="screen-auto"
          aria-pressed={state.auto}
          disabled={!ready}
          onClick={() => screen.setAuto(!state.auto)}
          title={`Ask for new pictures, up to ${rate === 1 ? 'one' : rate} a second`}
        >
          Auto
        </button>
        <button
          type="button"
          className="icon-button screen-interact"
          aria-label="Interact: tap the picture to move the pointer"
          aria-pressed={interact}
          onClick={toggleInteract}
        >
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <path fill="currentColor" d="M6 3.5 18.5 12l-5.6 1.3 3.3 6.3-2.3 1.2-3.3-6.3L6 18.3zm2 3.9v7.3l2.4-2.3 3.2-.7z" />
          </svg>
        </button>
        <button
          type="button"
          className="icon-button screen-share"
          aria-label={state.shareable ? 'Save or share the screenshot' : 'Get a full-quality screenshot to share'}
          data-ready={state.shareable && state.shareable !== state.image ? 'true' : undefined}
          disabled={state.preparing || (!state.shareable && !ready)}
          onClick={share}
        >
          {state.preparing ? (
            <span className="screen-spinner" aria-hidden="true" />
          ) : (
            <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
              <path fill="currentColor" d="M12 2.6 16.7 7.3l-1.4 1.4L13 6.4V15h-2V6.4L8.7 8.7 7.3 7.3zM5 11h3v2H6v7h12v-7h-2v-2h3a1 1 0 0 1 1 1v9a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1v-9a1 1 0 0 1 1-1z" />
            </svg>
          )}
        </button>
        <button
          type="button"
          className="icon-button screen-touchpad-toggle"
          aria-label="Touchpad"
          aria-pressed={padShown}
          onClick={() => onSettingsChange({ ...settings, screenTouchpad: !padShown })}
        >
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <path fill="currentColor" d="M5 4h14a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2zm0 2v8h14V6H5zm0 10v2h6.5v-2H5zm8.5 0v2H19v-2h-5.5zM12 8.5a1.5 1.5 0 1 1 0 3 1.5 1.5 0 0 1 0-3z" />
          </svg>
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
      <div className="screen-stage" data-touchpad={padShown ? 'on' : undefined} style={{ '--screen-ratio': String(ratio) } as CSSProperties}>
        <Viewport state={state} onShown={(url) => screen.pictureShown(url)} interact={interact} onTap={tapPicture} />
        {padShown && (
          // The same touchpad as the main screen: its own element, so its touches never reach the picture's gestures.
          <div className="screen-pad">
            <Touchpad connection={connection} diagnostics={diagnostics} settings={settings} actions={touchpadActions} />
          </div>
        )}
      </div>
      <div className="screen-footer-row">
        <p className="screen-footer" role="status">
          {notice ?? footer(state, settings.diagnostics)}
        </p>
        {interact && (
          // A left click wherever the PC's pointer is now (like a tap on the touchpad): never at an old picture's spot.
          <button
            type="button"
            className="screen-click"
            disabled={!screen.isAvailable}
            onClick={() => {
              touchpadActions.tap(1, 1)
              say('Click sent.')
            }}
          >
            Click
          </button>
        )}
        <div className="segmented screen-rate" role="radiogroup" aria-label="Auto Refresh pictures a second">
          {SCREEN_AUTO_REFRESH_RATES.map((choice) => (
            <button
              key={choice}
              type="button"
              role="radio"
              aria-checked={rate === choice}
              aria-label={`${choice} ${choice === 1 ? 'picture' : 'pictures'} a second`}
              onClick={() => onSettingsChange({ ...settings, screenAutoRate: choice })}
            >
              {choice}/s
            </button>
          ))}
        </div>
      </div>
    </div>
  )
}

/** The picture, zoomed and panned by touch, with what is happening over it. */
interface ViewportProps {
  state: ScreenSnapshot
  onShown: (url: string) => void
  /** Interact mode: a deliberate single tap points (onTap, with the tapped picture and the spot as fractions, or null off it). */
  interact: boolean
  onTap: (image: ScreenImage, at: Point | null) => void
}

function Viewport({ state, onShown, interact, onTap }: ViewportProps) {
  const box = useRef<HTMLDivElement | null>(null)
  const [boxSize, setBoxSize] = useState<Size>({ width: 0, height: 0 })
  const [view, setViewState] = useState<View>({ scale: 1, x: 0, y: 0 })
  const viewRef = useRef(view)
  const boxRef = useRef(boxSize)
  const image = state.image
  const picture: Size | null = image ? { width: image.width, height: image.height } : null
  const pictureRef = useRef(picture)
  const imageRef = useRef(image)
  // Another display or shape starts whole; the same display at another resolution (a light Auto Refresh picture after a
  // full one) keeps the zoom, since the view is relative to the picture's fitted size, which only its shape decides.
  const pictureKey = image ? `${image.display}:${(image.width / image.height).toFixed(3)}` : ''

  const setView = useCallback((next: View) => {
    viewRef.current = next
    setViewState(next)
  }, [])

  // Interact mode's single tap: the spot as fractions of the picture the owner saw when tapping.
  const tapRef = useRef<((at: Point) => void) | null>(null)
  useLayoutEffect(() => {
    tapRef.current = interact
      ? (at) => {
          const tapped = imageRef.current
          const shape = pictureRef.current
          if (tapped && shape) onTap(tapped, pictureAt(at, boxRef.current, shape, viewRef.current))
        }
      : null
  })
  const { cancelTap, ...gestures } = useGestures(box, viewRef, boxRef, pictureRef, setView, tapRef)

  // Before the layout effects below, which read it.
  useLayoutEffect(() => {
    pictureRef.current = picture
    imageRef.current = image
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
      cancelTap() // Rotated or resized: a pending tap no longer means the same spot.
      if (pictureRef.current) setView(previous.width > 0 ? resizeView(viewRef.current, previous, next, pictureRef.current) : fitView(next, pictureRef.current))
    }
    measure()
    const observer = new ResizeObserver(measure)
    observer.observe(element)
    return () => observer.disconnect()
  }, [setView, cancelTap])

  // A picture of another size (another display): show it whole. A new picture of the same display keeps the zoom,
  // so Auto Refresh never pulls the view away from what the owner is reading.
  useLayoutEffect(() => {
    cancelTap()
    if (pictureRef.current && boxRef.current.width > 0) setView(fitView(boxRef.current, pictureRef.current))
  }, [pictureKey, setView, cancelTap])

  // Safari's own page zoom must not take the pinch (touch-action covers the rest).
  useEffect(() => {
    const element = box.current
    if (!element) return
    const prevent = (event: Event) => event.preventDefault()
    element.addEventListener('gesturestart', prevent)
    return () => element.removeEventListener('gesturestart', prevent)
  }, [])

  useEffect(() => {
    if (!interact) cancelTap()
  }, [interact, cancelTap])
  const mark = image && picture && boxSize.width > 0 ? pointingMark(state.pointing, image, boxSize, picture, view) : null
  const message = image ? null : emptyMessage(state)
  const notice = image ? overlayNotice(state.problem) : null

  return (
    <div className="screen-viewport" ref={box} data-zoomed={view.scale > 1.01 ? 'true' : undefined} data-interact={interact ? 'true' : undefined} {...gestures}>
      {image && boxSize.width > 0 && picture && (
        <img
          className="screen-image"
          src={image.url}
          alt="Your PC's screen"
          draggable={false}
          // Decoded and on screen: Auto Refresh may ask for the next one (a phone that can't keep up slows it down).
          onLoad={() => onShown(image.url)}
          onError={() => onShown(image.url)}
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
      {mark && <div key={mark.key} className="screen-point-mark" data-state={mark.state} style={{ left: `${mark.at.x}px`, top: `${mark.at.y}px` }} aria-hidden="true" />}
      {interact && <div className="screen-mode-badge" aria-hidden="true">Interact</div>}
      {notice && <div className="screen-notice">{notice}</div>}
    </div>
  )
}

/** Where the last pointing's mark goes on this picture (box pixels), when it was on this display. */
function pointingMark(pointing: Pointing | null, image: ScreenImage, box: Size, picture: Size, view: View) {
  if (!pointing || pointing.display !== image.display) return null
  return { key: pointing.id, state: pointing.state, at: boxAt(pointing, box, picture, view) }
}

/** One finger pans (when zoomed), two pinch, a double tap zooms in or back out. Touches stay here: none reach the PC. */
function useGestures(
  box: RefObject<HTMLDivElement | null>,
  viewRef: RefObject<View>,
  boxRef: RefObject<Size>,
  pictureRef: RefObject<Size | null>,
  setView: (view: View) => void,
  singleTap: RefObject<((at: Point) => void) | null>,
) {
  const pointers = useRef(new Map<number, Point>())
  // Interact mode's single tap waits out the double-tap window: a second tap makes it a zoom, never two pointings.
  const pendingTap = useRef<ReturnType<typeof setTimeout> | null>(null)
  const cancelTap = useCallback(() => {
    if (pendingTap.current !== null) clearTimeout(pendingTap.current)
    pendingTap.current = null
  }, [])
  useEffect(() => cancelTap, [cancelTap])
  const pinch = useRef<{ distance: number; middle: Point; view: View } | null>(null)
  const tap = useRef<{ at: Point; time: number; moved: boolean } | null>(null)
  const lastTap = useRef<{ at: Point; time: number } | null>(null)

  // Inside the box's border, where the picture is laid out (pointing maps from here).
  const local = (event: ReactPointerEvent): Point => {
    const element = box.current!
    const rect = element.getBoundingClientRect()
    return { x: event.clientX - rect.left - element.clientLeft, y: event.clientY - rect.top - element.clientTop }
  }

  const startPinch = () => {
    const [a, b] = [...pointers.current.values()]
    if (!a || !b) return
    pinch.current = { distance: Math.max(1, distance(a, b)), middle: middle(a, b), view: viewRef.current }
  }

  const onPointerDown = (event: ReactPointerEvent) => {
    // Any new touch ends a single tap still waiting: it may be a double tap's second, a pan or a pinch.
    cancelTap()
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
    if (previous && ended.time - previous.time < DOUBLE_TAP_MS && distance(previous.at, ended.at) < 40) {
      lastTap.current = null
      setView(toggleZoom(viewRef.current, ended.at, boxRef.current, picture))
    } else {
      lastTap.current = { at: ended.at, time: ended.time }
      if (singleTap.current) {
        pendingTap.current = setTimeout(() => {
          pendingTap.current = null
          singleTap.current?.(ended.at)
        }, DOUBLE_TAP_MS)
      }
    }
  }

  return { onPointerDown, onPointerMove, onPointerUp: onPointerEnd, onPointerCancel: onPointerEnd, onLostPointerCapture: onPointerEnd, cancelTap }
}

/** Two taps closer than this (and 40 px) are a double tap: zoom. A single tap acts only after it, in Interact mode. */
const DOUBLE_TAP_MS = 350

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

/** What a tap in Interact mode did, when it didn't point. */
function tapWords(outcome: PointCheck): string | null {
  switch (outcome) {
    case 'ok':
    case 'busy':
      return null
    case 'stale':
      return 'That picture is too old to point at. Getting a fresh one: tap again once it shows.'
    case 'no_picture':
      return 'Wait for the picture, then tap.'
    default:
      return 'Pointing needs a current picture of your PC.'
  }
}

/** Why the PC didn't move the pointer, in the owner's words. */
function pointWords(error: string | null): string {
  switch (error) {
    case 'stale':
      return 'That picture was too old to point at. Tap again on the fresh one.'
    case 'display_changed':
      return 'The display changed since that picture. Tap again on the fresh one.'
    case 'locked':
      return 'Your PC is locked: the pointer stayed where it was.'
    case 'button_held':
      return 'A mouse button is held (drag lock). Release it, then tap again.'
    case 'disabled':
      return 'Screen Preview is off on your PC.'
    case 'timeout':
      return "Your PC didn't answer. The pointer may not have moved."
    default:
      return "Windows didn't move the pointer there."
  }
}

function footer(state: ScreenSnapshot, diagnostics: boolean): string {
  if (state.autoPaused) return 'Auto Refresh stopped while Companion was in the background.'
  if (state.preparing) return 'Getting a full-quality screenshot…'
  const image = state.image
  if (!image) return state.auto ? 'Auto Refresh is on.' : ''
  if (state.shareable && state.shareable !== image) return 'Full-quality screenshot ready: tap Share.'
  const display = state.displays[image.display]
  const size = display ? `${display.width} × ${display.height}` : `${image.width} × ${image.height}`
  const time = new Date(image.receivedAt).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' })
  const kb = Math.max(1, Math.round(image.blob.size / 1024))
  // Developer diagnostics on (phone Settings): how long the picture took to decode and show after its last part.
  const shown = diagnostics && state.shownMs !== null ? ` · shown in ${Math.round(state.shownMs)} ms` : ''
  if (state.auto) {
    // The rate achieved, and whether it is slower than chosen (the PC, the connection or this phone can't keep up).
    const achieved = state.achievedRate
    const pace = achieved === null ? 'Updating' : achieved < state.rate * 0.8 ? `Slowed to ${achieved.toFixed(1)}/s` : `Updating ${achieved.toFixed(1)}/s`
    return `${pace} · ${time} · ${kb} KB in ${(image.elapsedMs / 1000).toFixed(2)} s${shown}`
  }
  return `Display ${image.display + 1} · ${size} · ${time} · ${kb} KB in ${(image.elapsedMs / 1000).toFixed(1)} s${shown}`
}
