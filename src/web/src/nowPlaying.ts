// Now Playing (M2.5): what plays on the PC and its volume. Pure logic, no React. The phone asks only while its Media page
// is open (about once a second) or its Lock Screen controls run (M2.6, lockScreen.ts: less often), plays the position forward
// between answers, and sends a volume slider's value at most every 100 ms. Artwork arrives once per session and lives here as
// an object URL until the session ends. See docs/buttons.md (Now Playing) and the `media` section of the protocol fixtures.

import type { ClientMessage, HostMessage, MediaAction, MediaSession, MediaVolume } from './protocol'

/** How often the open Media page asks what plays. */
export const MEDIA_POLL_MS = 1000
/** A volume slider sends at most this often while a finger moves it; the last value always goes. */
export const VOLUME_SEND_MS = 100
/** After the owner changed something, the PC's older answers don't undo it on screen for this long. */
export const MEDIA_SETTLE_MS = 1200
/** How many artworks a session keeps (each is a small JPEG). */
export const ART_KEPT = 8

export interface MediaSnapshot {
  /** A session is ready and the PC offers Now Playing. */
  available: boolean
  /** The Media page is open. */
  pageOpen: boolean
  /** The PC answered at least once since the page opened. */
  loaded: boolean
  session: MediaSession | null
  volume: MediaVolume | null
  /** 'disabled' (the owner turned it off on the PC) or 'unavailable' (Windows couldn't say). */
  error: string | null
  /** When the state arrived (now()), to play the position forward. */
  receivedAt: number
  /** The artwork for what plays, as an object URL; null when there is none (yet). */
  art: string | null
}

export interface MediaPort {
  send(message: ClientMessage): void
}

/** M2.6: somebody asks what plays, at a pace that can change, until stopped. */
export interface MediaWatch {
  pace(ms: number): void
  stop(): void
}

export interface MediaEnvironment {
  now(): number
  setInterval(callback: () => void, ms: number): unknown
  clearInterval(handle: unknown): void
  setTimeout(callback: () => void, ms: number): unknown
  clearTimeout(handle: unknown): void
  /** Turns base64 JPEG into something an <img> shows; and lets it go. */
  createUrl(base64: string): string | null
  revokeUrl(url: string): void
}

export const browserMediaEnvironment: MediaEnvironment = {
  now: () => Date.now(),
  setInterval: (callback, ms) => setInterval(callback, ms),
  clearInterval: (handle) => clearInterval(handle as ReturnType<typeof setInterval>),
  setTimeout: (callback, ms) => setTimeout(callback, ms),
  clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
  createUrl: (base64) => {
    try {
      const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0))
      return URL.createObjectURL(new Blob([bytes], { type: 'image/jpeg' }))
    } catch {
      return null
    }
  },
  revokeUrl: (url) => URL.revokeObjectURL(url),
}

type MediaHostMessage = Extract<HostMessage, { type: 'media.state' | 'media.art' }>

const EMPTY: MediaSnapshot = { available: false, pageOpen: false, loaded: false, session: null, volume: null, error: null, receivedAt: 0, art: null }

export class MediaClient {
  private readonly port: MediaPort
  private readonly env: MediaEnvironment
  private readonly listeners = new Set<() => void>()
  /** Artwork by id, for this session, oldest first: the last ART_KEPT (a long listening session lets older ones go). */
  private readonly art = new Map<string, string>()
  private snapshot: MediaSnapshot = EMPTY
  /** Who wants to know what plays: the open Media page, and (M2.6) the Lock Screen controls. */
  private readonly watchers = new Set<{ paceMs: number; page: boolean }>()
  /** M2.6: Companion is in the background: an open Media page doesn't ask there. */
  private hidden = false
  private poll: unknown = null
  /** How often the phone asks now; null while nobody wants to know. */
  private paceMs: number | null = null
  private volumeTimer: unknown = null
  private volumeSentAt = 0
  private pendingLevel: number | null = null
  /** The slider moved while the PC was muted: the next volume message unmutes it too. */
  private pendingUnmute = false
  /** Until when local changes (a tap, the slider) win over the PC's answers. */
  private settleUntil = 0
  private localStatus: string | null = null
  private localLevel: number | null = null
  private localMuted: boolean | null = null

