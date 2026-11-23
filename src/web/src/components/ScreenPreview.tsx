import { useCallback, useEffect, useLayoutEffect, useRef, useState, useSyncExternalStore, type CSSProperties, type PointerEvent as ReactPointerEvent, type RefObject } from 'react'
import type { ConnectionSnapshot, HostConnection } from '../connection'
import type { Diagnostics } from '../diagnostics'
import type { LiveSnapshot, LiveVideoClient } from '../liveVideo'
import { SCREEN_AUTO_REFRESH_RATES, type PointAction } from '../protocol'
import type { PointCheck, ScreenImage, ScreenProblem, ScreenSnapshot } from '../screenPreview'
import { browserShareEnvironment, shareScreenshot, shareWords } from '../screenShare'
import { fitSize, fitView, panBy, pictureAt, resizeView, toggleZoom, zoomAt, type Point, type Size, type View } from '../screenView'
import type { Settings } from '../settings'
import { statusLabel, tone } from '../statusTone'
import { Touchpad, type TouchpadActions } from './Touchpad'

interface ScreenPreviewProps {
  connection: HostConnection
  snapshot: ConnectionSnapshot
  onClose: () => void
  /** The phone's settings: the touchpad's (speed, gestures), whether the preview shows one, View only, Live's quality. */
  settings: Settings
  onSettingsChange: (settings: Settings) => void
  diagnostics: Diagnostics
  /** The main touchpad's taps and drags (drag lock and all), shared so both pads behave the same. */
  touchpadActions: TouchpadActions
}

/** How the picture is kept up to date: still pictures (Refresh), Auto Refresh at a rate, or Live video. */
type Pace = 'still' | 1 | 2 | 4 | 'live'

/**
 * Screen Preview (M2.1, M2.2): the PC's screen over the whole app, as still pictures, Auto Refresh, or Live video, with
 * the same touchpad as the main screen under or beside it.
 *
 * The picture behaves like a touchscreen (M2.2): a tap clicks there on the PC, a double tap double-clicks, a long press
 * moves the pointer there without clicking (hover), while one finger pans and two pinch. In View only (the eye button) a
 * double tap zooms instead, and nothing reaches the PC. The PC checks every tap
 * against the picture it was made on (fresh, the display and the window under it unchanged) and refuses rather than
 * click on something that changed. The eye button turns taps off (View only), for looking without touching anything.
 */
