// The visible area above the iPhone keyboard, and the typing layout that fits into it.
//
// S2 showed (docs/s2-results.md) that iOS Safari doesn't resize the page for the keyboard:
// - the layout viewport and 100dvh keep their full height;
// - the visual viewport shrinks about 100 ms after the field gets the focus;
// - up to half a second later, Safari scrolls the visible area down 200-330 px to show the field.
//
// A layout that should stay above the keyboard therefore pins itself to `visualViewport` (top =
// offsetTop, height = height) and follows its resize and scroll events, at most once per frame. It
// never changes while a finger is on the touchpad (spec UX rule): changes wait for the touch to end.

export interface VisibleArea {
  width: number
  height: number
  offsetTop: number
}

/** Fixed sizes of the typing layout, in CSS pixels; styles.css uses the same values. */
export interface TypingMetrics {
  /** Space above and below the layout. */
  padding: number
  /** Between the touchpad, the compose row and the key strip. */
  gap: number
  composeRow: number
  strip: number
  /** A touchpad shorter than this isn't shown at all. */
  minPad: number
}

export const TYPING_METRICS: TypingMetrics = {
  padding: 6,
  gap: 6,
  composeRow: 44,
  strip: 44,
  minPad: 120,
}

export interface TypingLayout {
  /** Where the layout starts (Safari's scroll, in layout-viewport pixels) and how tall it is. */
  top: number
  height: number
  /** The touchpad's height: whatever is left. 0 when that is too little to be usable. */
  pad: number
  /** Whether the key strip fits. The compose row is always shown. */
  strip: boolean
}

/** The typing layout for a visible area: the touchpad takes all the height the other rows leave. */
export function typingLayout(area: VisibleArea, metrics: TypingMetrics = TYPING_METRICS): TypingLayout {
  const height = Math.max(0, Math.round(area.height))
  const top = Math.max(0, Math.round(area.offsetTop))
  const inner = height - 2 * metrics.padding
  const strip = inner >= metrics.composeRow + metrics.gap + metrics.strip
  const rest = inner - metrics.composeRow - metrics.gap - metrics.strip - metrics.gap
  return { top, height, pad: strip && rest >= metrics.minPad ? rest : 0, strip }
}

export interface LayoutState {
  /** The compose line has the focus, so the layout is pinned to the visible area above the keyboard. */
  typing: boolean
  area: VisibleArea
}

/**
 * The keyboard counts as open when the visible area is at least this much shorter than the tallest
 * seen at the same width. On the owner's iPhone the keyboard took 303-390 px; a hardware keyboard's
 * shortcut bar is well under this.
 */
export const KEYBOARD_MIN_HEIGHT = 120

export interface LayoutOptions {
  /**
   * Typing also needs the on-screen keyboard to be open, not only the focus (keyboard mode). iOS can
   * hide the keyboard without a blur (after the app was in the background), and the layout must
   * not stay pinned with the status bar hidden then. Safari changes window.innerHeight together
   * with the visible area (S2b recording), so the reference is the tallest area seen at this width.
   */
  requireKeyboard?: boolean
}

/** What LayoutStore reads: window.visualViewport, or a stand-in. */
export interface ViewportSource extends EventTarget {
  readonly width: number
  readonly height: number
  readonly offsetTop: number
}

export interface FrameScheduler {
  request: (callback: () => void) => number
  cancel: (id: number) => void
}

/** window.visualViewport, or, where it doesn't exist, the window itself (never offset). */
export function visibleAreaSource(win: Window): ViewportSource {
  if (win.visualViewport) return win.visualViewport
  const target = new EventTarget()
  win.addEventListener('resize', () => target.dispatchEvent(new Event('resize')))
  return Object.defineProperties(target, {
    width: { get: () => win.innerWidth },
    height: { get: () => win.innerHeight },
    offsetTop: { get: () => 0 },
  }) as ViewportSource
}

const sameArea = (a: VisibleArea, b: VisibleArea) => a.width === b.width && a.height === b.height && a.offsetTop === b.offsetTop

/**
 * The typing layout's state, for React's useSyncExternalStore: whether the compose line has the focus
 * (and, with `requireKeyboard`, the keyboard is open), and the visible area. Viewport events are read
 * once per frame. While held (a finger on the touchpad), nothing changes; the latest state applies
 * when the touch ends.
 */
export class LayoutStore {
  private state: LayoutState
  private focused = false
  private area: VisibleArea
  private held = false
  private frame: number | null = null
  private readonly tallest = new Map<number, number>()
  private readonly listeners = new Set<() => void>()
  private readonly source: ViewportSource
  private readonly scheduler: FrameScheduler
  private readonly requireKeyboard: boolean

