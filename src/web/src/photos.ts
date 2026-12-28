// Photos and videos from this phone to the PC (M2.3; videos and resuming M2.4). Pure logic, no React: what may be sent,
// one at a time, its bytes in binary parts paced by the PC's acknowledgements, the end of each send, and what happens on
// cancel, a stall or a lost connection (the PC keeps what arrived, and this phone goes on from there). See docs/photos.md
// and the `photos` section of the protocol fixtures.

import {
  PHOTO_IDLE_TIMEOUT_MS,
  PHOTO_MAX_BATCH,
  PHOTO_MAX_BYTES,
  PHOTO_MAX_IN_FLIGHT,
  PHOTO_PART_BYTES,
  PHOTO_SHOWN,
  VIDEO_MAX_BYTES,
  type ClientMessage,
  type HostMessage,
  type PhotoShown,
} from './protocol'

/** A photo is read this much at a time: a few parts, so little memory and few reads. */
const READ_CHUNK_BYTES = PHOTO_PART_BYTES * 8
/**
 * Above this much unsent data the next part waits: the touchpad's motion (held back above 8 KB) and button presses
 * never queue behind more than about one part.
 */
const MAX_BUFFERED_BYTES = PHOTO_PART_BYTES
/** How soon to look again when the socket was backed up. */
const BUFFER_RETRY_MS = 8
/** Progress is shown at most this often (acknowledgements come hundreds of times a second). */
const PROGRESS_MS = 100
/**
 * Photos chosen or dropped wait this long for the connection: after a drag from the Photos app, Companion has just come
 * back from the background and is still reconnecting. Timers stand still while the app is hidden.
 */
export const PHOTO_CONNECT_WAIT_MS = 30000
/** Thumbnails are made for at most this many photos of a list (each is a decoded picture in memory). */
export const MAX_PREVIEWS = 24

/** The parts of a File this client uses; tests substitute fakes. */
export interface PhotoFile {
  readonly name: string
  readonly size: number
  readonly type: string
  slice(start: number, end: number): { arrayBuffer(): Promise<ArrayBuffer> }
}

export type PhotoStatus = 'waiting' | 'sending' | 'saving' | 'saved' | 'failed' | 'skipped' | 'cancelled'

/**
 * One photo or video the owner chose. `error` is a code: the PC's (docs/protocol.md) or this page's own: `not_photo`
 * (neither a photo nor a video), `empty`, `too_large`, `limit` (more than 50 at once), `unreadable` (this iPhone
 * couldn't read it), `videos_unsupported` (the PC takes photos only), `not_available`, `disconnected`, `unconfirmed`
 * (the connection dropped as it arrived and the PC can't say: it may be on the PC), `timeout`.
 */
export interface PhotoItem {
  key: number
  /** The file's name on this iPhone: shown here only, never sent. */
  name: string
  bytes: number
  /** M2.4: a video (by what this iPhone says of it); the PC decides by the bytes. */
  video?: boolean
  status: PhotoStatus
  /** Bytes the PC acknowledged. */
  sent: number
  error?: string
  /** What its bytes are, as the PC found (`jpeg`, `heic`…), once saved. */
  format?: string
  /** A thumbnail (blob URL), for the first MAX_PREVIEWS photos. */
  preview?: string
  /** M2.4: the PC's key for going on with this upload after a lost connection (never shown). */
  resume?: string
}

export type PhotoSend =
  | { kind: 'idle' }
  /** Waiting for the connection before the first photo goes out. */
  | { kind: 'waiting' }
  | { kind: 'sending' }
  /** Every photo answered; the PC is showing them. */
  | { kind: 'finishing' }
  /** `saved` as the PC counted; `shown`: what it did (null: it didn't say). */
  | { kind: 'done'; saved: number; failed: number; shown: PhotoShown | null; cancelled: boolean }

export interface PhotoSnapshot {
  /** The session is ready and the PC granted the photos feature. */
  available: boolean
  /** A session is ready (whether or not photos are allowed on it). */
  connected: boolean
  /** The session runs over TLS. */
  secure: boolean
  /** The owner's switch on the PC; null until the PC said. */
  enabled: boolean | null
  /** M2.4: the PC takes videos too; null until it said (false: an older PC, photos only). */
  videos: boolean | null
  items: readonly PhotoItem[]
  send: PhotoSend
}

export interface PhotoPort {
  send(message: ClientMessage): void
  sendBinary(data: Uint8Array<ArrayBuffer>): void
  /** Bytes queued in the socket but not yet sent. */
  bufferedAmount(): number
}