export function ScreenPreview({ connection, snapshot, onClose, settings, onSettingsChange, diagnostics, touchpadActions }: ScreenPreviewProps) {
  const screen = connection.screen
  const live = connection.live
  const state = useSyncExternalStore(screen.subscribe, screen.getSnapshot)
  const liveState = useSyncExternalStore(live.subscribe, live.getSnapshot)
  const ready = state.enabled === true && screen.isAvailable
  const viewOnly = settings.screenViewOnly
  const liveOn = liveState.state !== 'off' && liveState.state !== 'stopped'
  const [notice, setNotice] = useState<string | null>(null)
  const noticeTimer = useRef<ReturnType<typeof setTimeout> | null>(null)
  useEffect(() => () => {
    if (noticeTimer.current) clearTimeout(noticeTimer.current)
  }, [])

  const say = useCallback((text: string | null) => {
    if (noticeTimer.current) clearTimeout(noticeTimer.current)
    setNotice(text)
    noticeTimer.current = text ? setTimeout(() => setNotice(null), 5000) : null
  }, [])

  // Once, when the preview opens: what a tap does here.
  useEffect(() => {
    if (!viewOnly) say('Tap to click on your PC, double-tap to double-click; press and hold to move the pointer only. The eye button: View only.')
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per opening
  }, [])

  // The owner's Auto Refresh rate, kept in the phone's settings.
  const rate = settings.screenAutoRate
  useEffect(() => screen.setAutoRate(rate), [screen, rate])

  // Live on or off (also when the PC stops it): pictures follow (no Auto Refresh during Live; a fresh one after).
  useEffect(() => screen.liveChanged(liveOn), [screen, liveOn])
  // Closing the preview ends Live.
  useEffect(() => () => live.stop(), [live])

  // Why Live stopped or paused, said once.
  const liveKey = `${liveState.state}:${liveState.reason ?? ''}`
  useEffect(() => {
    const words = liveWords(liveState)
    if (words) say(words)
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per change
  }, [liveKey])

  // What the PC did with a tap, said when it refused.
  const pointing = state.pointing
  const pointingKey = pointing ? `${pointing.id}:${pointing.state}` : ''
  useEffect(() => {
    if (!pointing || pointing.state === 'pending') return
    if (pointing.state === 'refused') say(pointWords(pointing.error))
    else if (pointing.action === 'move') say('Pointer moved there (no click).')
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per answer
  }, [pointingKey])

  const pace: Pace = liveOn ? 'live' : state.auto ? rate : 'still'
  const choosePace = (next: Pace) => {
    if (next === pace) return
    if (next === 'live') {
      screen.setAuto(false)
      live.start(state.display, settings.screenLiveQuality)
      return
    }
    if (liveOn) live.stop()
    if (next === 'still') {
      screen.setAuto(false)
      return
    }
    if (next !== rate) onSettingsChange({ ...settings, screenAutoRate: next })
    screen.setAutoRate(next)
    screen.setAuto(true)
  }

  const chooseDisplay = (display: number) => {
    screen.selectDisplay(display)
    if (liveOn) live.start(display, settings.screenLiveQuality)
  }

  const chooseQuality = () => {
    const quality = settings.screenLiveQuality === '720p' ? '1080p' : '720p'
    onSettingsChange({ ...settings, screenLiveQuality: quality })
    if (liveOn) live.start(liveState.display, quality)
  }

  // A deliberate tap (or a long press) on the picture: the spot as fractions of what was on screen when the finger came down.
  const tapPicture = (target: TapTarget, at: Point | null, action: PointAction) => {
    if (viewOnly) return
    if (!at) {
      say('Tap on the picture itself.')
      return
    }
    const outcome = target.kind === 'live' ? screen.pointAtLive(target.seq, target.display, at.x, at.y, action) : screen.pointAt(target.image, at.x, at.y, action)
    const words = tapWords(outcome)
    if (words) say(words)
  }

  const toggleViewOnly = () => {
    onSettingsChange({ ...settings, screenViewOnly: !viewOnly })
    say(viewOnly ? 'Taps click on your PC again.' : 'View only: taps on the picture do nothing on your PC.')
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
  const shape = liveOn && liveState.width > 0 ? liveState : (state.image ?? state.displays[state.display])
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
          className="icon-button screen-view-only"
          aria-label="View only: taps on the picture do nothing on your PC"
          aria-pressed={viewOnly}
          onClick={toggleViewOnly}
        >
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <path fill="currentColor" d="M12 5c5 0 9 4.5 10 7-1 2.5-5 7-10 7S3 14.5 2 12c1-2.5 5-7 10-7zm0 2c-3.6 0-6.6 3-7.8 5 1.2 2 4.2 5 7.8 5s6.6-3 7.8-5c-1.2-2-4.2-5-7.8-5zm0 2a3 3 0 1 1 0 6 3 3 0 0 1 0-6z" />
          </svg>
        </button>
        <button
          type="button"
          className="icon-button screen-share"
          aria-label={state.shareable ? 'Save or share the screenshot' : 'Get a full-quality screenshot to share'}
          data-ready={state.shareable && (liveOn || state.shareable !== state.image) ? 'true' : undefined}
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
        <button
          type="button"
          className="icon-button screen-refresh"
          aria-label={liveOn ? 'Refresh the live picture' : 'Refresh'}
          disabled={!ready || (!liveOn && state.loading)}
          onClick={() => (liveOn ? live.requestKeyFrame() : screen.refresh())}
        >
          {!liveOn && state.loading ? (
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
              onClick={() => chooseDisplay(index)}
            >
              {index + 1}
              {display.primary ? ' · main' : ''}
            </button>
          ))}
        </div>
      )}
      <div className="screen-stage" data-touchpad={padShown ? 'on' : undefined} style={{ '--screen-ratio': String(ratio) } as CSSProperties}>
        <Viewport state={state} liveState={liveState} live={live} onShown={(url) => screen.pictureShown(url)} viewOnly={viewOnly} onTap={tapPicture} />
        {padShown && (
          // The same touchpad as the main screen: its own element, so its touches never reach the picture's gestures.
          <div className="screen-pad">
            <Touchpad connection={connection} diagnostics={diagnostics} settings={settings} actions={touchpadActions} />
          </div>
        )}
      </div>
      <div className="screen-footer-row">
        <p className="screen-footer" role="status">
          {notice ?? (liveOn ? liveFooter(liveState, settings.diagnostics) : footer(state, settings.diagnostics))}
        </p>
        {pace === 'live' && (
          <button type="button" className="screen-quality" aria-label={`Live quality ${settings.screenLiveQuality}; tap to change`} onClick={chooseQuality}>
            {settings.screenLiveQuality}
          </button>
        )}
        <div className="segmented screen-rate" role="radiogroup" aria-label="How the picture keeps up">
          {(['still', ...SCREEN_AUTO_REFRESH_RATES, 'live'] as const).map((choice) => (
            <button
              key={choice}
              type="button"
              role="radio"
              aria-checked={pace === choice}
              disabled={choice === 'live' && !live.supported}
              aria-label={
                choice === 'still'
                  ? 'Still pictures (Refresh)'
                  : choice === 'live'
                    ? live.supported
                      ? 'Live video'
                      : 'Live video (needs a newer browser)'
                    : `Auto Refresh, ${choice} ${choice === 1 ? 'picture' : 'pictures'} a second`
              }
              onClick={() => choosePace(choice)}
            >
              {choice === 'still' ? 'Still' : choice === 'live' ? 'Live' : `${choice}/s`}
            </button>
          ))}
        </div>
      </div>
    </div>
  )
}

