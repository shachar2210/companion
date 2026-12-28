// Screen Preview (M2.1): the phone's side. One picture at a time over the session's own WebSocket: a JSON
// screen.frame header, then its binary parts. See docs/screen-preview.md and the fixtures' `screen` section.

import {
  SCREEN_AUTO_REFRESH_MS,
  SCREEN_AUTO_REFRESH_RATES,
  SCREEN_CAPTURE_TIMEOUT_MS,
  SCREEN_PART_BYTES,
  SCREEN_CLICK_MAX_AGE_MS,
  SCREEN_POINT_MAX_AGE_MS,
  type PointAction,
  type ClientMessage,
  type HostMessage,
  type ScreenDisplay,
  type ScreenQuality,
} from './protocol'

/**
 * A picture: the JPEG as the PC sent it (`blob`, what Save/Share exports) and a blob: URL to show it. Both live only in
 * this page's memory: never stored, cached or sent anywhere.
 */
export interface ScreenImage {
  /** The PC's frame id (the capture request's id): what pointing from this picture names. */
  id: number
  url: string
  blob: Blob
  width: number
  height: number
  display: number
  quality: ScreenQuality
  /** When it arrived (Date.now()). */
  receivedAt: number
  /** From the request to the last part, in ms. */
  elapsedMs: number
}

/**
 * Why there is no new picture. The PC's codes (locked, failed…), plus this page's own: the PC didn't answer in time,
 * or the connection is gone.
 */
/**
 * A tap on the picture (M2.2): a click there, or (a long press) the pointer moved there; its place on the picture
 * (fractions) and what the PC did with it.
 */
export interface Pointing {
  id: number
  action: PointAction
  /** The picture tapped: a still picture's frame id, or a live frame's seq (`live` true), and its display. */
  frame: number
  live: boolean
  display: number
  x: number
  y: number
  state: 'pending' | 'moved' | 'refused'
  /** The PC's code when refused (a newer PC may send another), or 'timeout'. */
  error: string | null
}

/**
 * Whether a tap may point now. 'stale': the picture is older than the PC would accept (a fresh one is fetched instead);
 * 'no_picture': none yet, or not of the chosen display; 'unavailable': disconnected, off, locked or another problem;
 * 'busy': the previous pointing hasn't been answered.
 */
export type PointCheck = 'ok' | 'stale' | 'no_picture' | 'unavailable' | 'busy'

export type ScreenProblem = 'disabled' | 'locked' | 'no_display' | 'too_large' | 'failed' | 'timeout' | 'disconnected'

/** Auto Refresh's pictures a second, as the owner chose it (1, the default; 2; 4). */
export type AutoRate = (typeof SCREEN_AUTO_REFRESH_RATES)[number]

export function isAutoRate(value: unknown): value is AutoRate {
  return SCREEN_AUTO_REFRESH_RATES.some((rate) => rate === value)
}

export interface ScreenSnapshot {
  /** The preview is open on this phone. */
  open: boolean
  /** The PC's answer to opening: whether the owner allows Screen Preview there; null until it answered. */
  enabled: boolean | null
  displays: readonly ScreenDisplay[]
  /** The display asked for (an index into displays). */
  display: number
  image: ScreenImage | null
  /** A picture was asked for and hasn't arrived yet. */
  loading: boolean
  problem: ScreenProblem | null
  auto: boolean
  /** Auto Refresh was turned off because the app went to the background, so the preview can say why. */
  autoPaused: boolean
  /**
   * What Save/Share exports: the picture shown when it is full quality, else a full-quality picture made for sharing
   * while Auto Refresh showed light ones (see {@link ScreenPreviewClient.prepareShare}). Null: nothing to share yet.
   */
  shareable: ScreenImage | null
  /** A full-quality picture for Save/Share is on its way. */
  preparing: boolean
  /** Auto Refresh's chosen pictures a second. */
  rate: AutoRate
  /**
   * Auto Refresh's pictures a second over the last few, once there are enough to tell; null otherwise. Below `rate`
   * when the PC, the connection or this phone can't keep up (see {@link ScreenPreviewClient}).
   */
  achievedRate: number | null
  /** The last picture: from its last part to on screen (decoded and shown), in ms; null until it showed. */
  shownMs: number | null
  /** The last pointing from the picture, or null. */
  pointing: Pointing | null
}