export interface PhotoEnvironment {
  setTimeout(callback: () => void, ms: number): unknown
  clearTimeout(handle: unknown): void
  now(): number
  /** A thumbnail for a photo (a blob URL), or null. */
  preview(file: PhotoFile): string | null
  revoke(url: string): void
  /** M2.4: keeps the screen from locking during a send (a long video), and lets it again; best effort. */
  keepAwake?(on: boolean): void
}

const browserEnvironment: PhotoEnvironment = {
  setTimeout: (callback, ms) => setTimeout(callback, ms),
  clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
  now: () => performance.now(),
  preview: (file) => (file instanceof Blob ? URL.createObjectURL(file) : null),
  revoke: (url) => URL.revokeObjectURL(url),
  keepAwake: screenWakeLock(),
}

/**
 * The Screen Wake Lock (iOS 16.4 and later; in the Home Screen app since iOS 18.4) while something is on its way: a long
 * video doesn't stop because the screen locked. iOS lets go of it when the app goes to the background; the next session
 * asks again.
 */
export function screenWakeLock(): (on: boolean) => void {
  let lock: { release(): Promise<void> } | null = null
  let wanted = false
  return (on) => {
    wanted = on
    const nav = globalThis.navigator as (Navigator & { wakeLock?: { request(type: 'screen'): Promise<{ release(): Promise<void>; released?: boolean }> } }) | undefined
    if (!on) {
      lock?.release().catch(() => undefined)
      lock = null
      return
    }
    if ((lock && !(lock as { released?: boolean }).released) || !nav?.wakeLock || globalThis.document?.visibilityState === 'hidden') return
    nav.wakeLock
      .request('screen')
      .then((granted) => {
        if (wanted) lock = granted
        else granted.release().catch(() => undefined)
      })
      .catch(() => undefined)
  }
}

/** Codes a second try can't change: the file itself is the problem. */
const FINAL_ERRORS = new Set(['not_photo', 'empty', 'too_large', 'not_image', 'limit', 'videos_unsupported'])

const IMAGE_NAME = /\.(jpe?g|png|heic|heif|gif|webp)$/i
const VIDEO_NAME = /\.(mov|mp4|m4v)$/i
const VIDEO_TYPES = new Set(['video/quicktime', 'video/mp4', 'video/x-m4v'])

/** Whether a file is a photo by what this iPhone says of it (the PC checks the bytes themselves). */
export function isPhotoFile(file: Pick<PhotoFile, 'name' | 'type'>): boolean {
  const type = file.type.toLowerCase()
  if (type === 'image/svg+xml') return false // A drawing that can carry scripts, never a photo.
  return type.startsWith('image/') || (type === '' && IMAGE_NAME.test(file.name))
}

/** M2.4: whether a file is a video the PC takes (QuickTime or MP4), by what this iPhone says of it. */
export function isVideoFile(file: Pick<PhotoFile, 'name' | 'type'>): boolean {
  const type = file.type.toLowerCase()
  return VIDEO_TYPES.has(type) || (type === '' && VIDEO_NAME.test(file.name))
}

type PhotoHostMessage = Extract<HostMessage, { type: 'photo.state' | 'photo.accept' | 'photo.ack' | 'photo.result' | 'photo.done' }>

/** The photo on its way: where its bytes are, and how many parts are out and acknowledged. */
interface Sending {
  key: number
  id: number
  bytes: number
  accepted: boolean
  sentBytes: number
  sentParts: number
  ackedParts: number
  chunk: { start: number; data: ArrayBuffer } | null
  reading: boolean
  progressAt: number
}

interface Send {
  /** The batch id on the wire; 0 until its first photo is offered in the current session. */
  id: number
  keys: number[]
  cancelled: boolean
  /** Waiting for photo.done. */
  ending: boolean
}

/**
 * Sends the owner's photos to the PC, one at a time, over the session's own socket. Nothing is sent before the PC
 * accepts a photo; then never more than PHOTO_MAX_IN_FLIGHT parts are unacknowledged, and the next part waits while the
 * socket is backed up, so the touchpad stays responsive. Photos live in this page's memory only (the files the owner
 * chose); nothing is stored. A lost connection puts the photo on its way back in line, and the send goes on when the
 * connection is back; nothing goes out to another PC, and nothing is sent that the owner didn't choose.
 */