/** What a tap was made on: a still picture, or the live frame on screen. */
type TapTarget = { kind: 'image'; image: ScreenImage } | { kind: 'live'; seq: number; display: number }

interface ViewportProps {
  state: ScreenSnapshot
  liveState: LiveSnapshot
  live: LiveVideoClient
  onShown: (url: string) => void
  /** Taps do nothing on the PC (still zoom and pan). */
  viewOnly: boolean
  onTap: (target: TapTarget, at: Point | null, action: PointAction) => void
}

/** The picture (a still picture, or Live's canvas), zoomed and panned by touch, with what is happening over it. */
function Viewport({ state, liveState, live, onShown, viewOnly, onTap }: ViewportProps) {
  const box = useRef<HTMLDivElement | null>(null)
  const [boxSize, setBoxSize] = useState<Size>({ width: 0, height: 0 })
  const [view, setViewState] = useState<View>({ scale: 1, x: 0, y: 0 })
  const [ripple, setRipple] = useState<{ key: number; x: number; y: number; double: boolean } | null>(null)
  const viewRef = useRef(view)
  const boxRef = useRef(boxSize)
  const image = state.image
  // Live: the canvas shows once its first frame is drawn; until then the last still picture (if any) stays.
  const liveOn = liveState.state !== 'off' && liveState.state !== 'stopped' && liveState.width > 0
  const liveShown = liveOn && liveState.shownSeq !== null
  const picture: Size | null = liveOn ? { width: liveState.width, height: liveState.height } : image ? { width: image.width, height: image.height } : null
  const pictureRef = useRef(picture)
  const targetRef = useRef<TapTarget | null>(null)
  // Another display or shape starts whole; the same display at another resolution (a light Auto Refresh picture after a
  // full one, or Live) keeps the zoom, since the view is relative to the picture's fitted size, which only its shape decides.
  const shapeDisplay = liveOn ? liveState.display : image?.display
  const pictureKey = picture ? `${shapeDisplay}:${(picture.width / picture.height).toFixed(3)}` : ''

  const setView = useCallback((next: View) => {
    viewRef.current = next
    setViewState(next)
  }, [])

  // A tap or a long press: the spot as fractions of the picture the owner saw when it ended (or fired).
  const tapRef = useRef<((at: Point, action: PointAction) => void) | null>(null)
  useLayoutEffect(() => {
    tapRef.current = viewOnly
      ? null
      : (at, action) => {
          const target = targetRef.current
          const shape = pictureRef.current
          if (!target || !shape) return
          setRipple({ key: Date.now(), x: at.x, y: at.y, double: action === 'double' })
          onTap(target, pictureAt(at, boxRef.current, shape, viewRef.current), action)
        }
  })
  const { cancelTap, ...gestures } = useGestures(box, viewRef, boxRef, pictureRef, setView, tapRef)

  // Before the layout effects below, which read it.
  useLayoutEffect(() => {
    pictureRef.current = picture
    targetRef.current = liveShown ? { kind: 'live', seq: liveState.shownSeq!, display: liveState.display } : image ? { kind: 'image', image } : null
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
  // so Auto Refresh and Live never pull the view away from what the owner is reading.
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
    if (viewOnly) cancelTap()
  }, [viewOnly, cancelTap])

  // Live's canvas: decoded frames are drawn straight onto it.
  const canvasRef = useCallback((canvas: HTMLCanvasElement | null) => live.attachCanvas(canvas), [live])

  const message = image || liveShown ? null : liveOn || liveState.state === 'starting' ? { title: 'Starting Live…', busy: true } : emptyMessage(state)
  const notice = liveOn ? (liveState.state === 'paused' ? 'Live is paused: your PC is locked.' : null) : image ? overlayNotice(state.problem) : null
  const fitted = picture && boxSize.width > 0 ? fitSize(boxSize, picture) : null
  const placed: CSSProperties | undefined = fitted
    ? { width: `${fitted.width}px`, height: `${fitted.height}px`, transform: `translate(${view.x}px, ${view.y}px) scale(${view.scale})` }
    : undefined

  return (
    <div className="screen-viewport" ref={box} data-zoomed={view.scale > 1.01 ? 'true' : undefined} data-view-only={viewOnly ? 'true' : undefined} {...gestures}>
      {image && placed && !liveShown && (
        <img
          className="screen-image"
          src={image.url}
          alt="Your PC's screen"
          draggable={false}
          // Decoded and on screen: Auto Refresh may ask for the next one (a phone that can't keep up slows it down).
          onLoad={() => onShown(image.url)}
          onError={() => onShown(image.url)}
          style={placed}
        />
      )}
      {liveOn && <canvas className="screen-image screen-live" ref={canvasRef} aria-label="Your PC's screen, live" style={{ ...placed, visibility: liveShown ? 'visible' : 'hidden' }} />}
      {message && (
        <div className="screen-message">
          {message.busy ? <div className="overlay-spinner" aria-hidden="true" /> : <div className="overlay-mark" aria-hidden="true" />}
          <strong>{message.title}</strong>
          {'text' in message && message.text && <span>{message.text}</span>}
        </div>
      )}
      {ripple && (
        <div key={ripple.key} className="screen-tap" data-double={ripple.double ? 'true' : undefined} style={{ left: `${ripple.x}px`, top: `${ripple.y}px` }} aria-hidden="true" />
      )}
      {viewOnly && <div className="screen-mode-badge" aria-hidden="true">View only</div>}
      {liveShown && <div className="screen-live-badge" aria-hidden="true">Live</div>}
      {notice && <div className="screen-notice">{notice}</div>}
    </div>
  )
}