export interface ScreenEnvironment {
  setTimeout(callback: () => void, ms: number): unknown
  clearTimeout(handle: unknown): void
  now(): number
  createUrl(blob: Blob): string
  revokeUrl(url: string): void
}

const browserEnvironment: ScreenEnvironment = {
  setTimeout: (callback, ms) => setTimeout(callback, ms),
  clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
  now: () => Date.now(),
  createUrl: (blob) => URL.createObjectURL(blob),
  revokeUrl: (url) => URL.revokeObjectURL(url),
}

const CLOSED: ScreenSnapshot = {
  open: false,
  enabled: null,
  displays: [],
  display: 0,
  image: null,
  loading: false,
  problem: null,
  auto: false,
  autoPaused: false,
  shareable: null,
  preparing: false,
  rate: 1,
  achievedRate: null,
  shownMs: null,
  pointing: null,
}

const PC_PROBLEMS = ['disabled', 'locked', 'no_display', 'too_large', 'failed'] as const satisfies readonly ScreenProblem[]

/** A busy answer (rare: the previous picture's last part had just left) is retried once, after this. */
const BUSY_RETRY_MS = 500

/** Pointing is answered at once on the PC's receive loop; no answer after this means trouble, and nothing more is assumed. */
const POINT_TIMEOUT_MS = 5000

/** A picture that hasn't shown after this counts as shown (a hidden page, a picture that won't decode), and as slow. */
const SHOWN_WAIT_MS = 1000

/** Auto Refresh's achieved rate is measured over this many pictures. */
const RATE_WINDOW = 6

/** The picture whose parts are arriving: kept only until it is complete. A stale one is counted off and dropped. */
interface Assembly {
  id: number
  parts: number
  bytes: number
  received: number
  chunks: ArrayBuffer[] | null
  frame: { width: number; height: number; display: number } | null
}

/**
 * Screen Preview's state on the phone. It never stacks requests: there is at most one capture in flight. Auto Refresh
 * asks for the next picture only after the previous one arrived and showed, and no sooner than both
 * <ul>
 * <li>1/rate after the previous request started (rate: the owner's choice, 1 a second by default), and</li>
 * <li>as long after it showed as pictures recently took from request to screen (smoothed), so the connection
 * carries pictures at most about half the time and the touchpad's and keyboard's messages always find it idle.</li>
 * </ul>
 * A slow PC, connection or phone therefore slows Auto Refresh down by itself, and it speeds up again when they recover.
 * Closing the preview, a disconnection or the app going to the background stops Auto Refresh at once. React reads it
 * through subscribe/getSnapshot (useSyncExternalStore).
 */
export class ScreenPreviewClient {
  private readonly listeners = new Set<() => void>()
  private snapshot: ScreenSnapshot = CLOSED
  private connected = false
  private available = false
  private nextId = 0
  private pending: { id: number; startedAt: number; busyRetried: boolean; quality: ScreenQuality } | null = null
  /** A full-quality picture is wanted next (Save/Share asked while another picture was on its way). */
  private wantFull = false
  /** The shareable picture was made for Save/Share: it stays shareable until shared, even as Auto Refresh goes on. */
  private prepared = false
  private assembly: Assembly | null = null
  private timeout: unknown = null
  private nextTimer: unknown = null
  private lastStartedAt = -Infinity
  /** Another display was chosen while a picture was on its way: ask again once it is answered. */
  private again = false
  /** The picture that arrived and hasn't shown yet: Auto Refresh waits for it (or SHOWN_WAIT_MS). */
  private showing: { url: string; startedAt: number; arrivedAt: number } | null = null
  private shownTimer: unknown = null
  private nextPointId = 0
  /** Live video is on: no Auto Refresh, no fresh picture after a click (Live shows it). */
  private liveMode = false
  private pointTimer: unknown = null
  /** Recent pictures' time from request to screen, smoothed; null before the first. */
  private busyMs: number | null = null
  /** When recent Auto Refresh pictures showed, to tell the achieved rate. */
  private autoShown: number[] = []
  /** M2.6: Companion is in the background, maybe still connected: the PC mustn't show this phone as viewing. */
  private hidden = false

  private readonly send: (message: ClientMessage) => void
  private readonly env: ScreenEnvironment