export class PhotoClient {
  private readonly port: PhotoPort
  private readonly env: PhotoEnvironment
  private readonly listeners = new Set<() => void>()
  private snapshot: PhotoSnapshot = { available: false, connected: false, secure: false, enabled: null, videos: null, items: [], send: { kind: 'idle' } }
  private readonly files = new Map<number, PhotoFile>()
  private keyCounter = 0
  private idCounter = 0
  private batchCounter = 0
  private batch: Send | null = null
  private current: Sending | null = null
  private timer: unknown = null
  private pumpTimer: unknown = null
  /** M2.4: the next one is a video and the PC hasn't said yet whether it takes videos (photo.state comes right after session.ready). */
  private awaitingState = false

  constructor(port: PhotoPort, env: PhotoEnvironment = browserEnvironment) {
    this.port = port
    this.env = env
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): PhotoSnapshot => this.snapshot

  /** A send is under way (or waiting for the connection). */
  get busy(): boolean {
    return this.batch !== null
  }

  /** M2.6: Companion is in front again after a time in the background, still connected: a send on its way keeps the screen on again. */
  pageShown(): void {
    if (this.batch && this.snapshot.connected) this.env.keepAwake?.(true)
  }

  /** A session became ready; photos are available only if the PC granted the photos feature. */
  sessionStarted(features: readonly string[], secure: boolean): void {
    this.update({ available: features.includes('photos'), connected: true, secure, enabled: null, videos: null })
    if (this.batch) this.env.keepAwake?.(true) // Asked again: iOS let go of it when the app went to the background.
    if (this.batch && this.snapshot.send.kind === 'waiting') {
      this.clearTimer()
      this.proceed()
    }
  }

  /**
   * The session ended. The photo on its way goes back in line: with the PC's resume key (M2.4) it goes on from what the PC
   * kept, and one the PC saved already is answered without being sent again. Without a key (an older PC, which keeps
   * nothing partial) it starts over, unless all of it had arrived: then it may be saved already, and sending it again
   * could make a copy. The send waits for the connection.
   */
  sessionEnded(): void {
    const wasConnected = this.snapshot.connected
    this.update({ available: false, connected: false, enabled: null, videos: null })
    this.awaitingState = false
    const batch = this.batch
    if (!batch) return
    const current = this.current
    this.current = null
    this.clearPump()
    if (current) {
      const resume = this.snapshot.items.find((item) => item.key === current.key)?.resume
      const acked = Math.min(current.ackedParts * PHOTO_PART_BYTES, current.bytes)
      this.setItem(current.key, resume
        ? { status: 'waiting', sent: acked }
        : acked >= current.bytes
          ? { status: 'failed', error: 'unconfirmed' }
          : { status: 'waiting', sent: 0 })
    }
    if (batch.cancelled) {
      this.finish(null, null)
      return
    }
    // A new session knows nothing of this send: what is left goes out as a new one there.
    batch.id = 0
    batch.ending = false
    if (wasConnected || this.snapshot.send.kind !== 'waiting') this.waitForConnection()
  }

  /**
   * Photos and videos the owner chose (the picker) or dropped on the app. What is neither, is empty or too large is listed
   * as skipped (a photo up to 64 MB, a video up to 8 GB); at most PHOTO_MAX_BATCH are sent at once. Rows of an earlier,
   * finished send make way for these.
   */
  choose(files: readonly PhotoFile[]): void {
    const keep = this.batch ? this.snapshot.items : []
    if (!this.batch) this.forget(this.snapshot.items)
    let accepted = 0
    let previews = keep.filter((item) => item.preview).length
    const added: PhotoItem[] = []
    for (const file of files) {
      const key = ++this.keyCounter
      const video = isVideoFile(file)
      const error = !video && !isPhotoFile(file) ? 'not_photo'
        : file.size === 0 ? 'empty'
        : file.size > (video ? VIDEO_MAX_BYTES : PHOTO_MAX_BYTES) ? 'too_large'
        : video && this.snapshot.videos === false ? 'videos_unsupported'
        : accepted >= PHOTO_MAX_BATCH ? 'limit'
        : null
      if (error) {
        added.push({ key, name: file.name, bytes: file.size, status: 'skipped', sent: 0, error, ...(video && { video }) })
        continue
      }
      accepted += 1
      this.files.set(key, file)
      const preview = previews < MAX_PREVIEWS ? this.env.preview(file) : null
      if (preview) previews += 1
      added.push({ key, name: file.name, bytes: file.size, status: 'waiting', sent: 0, ...(video && { video }), ...(preview && { preview }) })
    }
    if (added.length === 0) return
    this.update({ items: [...keep, ...added] })
    if (!this.batch) this.start()
  }