/**
 * One finger pans (when zoomed), two pinch: the picture's own, sent nowhere. Unless View only: a deliberate single tap
 * (short, still, alone) clicks once the double-tap window has passed, a double tap double-clicks where the first tap was
 * (the single click it started is withdrawn, so nothing is clicked twice over), and a long press (still, alone) moves the
 * pointer there. In View only a double tap zooms in or back out instead. Any other touch, a pan, a pinch, a cancellation,
 * a resize or another picture shape cancels a tap or press still waiting, so a gesture never turns into a click.
 */
function useGestures(
  box: RefObject<HTMLDivElement | null>,
  viewRef: RefObject<View>,
  boxRef: RefObject<Size>,
  pictureRef: RefObject<Size | null>,
  setView: (view: View) => void,
  act: RefObject<((at: Point, action: PointAction) => void) | null>,
) {
  const pointers = useRef(new Map<number, Point>())
  const pendingTap = useRef<ReturnType<typeof setTimeout> | null>(null)
  const pendingPress = useRef<ReturnType<typeof setTimeout> | null>(null)
  const cancelPress = useCallback(() => {
    if (pendingPress.current !== null) clearTimeout(pendingPress.current)
    pendingPress.current = null
  }, [])
  const cancelTap = useCallback(() => {
    if (pendingTap.current !== null) clearTimeout(pendingTap.current)
    pendingTap.current = null
    cancelPress()
  }, [cancelPress])
  useEffect(() => cancelTap, [cancelTap])
  const pinch = useRef<{ distance: number; middle: Point; view: View } | null>(null)
  const tap = useRef<{ at: Point; time: number; moved: boolean; pressed: boolean } | null>(null)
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
    // Any new touch ends a tap still waiting: it may be a double tap's second, a pan or a pinch.
    cancelTap()
    if (!pictureRef.current) return
    event.currentTarget.setPointerCapture(event.pointerId)
    const at = local(event)
    pointers.current.set(event.pointerId, at)
    if (pointers.current.size === 2) {
      tap.current = null
      startPinch()
    } else if (pointers.current.size === 1) {
      const started = { at, time: event.timeStamp, moved: false, pressed: false }
      tap.current = started
      if (act.current) {
        pendingPress.current = setTimeout(() => {
          pendingPress.current = null
          if (tap.current !== started || started.moved || pointers.current.size !== 1) return
          started.pressed = true // Its release is no tap.
          act.current?.(started.at, 'move')
        }, LONG_PRESS_MS)
      }
    }
  }

  const onPointerMove = (event: ReactPointerEvent) => {
    const previous = pointers.current.get(event.pointerId)
    const picture = pictureRef.current
    if (!previous || !picture) return
    const at = local(event)
    pointers.current.set(event.pointerId, at)
    if (tap.current && distance(at, tap.current.at) > 10) {
      tap.current.moved = true
      cancelPress()
    }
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
    cancelPress()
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
    if (event.type !== 'pointerup' || !ended || ended.moved || ended.pressed || event.timeStamp - ended.time > 300 || !picture) return
    const previous = lastTap.current
    if (previous && ended.time - previous.time < DOUBLE_TAP_MS && distance(previous.at, ended.at) < 40) {
      lastTap.current = null
      // The first tap's click never went out (this tap's touch withdrew it): one double click at the first tap's spot, as
      // a mouse double-clicks where it stands. In View only, the picture's own double tap: zoom.
      if (act.current) act.current(previous.at, 'double')
      else setView(toggleZoom(viewRef.current, ended.at, boxRef.current, picture))
    } else {
      lastTap.current = { at: ended.at, time: ended.time }
      if (act.current) {
        // Clicks once a second tap can no longer come (the window counts from the first touch, as the double tap does).
        const wait = Math.max(0, DOUBLE_TAP_MS - (event.timeStamp - ended.time))
        pendingTap.current = setTimeout(() => {
          pendingTap.current = null
          act.current?.(ended.at, 'click')
        }, wait)
      }
    }
  }

  return { onPointerDown, onPointerMove, onPointerUp: onPointerEnd, onPointerCancel: onPointerEnd, onLostPointerCapture: onPointerEnd, cancelTap }
}