  constructor(port: MediaPort, env: MediaEnvironment = browserMediaEnvironment) {
    this.port = port
    this.env = env
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): MediaSnapshot => this.snapshot

  sessionStarted(features: readonly string[]): void {
    this.update({ available: features.includes('media'), loaded: false })
    this.startPolling(true)
  }

  sessionEnded(): void {
    this.stopPolling()
    this.flushVolume(false)
    this.clearArt()
    this.update({ available: false, loaded: false, session: null, volume: null, error: null, art: null })
  }

  /** The Media page is open: ask now and about once a second until the returned function is called. */
  watch(): () => void {
    return this.follow(MEDIA_POLL_MS, true).stop
  }

  /** M2.6: asks now, then every `paceMs` (or as often as whoever is in the greatest hurry wants), until stopped. */
  follow(paceMs: number, page = false): MediaWatch {
    const watcher = { paceMs, page }
    this.watchers.add(watcher)
    this.watchersChanged()
    return {
      pace: (ms) => {
        if (ms === watcher.paceMs) return
        watcher.paceMs = ms
        this.watchersChanged()
      },
      stop: () => {
        if (this.watchers.delete(watcher)) this.watchersChanged()
      },
    }
  }

  /** M2.6: Companion went to the background or is in front again: only the Lock Screen controls ask in the background. */
  pageHidden(hidden: boolean): void {
    if (hidden === this.hidden) return
    this.hidden = hidden
    this.watchersChanged()
  }

  handle(message: MediaHostMessage): void {
    if (message.type === 'media.art') {
      if (!this.art.has(message.id)) {
        const url = this.env.createUrl(message.data)
        if (url) this.art.set(message.id, url)
        // The PC sends each picture once per session; a few recent ones are kept for skipping back.
        for (const [id, old] of this.art) {
          if (this.art.size <= ART_KEPT) break
          if (old === this.snapshot.art) continue
          this.env.revokeUrl(old)
          this.art.delete(id)
        }
      }
      return
    }
    const now = this.env.now()
    const settling = now < this.settleUntil
    let session = message.session
    let volume = message.volume
    if (settling) {
      // What the owner just did shows until the PC has caught up (apps take a moment to say so).
      if (session && this.localStatus) session = { ...session, status: this.localStatus }
      if (volume && (this.localLevel !== null || this.localMuted !== null)) volume = { level: this.localLevel ?? volume.level, muted: this.localMuted ?? volume.muted }
    } else {
      this.localStatus = null
      this.localLevel = null
      this.localMuted = null
    }
    this.update({
      loaded: true,
      session,
      volume,
      error: message.error ?? null,
      receivedAt: now,
      art: session?.art ? (this.art.get(session.art) ?? null) : null,
    })
  }

  /** Play, pause, skip or jump; the screen follows at once, the PC's next answer confirms. */
  control(action: MediaAction, positionMs?: number): void {
    const session = this.snapshot.session
    if (!this.snapshot.available || !session) return
    this.port.send(action === 'seek' ? { type: 'media.control', action, positionMs: Math.max(0, Math.round(positionMs ?? 0)) } : { type: 'media.control', action })
    this.settleUntil = this.env.now() + MEDIA_SETTLE_MS
    if (action === 'toggle' || action === 'play' || action === 'pause') {
      const playing = action === 'play' || (action === 'toggle' && session.status !== 'playing')
      this.localStatus = playing ? 'playing' : 'paused'
      this.update({ session: { ...session, status: this.localStatus, ...(session.positionMs !== undefined && { positionMs: this.position() }) }, receivedAt: this.env.now() })
    } else if (action === 'seek' && positionMs !== undefined) {
      this.update({ session: { ...session, positionMs: Math.round(positionMs) }, receivedAt: this.env.now() })
    }
  }