  constructor(send: (message: ClientMessage) => void, env: ScreenEnvironment = browserEnvironment) {
    this.send = send
    this.env = env
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): ScreenSnapshot => this.snapshot

  /** The session in control has the screen feature (HTTPS, paired over HTTPS, an approved network). */
  get isAvailable(): boolean {
    return this.connected && this.available
  }

  // ---- The connection

  sessionStarted(features: readonly string[]): void {
    this.connected = true
    this.available = features.includes('screen')
    if (this.snapshot.open && this.available && !this.hidden) {
      // Reopened after a reconnection: the PC hears it again (it forgot with the old session), then a fresh picture follows.
      this.reopen()
    }
  }

  private reopen(): void {
    this.update({ enabled: null, problem: null })
    this.send({ type: 'screen.open' })
  }

  /** The session ended: nothing in flight survives it, and Auto Refresh stops (the owner turns it on again). */
  sessionEnded(): void {
    const wasConnected = this.connected
    this.connected = false
    this.available = false
    this.dropPending()
    this.assembly = null
    this.clearNext()
    this.clearShowing()
    this.autoShown = []
    this.dropPointing()
    if (this.snapshot.open && wasConnected) this.update({ loading: false, auto: false, problem: 'disconnected' })
    else if (this.snapshot.loading || this.snapshot.auto) this.update({ loading: false, auto: false })
  }

  // ---- The owner's taps

  open(): void {
    if (this.snapshot.open) return
    this.again = false
    this.wantFull = false
    this.busyMs = null
    this.autoShown = []
    this.update({ ...CLOSED, open: true, display: this.snapshot.display, rate: this.snapshot.rate, problem: this.isAvailable ? null : 'disconnected' })
    if (this.isAvailable) this.send({ type: 'screen.open' })
  }

  /** Closes the preview: the PC stops showing this phone as viewing, and the picture is let go. */
  close(): void {
    if (!this.snapshot.open) return
    if (this.isAvailable) this.send({ type: 'screen.close' })
    this.dropPending()
    this.clearNext()
    this.clearShowing()
    this.autoShown = []
    this.dropPointing()
    this.again = false
    this.wantFull = false
    this.prepared = false
    this.liveMode = false
    // Parts of a picture still on its way are counted off and dropped (or the PC's refusal ends it).
    if (this.assembly) this.assembly = { ...this.assembly, chunks: null, frame: null }
    this.dropPictures()
    this.update({ ...CLOSED, display: this.snapshot.display, rate: this.snapshot.rate })
  }

  /** The owner asked for a picture: full quality. */
  refresh(): void {
    if (!this.canAsk() || this.pending) return
    this.request('full')
  }

  /**
   * Save/Share needs a full-quality picture and the shown one is a light Auto Refresh picture: ask for a full one (next,
   * if a picture is on its way). It becomes {@link ScreenSnapshot.shareable}; sharing it then takes another tap, which iOS
   * requires (a share must start from a tap, and the picture takes longer than a tap's allowance to arrive).
   */
  prepareShare(): void {
    if (!this.canAsk() || this.snapshot.preparing || (!this.liveMode && this.snapshot.image?.quality === 'full')) return
    this.update({ preparing: true })
    if (this.pending) this.wantFull = true
    else this.request('full')
  }

  setAuto(on: boolean): void {
    if (on === this.snapshot.auto) return
    this.clearNext()
    this.autoShown = []
    this.update({ auto: on && this.canAsk(), autoPaused: false, achievedRate: null })
    if (this.snapshot.auto && !this.pending) this.scheduleNext()
  }

  /** The owner's Auto Refresh rate (pictures a second). Anything but 1, 2 or 4 is ignored. Applies from the next picture. */
  setAutoRate(rate: number): void {
    if (!isAutoRate(rate) || rate === this.snapshot.rate) return
    this.autoShown = []
    this.update({ rate, achievedRate: null })
    if (this.snapshot.auto && !this.pending && !this.showing && this.nextTimer !== null) this.scheduleNext()
  }

  /**
   * The page shows the picture at `url` (its image loaded, or failed to): Auto Refresh may ask for the next one. Until
   * then it waits, so a phone that can't decode and show pictures as fast as they come slows Auto Refresh down.
   */
  pictureShown(url: string): void {
    const showing = this.showing
    if (!showing || showing.url !== url) return
    this.finishShowing(this.env.now())
  }