  constructor(source: ViewportSource, scheduler: FrameScheduler, options: LayoutOptions = {}) {
    this.source = source
    this.scheduler = scheduler
    this.requireKeyboard = options.requireKeyboard ?? false
    this.area = this.read()
    this.state = { typing: false, area: this.area }
  }

  start(): void {
    this.source.addEventListener('resize', this.onViewport)
    this.source.addEventListener('scroll', this.onViewport)
  }

  stop(): void {
    this.source.removeEventListener('resize', this.onViewport)
    this.source.removeEventListener('scroll', this.onViewport)
    if (this.frame !== null) this.scheduler.cancel(this.frame)
    this.frame = null
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): LayoutState => this.state

  get isHeld(): boolean {
    return this.held
  }

  /** The compose line got (true) or lost (false) the focus. */
  setTyping(focused: boolean): void {
    if (this.focused === focused) return
    this.focused = focused
    this.publish()
  }

  /** Held while a finger is on the touchpad; releasing applies whatever changed meanwhile. */
  hold(held: boolean): void {
    if (this.held === held) return
    this.held = held
    if (!held) this.publish()
  }

  /**
   * Whether the visible area is the keyboard's: at least KEYBOARD_MIN_HEIGHT shorter than the tallest
   * area seen at this width. A width first seen with the keyboard open counts as closed (the full
   * layout, which never hides anything) until the keyboard closes once.
   */
  keyboardOpen(area: VisibleArea = this.area): boolean {
    const tallest = this.tallest.get(Math.round(area.width)) ?? area.height
    return tallest - area.height >= KEYBOARD_MIN_HEIGHT
  }

  private read(): VisibleArea {
    const area = { width: this.source.width, height: this.source.height, offsetTop: this.source.offsetTop }
    const width = Math.round(area.width)
    this.tallest.set(width, Math.max(this.tallest.get(width) ?? 0, area.height))
    return area
  }

  private readonly onViewport = (): void => {
    if (this.frame !== null) return
    this.frame = this.scheduler.request(() => {
      this.frame = null
      const area = this.read()
      if (sameArea(area, this.area)) return
      this.area = area
      this.publish()
    })
  }

  private publish(): void {
    if (this.held) return
    const typing = this.focused && (!this.requireKeyboard || this.keyboardOpen(this.area))
    if (typing === this.state.typing && this.area === this.state.area) return
    this.state = { typing, area: this.area }
    for (const listener of this.listeners) listener()
  }
}

/**
 * Counts fingers on the touchpad (capture phase; nothing is cancelled) and reports when the first
 * touches it and when the last leaves it. `isPad` says whether a pointerdown landed on the pad. A
 * window blur, a page hide and any visibility change clear the count: iOS may never deliver the
 * pointerup of a touch interrupted by the app going to the background, and a lost pointerup must not
 * hold the layout forever.
 */
export function watchPadGestures(
  doc: EventTarget,
  isPad: (event: Event) => boolean,
  onActive: (active: boolean) => void,
  win?: EventTarget,
): () => void {
  const down = new Set<number>()
  const change = (before: number) => {
    if (before > 0 !== down.size > 0) onActive(down.size > 0)
  }
  const pointerId = (event: Event) => (event as Event & { pointerId: number }).pointerId
  const onDown = (event: Event) => {
    if (!isPad(event)) return
    const before = down.size
    down.add(pointerId(event))
    change(before)
  }
  const onUp = (event: Event) => {
    const before = down.size
    if (!down.delete(pointerId(event))) return
    change(before)
  }
  const clear = () => {
    const before = down.size
    down.clear()
    change(before)
  }
  const types = ['pointerup', 'pointercancel', 'lostpointercapture']
  // The options object, not `true`: some EventTarget implementations don't match a boolean on removal.
  const capture = { capture: true }
  doc.addEventListener('pointerdown', onDown, capture)
  for (const type of types) doc.addEventListener(type, onUp, capture)
  doc.addEventListener('visibilitychange', clear)
  win?.addEventListener('blur', clear)
  win?.addEventListener('pagehide', clear)
  return () => {
    doc.removeEventListener('pointerdown', onDown, capture)
    for (const type of types) doc.removeEventListener(type, onUp, capture)
    doc.removeEventListener('visibilitychange', clear)
    win?.removeEventListener('blur', clear)
    win?.removeEventListener('pagehide', clear)
  }
}