  /** The volume slider moved: the screen follows at once, the PC hears at most every 100 ms and always the last value. */
  setVolume(level: number): void {
    const volume = this.snapshot.volume
    if (!this.snapshot.available || !volume) return
    const clamped = Math.max(0, Math.min(100, Math.round(level)))
    this.localLevel = clamped
    this.settleUntil = this.env.now() + MEDIA_SETTLE_MS
    if (volume.muted && clamped > 0) {
      this.pendingUnmute = true
      this.localMuted = false
    }
    this.update({ volume: { level: clamped, muted: clamped === 0 ? volume.muted : false } })
    this.pendingLevel = clamped
    const wait = this.volumeSentAt + VOLUME_SEND_MS - this.env.now()
    if (wait <= 0) this.flushVolume(true)
    else if (this.volumeTimer === null) this.volumeTimer = this.env.setTimeout(() => this.flushVolume(true), wait)
  }

  setMuted(muted: boolean): void {
    const volume = this.snapshot.volume
    if (!this.snapshot.available || !volume) return
    this.localMuted = muted
    this.settleUntil = this.env.now() + MEDIA_SETTLE_MS
    this.port.send({ type: 'media.volume', muted })
    this.update({ volume: { ...volume, muted } })
  }

  /** Where playback is now: the PC's position played forward since it answered, within the track. */
  position(at = this.env.now()): number {
    const session = this.snapshot.session
    if (!session || session.positionMs === undefined) return 0
    const played = session.status === 'playing' ? Math.max(0, at - this.snapshot.receivedAt) : 0
    const position = session.positionMs + played
    return session.durationMs !== undefined ? Math.min(position, session.durationMs) : position
  }

  dispose(): void {
    this.stopPolling()
    if (this.volumeTimer !== null) this.env.clearTimeout(this.volumeTimer)
    this.volumeTimer = null
    this.clearArt()
  }

  private flushVolume(send: boolean): void {
    if (this.volumeTimer !== null) this.env.clearTimeout(this.volumeTimer)
    this.volumeTimer = null
    if (send && this.pendingLevel !== null && this.snapshot.available) {
      this.port.send({ type: 'media.volume', level: this.pendingLevel, ...(this.pendingUnmute && { muted: false }) })
      this.volumeSentAt = this.env.now()
    }
    this.pendingLevel = null
    this.pendingUnmute = false
  }

  private watchersChanged(): void {
    const watchers = [...this.watchers]
    const asking = watchers.filter((w) => !w.page || !this.hidden)
    const before = this.paceMs
    this.paceMs = asking.length === 0 ? null : Math.min(...asking.map((w) => w.paceMs))
    if (this.paceMs !== before) {
      // Whoever wants to know sooner than the last one did gets an answer now, not after the slower wait.
      if (this.paceMs === null) this.stopPolling()
      else this.startPolling(before === null || this.paceMs < before)
    }
    const pageOpen = watchers.some((w) => w.page)
    if (pageOpen !== this.snapshot.pageOpen) this.update({ pageOpen })
  }

  private startPolling(now: boolean): void {
    this.stopPolling()
    if (!this.snapshot.available || this.paceMs === null) return
    if (now) this.port.send({ type: 'media.get' })
    this.poll = this.env.setInterval(() => {
      if (this.snapshot.available) this.port.send({ type: 'media.get' })
    }, this.paceMs)
  }

  private stopPolling(): void {
    if (this.poll !== null) this.env.clearInterval(this.poll)
    this.poll = null
  }

  private clearArt(): void {
    for (const url of this.art.values()) this.env.revokeUrl(url)
    this.art.clear()
  }

  private update(partial: Partial<MediaSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}

/** m:ss (or h:mm:ss) for a position or a length. */
export function clock(ms: number): string {
  const total = Math.max(0, Math.floor(ms / 1000))
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  const seconds = String(total % 60).padStart(2, '0')
  return hours > 0 ? `${hours}:${String(minutes).padStart(2, '0')}:${seconds}` : `${minutes}:${seconds}`
}