  selectDisplay(display: number): void {
    if (display === this.snapshot.display || display < 0 || display >= Math.max(1, this.snapshot.displays.length)) return
    this.prepared = false
    this.update({ display, shareable: null })
    if (this.pending) this.again = true
    else this.refresh()
  }

  /**
   * The owner shared the picture (or it went to downloads): one made for Save/Share is used up, so the next Share gets
   * a fresh one. The picture on screen, when full quality, stays shareable.
   */
  shared(): void {
    if (!this.prepared) return
    this.prepared = false
    if (this.snapshot.shareable && this.snapshot.shareable !== this.snapshot.image) this.update({ shareable: null })
  }

  /**
   * How old `image` is at most, in ms: since it arrived, plus the whole time from asking for it to its arrival (its
   * capture happened somewhere in between). Generous on purpose: the phone never points at a picture the PC would
   * still call fresh by a smaller margin than the network's delay.
   */
  pictureAge(image: ScreenImage): number {
    return Math.max(0, this.env.now() - image.receivedAt) + image.elapsedMs
  }

  /**
   * Whether a tap on still picture `image` may act now (see {@link PointCheck}). A click wants a fresher picture than a
   * hover: what was under the finger may have changed.
   */
  pointCheck(image: ScreenImage | null = this.snapshot.image, action: PointAction = 'click'): PointCheck {
    const s = this.snapshot
    if (!this.canAsk() || s.problem !== null) return 'unavailable'
    if (!image || image.display !== s.display || s.image?.display !== s.display) return 'no_picture'
    if (s.pointing?.state === 'pending') return 'busy'
    if (this.pictureAge(image) > (action === 'move' ? SCREEN_POINT_MAX_AGE_MS : SCREEN_CLICK_MAX_AGE_MS)) return 'stale'
    return 'ok'
  }

  /**
   * The owner tapped still picture `image` at (x, y), fractions of the picture: a click there, or (`move`, a long press)
   * the pointer moved there. The PC checks the picture again (fresh, the display and the window under the point
   * unchanged) and maps it to its display. A picture too old isn't used: a fresh one is fetched instead, for the owner
   * to tap again. Returns what happened to the tap.
   */
  pointAt(image: ScreenImage, x: number, y: number, action: PointAction = 'click'): PointCheck {
    if (!(x >= 0 && x < 1 && y >= 0 && y < 1)) return 'no_picture'
    const check = this.pointCheck(image, action)
    if (check === 'stale' && !this.pending) this.request('full')
    if (check !== 'ok') return check
    this.sendPoint({ frame: image.id, live: false, display: image.display }, x, y, action)
    return 'ok'
  }

  /**
   * The owner tapped Live's frame `seq` (of `display`) at (x, y): as {@link pointAt}, checked by the PC against that
   * frame (it counts until the desktop changes, then a moment longer).
   */
  pointAtLive(seq: number, display: number, x: number, y: number, action: PointAction = 'click'): PointCheck {
    if (!(x >= 0 && x < 1 && y >= 0 && y < 1)) return 'no_picture'
    if (!this.canAsk()) return 'unavailable'
    if (this.snapshot.pointing?.state === 'pending') return 'busy'
    this.sendPoint({ frame: seq, live: true, display }, x, y, action)
    return 'ok'
  }

  /** Live is on (or off): Auto Refresh stops, and Save/Share wants a picture made for it (never one from before). */
  liveChanged(active: boolean): void {
    if (active === this.liveMode) return
    this.liveMode = active
    this.prepared = false
    if (active) {
      this.setAuto(false)
      this.update({ shareable: null })
    } else if (this.canAsk() && !this.pending) {
      this.request('full') // Back to pictures: a fresh one, not the one from before Live.
    }
  }