  /** Stops the send: the photo on its way is dropped on the PC, the rest isn't sent; the PC shows what it saved. */
  cancel(): void {
    const batch = this.batch
    if (!batch || batch.cancelled) return
    batch.cancelled = true
    const current = this.current
    this.current = null
    this.clearPump()
    if (current) {
      this.port.send({ type: 'photo.cancel', id: current.id })
      this.setItem(current.key, { status: 'cancelled' })
    }
    this.setItems(batch.keys, (item) => (item.status === 'waiting' ? { status: 'cancelled' } : null))
    if (this.snapshot.connected && batch.id !== 0 && !batch.ending) this.end(batch)
    else if (!batch.ending) this.finish(null, null)
  }

  /** Sends again what failed for a reason a second try can change (a lost connection, a stall, a full disk…). */
  retry(): void {
    const again = this.snapshot.items.filter((item) => item.status === 'failed' && !FINAL_ERRORS.has(item.error ?? '') && this.files.has(item.key))
    if (again.length === 0) return
    const keys = new Set(again.map((item) => item.key))
    this.update({
      items: this.snapshot.items.map((item) =>
        keys.has(item.key)
          ? { key: item.key, name: item.name, bytes: item.bytes, status: 'waiting', sent: 0, ...(item.video && { video: true }), ...(item.preview && { preview: item.preview }), ...(item.resume && { resume: item.resume }) }
          : item,
      ),
    })
    if (!this.batch) this.start()
  }

  /** Whether some failed photos could go again (Try again). */
  get canRetry(): boolean {
    return this.snapshot.items.some((item) => item.status === 'failed' && !FINAL_ERRORS.has(item.error ?? '') && this.files.has(item.key))
  }

  /** Forgets a finished list (thumbnails and files let go). */
  clear(): void {
    if (this.batch) return
    this.forget(this.snapshot.items)
    this.update({ items: [], send: { kind: 'idle' } })
  }

  dispose(): void {
    this.clearTimer()
    this.clearPump()
    this.forget(this.snapshot.items)
    if (this.batch) this.env.keepAwake?.(false)
    this.batch = null
    this.current = null
    this.listeners.clear()
  }

  handle(message: PhotoHostMessage): void {
    switch (message.type) {
      case 'photo.state':
        this.update({ enabled: message.enabled, videos: message.videos === true })
        if (this.awaitingState) {
          this.awaitingState = false
          if (this.batch && !this.current) this.next()
        }
        break
      case 'photo.accept':
        this.onAccept(message.id, message.key, message.from)
        break
      case 'photo.ack':
        this.onAck(message.id, message.part)
        break
      case 'photo.result':
        this.onResult(message)
        break
      case 'photo.done':
        this.onDone(message.batch, message.saved, message.shown)
        break
    }
  }

  /** Starts a send of the photos waiting in line (at most PHOTO_MAX_BATCH). */
  private start(): void {
    const keys = this.snapshot.items.filter((item) => item.status === 'waiting').map((item) => item.key).slice(0, PHOTO_MAX_BATCH)
    if (keys.length === 0) return
    this.batch = { id: 0, keys, cancelled: false, ending: false }
    this.env.keepAwake?.(true)
    this.proceed()
  }

  private proceed(): void {
    const batch = this.batch
    if (!batch) return
    if (!this.snapshot.connected) {
      this.waitForConnection()
      return
    }
    if (!this.snapshot.available) {
      this.failWaiting(batch, 'not_available')
      this.finish(null, null)
      return
    }
    this.update({ send: { kind: 'sending' } })
    this.next()
  }

  private waitForConnection(): void {
    this.update({ send: { kind: 'waiting' } })
    this.restartTimer(() => {
      const batch = this.batch
      if (!batch) return
      this.failWaiting(batch, 'disconnected')
      this.finish(null, null)
    }, PHOTO_CONNECT_WAIT_MS)
  }