/**
 * Two taps starting closer than this (and 40 px apart) are a double tap: a double click (View only: zoom). A single tap
 * clicks only once this has passed since its touch began, so it is never the first half of a double click: about 0.2 s
 * after the finger lifts, for a usual tap (as in M2.2's first build). Windows' own double-click time is longer (500 ms by
 * default), so two taps just past this still reach it as two clicks it may join.
 */
const DOUBLE_TAP_MS = 300

/** A finger held still this long moves the pointer there without clicking (hover). */
const LONG_PRESS_MS = 500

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

/** What a tap did on this phone, when it didn't reach the PC. */
function tapWords(outcome: PointCheck): string | null {
  switch (outcome) {
    case 'ok':
    case 'busy':
      return null
    case 'stale':
      return 'That picture is too old to click on. Here comes a fresh one: tap again once it shows.'
    case 'no_picture':
      return 'Wait for the picture, then tap.'
    default:
      return 'Clicking needs a current picture of your PC.'
  }
}

/** Why the PC didn't act on a tap, in the owner's words. Nothing was clicked in any of these. */
function pointWords(error: string | null): string {
  switch (error) {
    case 'changed':
      return 'Something changed there on your PC, so nothing was clicked. Look at the new picture and tap again.'
    case 'stale':
      return 'That picture was too old to click on, so nothing was clicked. Tap again on the fresh one.'
    case 'display_changed':
      return 'The display changed since that picture, so nothing was clicked. Tap again on the fresh one.'
    case 'locked':
      return 'Your PC is locked: nothing was clicked.'
    case 'button_held':
      return 'A mouse button is held (drag lock). Release it, then tap again.'
    case 'disabled':
      return 'Screen Preview is off on your PC.'
    case 'timeout':
      return "Your PC didn't answer. The click may not have happened."
    default:
      return "Windows didn't click there."
  }
}