  private sendPoint(target: { frame: number; live: boolean; display: number }, x: number, y: number, action: PointAction): void {
    this.clearPointTimer()
    const id = ++this.nextPointId
    this.update({ pointing: { id, action, frame: target.frame, live: target.live, display: target.display, x, y, state: 'pending', error: null } })
    this.pointTimer = this.env.setTimeout(() => {
      this.pointTimer = null
      const pointing = this.snapshot.pointing
      if (pointing?.id === id && pointing.state === 'pending') this.update({ pointing: { ...pointing, state: 'refused', error: 'timeout' } })
    }, POINT_TIMEOUT_MS)
    this.send(target.live ? { type: 'screen.point', id, live: target.frame, x, y, action } : { type: 'screen.point', id, frame: target.frame, x, y, action })
  }

  /**
   * M2.6: the session goes on while Companion is in the background (its Lock Screen controls): the PC hears that nobody views
   * its screen there, and an open preview starts again with a fresh picture once Companion is in front.
   */
  background(hidden: boolean): void {
    if (hidden === this.hidden) return
    this.hidden = hidden
    if (!this.snapshot.open || !this.isAvailable) return
    if (!hidden) {
      this.reopen()
      return
    }
    this.pageHidden()
    this.dropPending() // A picture still on its way is dropped when it arrives.
    this.dropPointing()
    this.wantFull = false
    this.update({ preparing: false })
    this.send({ type: 'screen.close' })
  }

  /** The app went to the background (or the screen locked): stop asking at once. */
  pageHidden(): void {
    if (!this.snapshot.auto) return
    this.clearNext()
    this.autoShown = []
    this.update({ auto: false, autoPaused: true, achievedRate: null })
  }

  // ---- The PC's answers

  handle(message: Extract<HostMessage, { type: 'screen.state' | 'screen.frame' | 'screen.refused' | 'screen.pointed' | 'screen.point_refused' }>): void {
    switch (message.type) {
      case 'screen.state':
        this.onState(message.enabled, message.displays)
        break
      case 'screen.frame':
        this.onFrame(message)
        break
      case 'screen.refused':
        this.onRefused(message.id, message.error)
        break
      case 'screen.pointed':
      case 'screen.point_refused':
        this.onPointAnswer(message.id, message.type === 'screen.pointed' ? null : message.error)
        break
    }
  }

  /** A binary message: the next part of the picture announced by the last screen.frame. Anything else is ignored. */
  binary(data: ArrayBuffer): void {
    const assembly = this.assembly
    if (!assembly) return
    if (data.byteLength === 0 || data.byteLength > SCREEN_PART_BYTES) {
      this.failPicture(assembly.id)
      return
    }
    assembly.received += 1
    assembly.chunks?.push(data)
    if (assembly.received < assembly.parts) return
    this.assembly = null
    if (!assembly.chunks || !assembly.frame || this.pending?.id !== assembly.id) return
    const blob = new Blob(assembly.chunks, { type: 'image/jpeg' })
    if (blob.size !== assembly.bytes) {
      this.failPicture(assembly.id)
      return
    }
    const previous = this.snapshot.image
    const quality = this.pending.quality
    const now = this.env.now()
    const image: ScreenImage = { id: assembly.id, url: this.env.createUrl(blob), blob, ...assembly.frame, quality, receivedAt: now, elapsedMs: Math.max(0, now - this.pending.startedAt) }
    const startedAt = this.pending.startedAt
    this.finishPending()
    // Auto Refresh's next request waits until this one shows (pictureShown), or SHOWN_WAIT_MS.
    this.clearShowing()
    this.showing = { url: image.url, startedAt, arrivedAt: now }
    this.shownTimer = this.env.setTimeout(() => {
      this.shownTimer = null
      if (this.showing?.url === image.url) this.finishShowing(this.env.now())
    }, SHOWN_WAIT_MS)
    // What Save/Share exports: the picture shown when it is full quality. A newer light picture makes an older full one
    // stale, unless it was made for Save/Share (the owner tapped Share for it); a light one is never exported.
    let shareable: ScreenImage | null
    // During Live only a picture made for Save/Share counts: Live shows the screen as it is now, so a full picture
    // fetched for another reason (another display) may already be out of date when shared.
    if (quality === 'full' && (!this.liveMode || this.snapshot.preparing)) {
      shareable = image
      this.prepared = this.snapshot.preparing
    } else {
      shareable = this.prepared && this.snapshot.shareable?.display === image.display ? this.snapshot.shareable : null
      if (!shareable) this.prepared = false
    }
    this.update({ image, loading: false, problem: null, shareable, preparing: this.snapshot.preparing && quality !== 'full', shownMs: null })
    if (previous) this.env.revokeUrl(previous.url)
    this.afterAnswer()
  }