  /** Offers the next photo of the send, or ends the send when none is left. */
  private next(): void {
    const batch = this.batch
    if (!batch || batch.cancelled) return
    if (this.snapshot.enabled === false) this.failWaiting(batch, 'disabled') // Off on the PC: nothing more to offer.
    if (this.snapshot.videos === false) {
      // An older PC takes photos only (and would refuse a video's size): videos aren't offered to it.
      this.setItems(batch.keys, (item) => (item.status === 'waiting' && item.video ? { status: 'skipped', error: 'videos_unsupported' } : null))
    }
    const item = this.snapshot.items.find((i) => i.status === 'waiting' && batch.keys.includes(i.key))
    if (item?.video && this.snapshot.videos === null) {
      this.awaitingState = true // photo.state says whether the PC takes videos: it comes right after session.ready.
      return
    }
    if (!item) {
      if (batch.id === 0) this.finish(null, null) // Nothing was offered in this session: nothing for the PC to show.
      else this.end(batch)
      return
    }
    if (batch.id === 0) batch.id = ++this.batchCounter
    const id = ++this.idCounter
    this.current = { key: item.key, id, bytes: item.bytes, accepted: false, sentBytes: 0, sentParts: 0, ackedParts: 0, chunk: null, reading: false, progressAt: 0 }
    // Progress stays where a resumed upload was until the PC says where it goes on from.
    this.setItem(item.key, { status: 'sending', sent: item.resume ? item.sent : 0 })
    this.port.send({ type: 'photo.offer', id, batch: batch.id, bytes: item.bytes, ...(item.resume && { resume: item.resume }) })
    this.restartStallTimer()
  }

  /** Tells the PC the send is over; it shows what it saved and answers photo.done. */
  private end(batch: Send): void {
    batch.ending = true
    this.port.send({ type: 'photo.end', batch: batch.id })
    this.update({ send: { kind: 'finishing' } })
    this.restartTimer(() => this.finish(null, null), PHOTO_IDLE_TIMEOUT_MS)
  }

  private finish(saved: number | null, shown: PhotoShown | null): void {
    const batch = this.batch
    if (!batch) return
    this.clearTimer()
    this.clearPump()
    this.batch = null
    this.current = null
    this.env.keepAwake?.(false)
    const items = this.snapshot.items.filter((item) => batch.keys.includes(item.key))
    // The PC counts what it saved in this session; a send the connection interrupted saved some in the one before.
    const savedHere = items.filter((item) => item.status === 'saved').length
    this.update({
      send: {
        kind: 'done',
        saved: Math.max(saved ?? 0, savedHere),
        failed: items.filter((item) => item.status === 'failed').length,
        shown,
        cancelled: batch.cancelled,
      },
    })
    // Photos chosen or dropped meanwhile go next, as a send of their own.
    if (this.snapshot.items.some((item) => item.status === 'waiting')) this.start()
  }

  /** The PC takes it: from its start, or (M2.4) from where it already has it. Its key goes on with it after a lost connection. */
  private onAccept(id: number, key: string | undefined, from: number | undefined): void {
    const current = this.current
    if (!current || current.id !== id || current.accepted) return
    current.accepted = true
    // A start the PC can't mean (beyond the file, or not on a part's boundary) is taken as the beginning.
    const start = from !== undefined && from < current.bytes && from % PHOTO_PART_BYTES === 0 ? from : 0
    current.sentBytes = start
    current.sentParts = current.ackedParts = start / PHOTO_PART_BYTES
    this.setItem(current.key, { sent: start, ...(key !== undefined && { resume: key }) })
    this.restartStallTimer()
    this.pump()
  }

  private onAck(id: number, part: number): void {
    const current = this.current
    if (!current || current.id !== id || part < current.ackedParts) return
    current.ackedParts = Math.min(part + 1, current.sentParts)
    const sent = Math.min(current.ackedParts * PHOTO_PART_BYTES, current.bytes)
    const all = sent >= current.bytes
    const now = this.env.now()
    if (all || now - current.progressAt >= PROGRESS_MS) {
      current.progressAt = now
      this.setItem(current.key, all ? { status: 'saving', sent } : { sent })
    }
    this.restartStallTimer()
    this.pump()
  }

  private onResult(message: Extract<PhotoHostMessage, { type: 'photo.result' }>): void {
    const current = this.current
    if (!current || current.id !== message.id) return
    this.current = null
    this.clearPump()
    this.setItem(current.key, message.ok
      ? { status: 'saved', sent: current.bytes, resume: undefined, ...(message.format !== undefined && { format: message.format }) }
      : { status: 'failed', error: message.error ?? 'failed', resume: undefined }) // A refusal leaves nothing on the PC to go on with.
    this.next()
  }

  private onDone(id: number, saved: number, shown: string): void {
    const batch = this.batch
    if (!batch || !batch.ending || batch.id !== id) return
    this.finish(saved, PHOTO_SHOWN.find((s) => s === shown) ?? 'none')
  }