/** Why Live stopped or paused, or null when there is nothing to say. */
function liveWords(live: LiveSnapshot): string | null {
  if (live.state === 'paused') return 'Live is paused while your PC is locked. It goes on by itself once you unlock it.'
  if (live.state === 'off' && live.reason === 'background') return 'Live stopped while Companion was in the background.'
  if (live.state !== 'stopped') return null
  switch (live.reason) {
    case 'stopped':
    case null:
      return null
    case 'unsupported':
      return 'Live needs a newer browser (iOS 16.4 or later). Auto Refresh still works.'
    case 'unavailable':
      return "Live isn't available on your PC (no H.264 encoder). Auto Refresh still works."
    case 'disabled':
      return 'Screen Preview is off on your PC.'
    case 'busy':
      return 'Live is in use elsewhere on your PC. Try again in a moment.'
    case 'disconnected':
      return 'Live stopped: not connected to your PC.'
    case 'decoder':
      return `Live couldn't be shown on this device (${live.lastError ?? 'its video decoder refused it'}). Try 1080p, or Auto Refresh.`
    default:
      return "Live stopped: your PC couldn't keep it going. Tap Live to start it again."
  }
}

function liveFooter(live: LiveSnapshot, diagnostics: boolean): string {
  if (live.state === 'starting' || live.shownSeq === null) {
    // Nothing shown yet: say how far it got, so a device that can't show it can be told apart from a slow start.
    if (live.received === 0) return 'Starting Live…'
    const error = live.lastError ? ` · ${live.lastError}` : ''
    return `Starting Live… ${live.received} received, ${live.decoded} decoded (${live.codec ?? 'no codec yet'})${error}`
  }
  if (live.state === 'paused') return 'Live paused: your PC is locked.'
  const fps = live.fps === null ? '' : ` · ${Math.round(live.fps)} fps`
  const base = `Live${fps} · ${live.width} × ${live.height}`
  if (!diagnostics) return base
  const stats = live.stats
  const pc = stats ? ` · PC ${stats.captureMs}+${stats.encodeMs} ms · ${(stats.kbps / 1000).toFixed(1)} Mbit/s · round trip ${Math.round(stats.rttMs)} ms` : ''
  const decode = (live.decodeMs === null ? '' : ` · decoded in ${live.decodeMs} ms`) + (live.lastError ? ` · ${live.lastError}` : '')
  return `${base}${decode}${pc}`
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