  // ---- Internals

  private onState(enabled: boolean, displays: ScreenDisplay[]): void {
    if (!this.snapshot.open) return
    const display = this.snapshot.display < displays.length ? this.snapshot.display : 0
    if (!enabled) {
      // Off on the PC: nothing more is asked for (a picture on its way is refused by the PC too), and the pictures this
      // phone has are let go: the owner withdrew the permission.
      this.clearNext()
      this.clearShowing()
      this.dropPointing()
      this.dropPending()
      this.wantFull = false
      this.prepared = false
      this.dropPictures()
      this.update({ enabled: false, displays: [], display: 0, image: null, shareable: null, preparing: false, loading: false, auto: false, problem: 'disabled' })
      return
    }
    const first = this.snapshot.enabled !== true
    this.update({ enabled: true, displays, display, problem: this.snapshot.problem === 'disabled' || this.snapshot.problem === 'disconnected' ? null : this.snapshot.problem })
    if (first && !this.pending) this.request('full')
  }

  /**
   * The PC's answer to pointing. Moved: without Auto Refresh, one fresh picture follows, so the owner sees where the
   * pointer went before clicking. A picture the PC found too old or whose display changed: a fresh one too.
   */
  private onPointAnswer(id: number, error: string | null): void {
    const pointing = this.snapshot.pointing
    if (pointing?.id !== id || pointing.state !== 'pending') return
    this.clearPointTimer()
    this.update({ pointing: { ...pointing, state: error === null ? 'moved' : 'refused', error } })
    // A fresh picture shows what the click did (or what is there now), unless Auto Refresh or Live already will.
    const fresh = error === null || error === 'stale' || error === 'display_changed' || error === 'changed'
    if (fresh && !this.snapshot.auto && !this.liveMode && !this.pending && this.canAsk()) this.request('full')
  }

  private clearPointTimer(): void {
    if (this.pointTimer !== null) this.env.clearTimeout(this.pointTimer)
    this.pointTimer = null
  }

  /** Forgets the last pointing: closing, a disconnection, the PC turning Screen Preview off. */
  private dropPointing(): void {
    this.clearPointTimer()
    if (this.snapshot.pointing) this.update({ pointing: null })
  }

  private onFrame(frame: Extract<HostMessage, { type: 'screen.frame' }>): void {
    const current = this.pending?.id === frame.id && this.snapshot.open
    this.assembly = {
      id: frame.id,
      parts: frame.parts,
      bytes: frame.bytes,
      received: 0,
      chunks: current ? [] : null,
      frame: current ? { width: frame.width, height: frame.height, display: frame.display } : null,
    }
    // The displays as they were at this capture (one may have been added or unplugged since the preview opened).
    if (current && frame.displays.length > 0) {
      this.update({ displays: frame.displays, display: this.snapshot.display < frame.displays.length ? this.snapshot.display : 0 })
    }
  }

  private onRefused(id: number, error: string): void {
    if (this.assembly?.id === id) this.assembly = null
    const pending = this.pending
    if (pending?.id !== id) return
    if (error === 'busy' && !pending.busyRetried) {
      // The PC was still finishing the previous picture: try once more, a little later.
      this.clearTimeout()
      this.clearNext()
      this.nextTimer = this.env.setTimeout(() => {
        this.nextTimer = null
        if (this.pending?.id !== id || !this.canAsk()) return
        const quality = this.pending.quality
        this.pending = null
        this.request(quality, true)
      }, BUSY_RETRY_MS)
      return
    }
    const quality = pending.quality
    this.finishPending()
    // The PC's own words where this page has them; anything else (a newer PC's code included) reads as a failure.
    const problem: ScreenProblem = PC_PROBLEMS.find((p) => p === error) ?? 'failed'
    this.update({ loading: false, problem, ...(quality === 'full' && { preparing: false }), ...(problem === 'disabled' && { enabled: false, auto: false }) })
    this.afterAnswer()
  }