  /**
   * Sends parts while fewer than PHOTO_MAX_IN_FLIGHT are unacknowledged and the socket isn't backed up, reading the photo
   * a chunk at a time. Parts are whole PHOTO_PART_BYTES (the last one the rest), and never straddle two chunks.
   */
  private pump(): void {
    const current = this.current
    if (!current?.accepted || current.reading) return
    while (current.sentBytes < current.bytes && current.sentParts - current.ackedParts < PHOTO_MAX_IN_FLIGHT) {
      if (this.port.bufferedAmount() > MAX_BUFFERED_BYTES) {
        this.schedulePump()
        return
      }
      const end = Math.min(current.sentBytes + PHOTO_PART_BYTES, current.bytes)
      const chunk = current.chunk
      if (!chunk || current.sentBytes < chunk.start || end > chunk.start + chunk.data.byteLength) {
        this.read(current)
        return
      }
      this.port.sendBinary(new Uint8Array(chunk.data, current.sentBytes - chunk.start, end - current.sentBytes))
      current.sentBytes = end
      current.sentParts += 1
    }
  }

  private read(current: Sending): void {
    const file = this.files.get(current.key)
    if (!file) {
      this.giveUp(current, 'unreadable')
      return
    }
    const start = current.sentBytes
    const end = Math.min(start + READ_CHUNK_BYTES, current.bytes)
    current.reading = true
    current.chunk = null
    let read: Promise<ArrayBuffer>
    try {
      read = file.slice(start, end).arrayBuffer()
    } catch {
      read = Promise.reject(new Error('unreadable'))
    }
    read.then(
      (data) => {
        if (this.current !== current) return // Cancelled, stalled or disconnected meanwhile.
        current.reading = false
        if (data.byteLength !== end - start) {
          this.giveUp(current, 'unreadable')
          return
        }
        current.chunk = { start, data }
        this.pump()
      },
      () => {
        if (this.current !== current) return
        current.reading = false
        this.giveUp(current, 'unreadable')
      },
    )
  }

  /** This phone stops sending the photo on its way (it couldn't read it, or the PC went silent): the next one goes. */
  private giveUp(current: Sending, error: string): void {
    if (this.current !== current) return
    this.current = null
    this.clearPump()
    this.port.send({ type: 'photo.cancel', id: current.id })
    this.setItem(current.key, { status: 'failed', error, resume: undefined }) // The cancel lets go of it on the PC.
    this.next()
  }

  private schedulePump(): void {
    if (this.pumpTimer !== null) return
    this.pumpTimer = this.env.setTimeout(() => {
      this.pumpTimer = null
      this.pump()
    }, BUFFER_RETRY_MS)
  }

  private clearPump(): void {
    if (this.pumpTimer !== null) this.env.clearTimeout(this.pumpTimer)
    this.pumpTimer = null
  }

  /** The PC must answer the photo on its way (accept, a part, the result) within PHOTO_IDLE_TIMEOUT_MS. */
  private restartStallTimer(): void {
    const current = this.current
    if (!current) return
    this.restartTimer(() => this.giveUp(current, 'timeout'), PHOTO_IDLE_TIMEOUT_MS)
  }

  private restartTimer(callback: () => void, ms: number): void {
    this.clearTimer()
    this.timer = this.env.setTimeout(() => {
      this.timer = null
      callback()
    }, ms)
  }

  private clearTimer(): void {
    if (this.timer !== null) this.env.clearTimeout(this.timer)
    this.timer = null
  }

  private failWaiting(batch: Send, error: string): void {
    this.setItems(batch.keys, (item) => (item.status === 'waiting' ? { status: 'failed', error } : null))
  }

  /** Lets go of these rows' files and thumbnails. */
  private forget(items: readonly PhotoItem[]): void {
    for (const item of items) {
      if (item.preview) this.env.revoke(item.preview)
      this.files.delete(item.key)
    }
  }

  private setItem(key: number, change: Partial<PhotoItem>): void {
    this.setItems([key], () => change)
  }

  private setItems(keys: readonly number[], change: (item: PhotoItem) => Partial<PhotoItem> | null): void {
    let changed = false
    const items = this.snapshot.items.map((item) => {
      if (!keys.includes(item.key)) return item
      const update = change(item)
      if (!update) return item
      changed = true
      const next: PhotoItem = { ...item, ...update }
      if (update.status !== undefined && update.status !== 'failed' && update.status !== 'skipped') delete next.error
      if ('resume' in update && update.resume === undefined) delete next.resume
      return next
    })
    if (changed) this.update({ items })
  }

  private update(partial: Partial<PhotoSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}