  private request(quality: ScreenQuality, busyRetried = false): void {
    this.clearNext()
    const id = ++this.nextId
    this.lastStartedAt = this.env.now()
    this.pending = { id, startedAt: this.lastStartedAt, busyRetried, quality }
    this.timeout = this.env.setTimeout(() => {
      this.timeout = null
      if (this.pending?.id !== id) return
      // No answer in time: give up on it; its parts, should they still come, are dropped.
      this.pending = null
      this.update({ loading: false, problem: 'timeout', ...(quality === 'full' && { preparing: false }) })
      this.afterAnswer()
    }, SCREEN_CAPTURE_TIMEOUT_MS)
    this.update({ loading: true })
    this.send({ type: 'screen.capture', id, display: this.snapshot.display, quality })
  }

  /** After any answer: another display was chosen meanwhile, or Auto Refresh asks for the next one. */
  private afterAnswer(): void {
    if (this.wantFull) {
      this.wantFull = false
      if (this.canAsk()) {
        this.request('full')
        return
      }
      this.update({ preparing: false })
    }
    if (this.again) {
      this.again = false
      this.refresh()
      return
    }
    // Auto Refresh goes on once the picture shows (pictureShown or SHOWN_WAIT_MS), or now after a refusal or timeout.
    if (this.snapshot.auto && !this.showing) this.scheduleNext()
  }

  /** The picture showed (or the wait ran out): note how long it took, and let Auto Refresh go on. */
  private finishShowing(at: number): void {
    const showing = this.showing!
    this.clearShowing()
    const busy = Math.max(0, at - showing.startedAt)
    this.busyMs = this.busyMs === null ? busy : (this.busyMs + busy) / 2
    let achievedRate = this.snapshot.achievedRate
    if (this.snapshot.auto) {
      this.autoShown = [...this.autoShown, at].slice(-RATE_WINDOW)
      const first = this.autoShown[0]!
      achievedRate = this.autoShown.length >= 3 && at > first ? ((this.autoShown.length - 1) * 1000) / (at - first) : null
    }
    this.update({ shownMs: Math.max(0, at - showing.arrivedAt), achievedRate })
    if (this.snapshot.auto && !this.pending && this.nextTimer === null) this.scheduleNext()
  }

  private clearShowing(): void {
    if (this.shownTimer !== null) this.env.clearTimeout(this.shownTimer)
    this.shownTimer = null
    this.showing = null
  }

  private scheduleNext(): void {
    this.clearNext()
    if (!this.snapshot.auto || !this.canAsk()) return
    const now = this.env.now()
    // No sooner than the owner's rate allows, and leaving the connection idle at least as long as pictures take.
    const period = this.snapshot.rate === 1 ? SCREEN_AUTO_REFRESH_MS : 1000 / this.snapshot.rate
    const wait = Math.max(0, period - (now - this.lastStartedAt), this.busyMs ?? 0)
    this.nextTimer = this.env.setTimeout(() => {
      this.nextTimer = null
      // Auto Refresh's pictures are the light ones.
      if (this.snapshot.auto && !this.pending && this.canAsk()) this.request('preview')
    }, wait)
  }

  private canAsk(): boolean {
    return this.snapshot.open && this.isAvailable && this.snapshot.enabled === true && !this.hidden
  }

  private failPicture(id: number): void {
    this.assembly = null
    if (this.pending?.id !== id) return
    const quality = this.pending.quality
    this.finishPending()
    this.update({ loading: false, problem: 'failed', ...(quality === 'full' && { preparing: false }) })
    this.afterAnswer()
  }

  private finishPending(): void {
    this.pending = null
    this.clearTimeout()
  }

  private dropPending(): void {
    this.finishPending()
    if (this.snapshot.loading) this.update({ loading: false })
  }

  private clearTimeout(): void {
    if (this.timeout !== null) this.env.clearTimeout(this.timeout)
    this.timeout = null
  }

  private clearNext(): void {
    if (this.nextTimer !== null) this.env.clearTimeout(this.nextTimer)
    this.nextTimer = null
  }

  /** Lets go of every picture this page holds (the URLs; the blobs go with the snapshot). */
  private dropPictures(): void {
    if (this.snapshot.image) this.env.revokeUrl(this.snapshot.image.url)
    const shareable = this.snapshot.shareable
    if (shareable && shareable !== this.snapshot.image) this.env.revokeUrl(shareable.url)
  }

  private update(partial: Partial<ScreenSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}
