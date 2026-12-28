// Things the owner sends from the PC to this phone (M2.4). Pure logic, no React: offers taken automatically while the
// app is open, chunks put together and acknowledged, an interrupted delivery resumed in the next session, and the files
// kept in memory until the owner saves or dismisses them. Nothing is ever opened in this page: a file is only shown as a
// thumbnail (photos and videos) and saved on a tap (the share sheet or a download). See docs/send-to-iphone.md and the
// `files` section of the protocol fixtures.

import {
  FILE_KINDS,
  FILE_MAX_BYTES,
  FILE_PART_BYTES,
  type ClientMessage,
  type FileKind,
  type HostMessage,
} from './protocol'

/** What this phone holds at most at once (received and arriving): beyond it, an offer is declined ('no_room'). */
export const INBOX_MEMORY_BYTES = 512 * 1024 * 1024
/** Parts are put together into a Blob every this many bytes, so the arriving buffers are let go of as it goes. */
const SEGMENT_BYTES = 4 * 1024 * 1024
/** The most items kept at once: saved and failed ones make room for new ones; unsaved ones never go by themselves. */
export const MAX_INBOX_ITEMS = 50

export type IncomingStatus = 'receiving' | 'received' | 'failed'

/** One item from the PC. `error`: the PC's cancel code (`changed`, `unreadable`, `cancelled`), or `too_large`, `no_room`. */
export interface IncomingItem {
  /** The PC's number for it (the same when offered again in a later session). */
  id: number
  /** Its name as the PC sent it: shown here and used when saving, never a path. */
  name: string
  kind: FileKind
  /** The type it is saved with (the PC's, when it is one of the known safe ones; else a plain file). */
  type: string
  bytes: number
  /** Bytes held, in whole chunks. */
  received: number
  status: IncomingStatus
  error?: string
  /** A thumbnail (blob URL), for photos and videos once received. */
  preview?: string
  /** The owner saved or shared it (as far as this page can know: the share sheet finished, or a download started). */
  saved?: boolean
}

export interface InboxSnapshot {
  /** The session is ready and the PC sends things (the files feature). */
  available: boolean
  items: readonly IncomingItem[]
  /** An item is arriving now. */
  receiving: boolean
  /** Bumps for every new offer: the app opens the panel (or marks the dock) when it changes. */
  offers: number
}

export interface InboxPort {
  send(message: ClientMessage): void
}

export interface InboxEnvironment {
  now(): number
  createUrl(blob: Blob): string
  revokeUrl(url: string): void
  /** M2.4: keeps the screen from locking while something arrives; best effort. */
  keepAwake?(on: boolean): void
  /** What this phone holds at most (tests: less); INBOX_MEMORY_BYTES by default. */
  memoryBytes?: number
}

const browserEnvironment: InboxEnvironment = {
  now: () => Date.now(),
  createUrl: (blob) => URL.createObjectURL(blob),
  revokeUrl: (url) => URL.revokeObjectURL(url),
}

/** Types a received file keeps (so the share sheet offers Save Image, Save Video…); anything else is saved as a plain file. */
const SAFE_TYPES = new Set([
  'image/jpeg', 'image/png', 'image/gif', 'image/webp', 'image/heic', 'image/heif', 'image/tiff', 'image/bmp',
  'video/quicktime', 'video/mp4', 'video/x-m4v',
  'application/pdf', 'text/plain', 'text/csv', 'application/zip',
  'audio/mpeg', 'audio/mp4', 'audio/wav',
  'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
  'application/vnd.openxmlformats-officedocument.presentationml.presentation',
])

/** Types shown as a thumbnail: pictures as <img>, videos as <video>; never anything a browser could run. */
const PICTURE_TYPES = new Set(['image/jpeg', 'image/png', 'image/gif', 'image/webp', 'image/heic', 'image/heif'])
const VIDEO_TYPES = new Set(['video/quicktime', 'video/mp4', 'video/x-m4v'])

export function safeType(mime: string): string {
  return SAFE_TYPES.has(mime) ? mime : 'application/octet-stream'
}

export function isPicture(item: Pick<IncomingItem, 'type'>): boolean {
  return PICTURE_TYPES.has(item.type)
}

export function isVideo(item: Pick<IncomingItem, 'type'>): boolean {
  return VIDEO_TYPES.has(item.type)
}

type FileHostMessage = Extract<HostMessage, { type: 'file.offer' | 'file.data' | 'file.cancel' }>

/** An item's bytes while it arrives: whole Blobs so far, and the parts of the latest chunks not yet put into one. */
interface Holding {
  segments: Blob[]
  pending: Uint8Array<ArrayBuffer>[]
  pendingBytes: number
  file: File | null
}

/** The chunk whose parts are arriving now. */
interface Chunk {
  id: number
  offset: number
  bytes: number
  parts: number
  received: Uint8Array<ArrayBuffer>[]
  receivedBytes: number
  /** Parts that came so far (kept or not). */
  count: number
  /** Not for an item this page is taking (an old header): its parts are counted and dropped. */
  ignore: boolean
}

/**
 * Takes what the PC sends while the app is open. One item at a time (the PC's pace); each whole chunk is acknowledged.
 * A lost connection keeps the whole chunks received, and the next session goes on from there. Items live in this page's
 * memory only; nothing is stored, and nothing is opened here.
 */
export class FileInbox {
  private readonly port: InboxPort
  private readonly env: InboxEnvironment
  private readonly listeners = new Set<() => void>()
  private snapshot: InboxSnapshot = { available: false, items: [], receiving: false, offers: 0 }
  private readonly holdings = new Map<number, Holding>()
  /** Items the owner dismissed: offered again, they are declined. */
  private readonly dismissed = new Set<number>()
  private chunk: Chunk | null = null
  /** M2.6: Companion is in the background: the PC keeps what is new, and says so with a notification. */
  private onHold = false

  constructor(port: InboxPort, env: InboxEnvironment = browserEnvironment) {
    this.port = port
    this.env = env
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): InboxSnapshot => this.snapshot

  sessionStarted(features: readonly string[]): void {
    this.update({ available: features.includes('files') })
    // Connected again while in the background: said before anything the PC offers is answered.
    if (this.onHold && this.snapshot.available) this.port.send({ type: 'file.hold', hold: true })
  }

  /**
   * M2.6: whether the PC should keep new things for now. While Companion is connected in the background, a file would arrive
   * where nobody sees it, and without the notification that says something waits. What is on its way still finishes.
   */
  hold(on: boolean): void {
    if (on === this.onHold) return
    this.onHold = on
    if (!on && this.snapshot.receiving) this.env.keepAwake?.(true) // iOS let go of it in the background.
    if (this.snapshot.available) this.port.send({ type: 'file.hold', hold: on })
  }

  /** The session ended: a chunk half here is dropped; whole chunks stay, and the PC offers the rest again next time. */
  sessionEnded(): void {
    this.chunk = null
    this.env.keepAwake?.(false)
    this.update({ available: false, receiving: false })
  }

  /** The file of a received item (to save it), or null. */
  file(id: number): File | null {
    return this.holdings.get(id)?.file ?? null
  }

  /** The owner saved or shared it. */
  markSaved(id: number): void {
    this.setItem(id, { saved: true })
  }

  /** The owner lets go of an item: received or failed, it is forgotten; arriving, it is declined and won't come again. */
  dismiss(id: number): void {
    const item = this.snapshot.items.find((i) => i.id === id)
    if (!item) return
    if (item.status === 'receiving') {
      this.port.send({ type: 'file.decline', id, error: 'dismissed' })
      if (this.chunk?.id === id) this.chunk = null
    }
    this.dismissed.add(id)
    this.forget([item])
    this.update({ items: this.snapshot.items.filter((i) => i.id !== id), receiving: this.snapshot.items.some((i) => i.id !== id && i.status === 'receiving') })
  }

  /** Forgets every item that isn't arriving. */
  clear(): void {
    const finished = this.snapshot.items.filter((i) => i.status !== 'receiving')
    for (const item of finished) this.dismissed.add(item.id)
    this.forget(finished)
    this.update({ items: this.snapshot.items.filter((i) => i.status === 'receiving') })
  }

  dispose(): void {
    this.forget(this.snapshot.items)
    this.chunk = null
    this.listeners.clear()
  }

  handle(message: FileHostMessage): void {
    switch (message.type) {
      case 'file.offer':
        this.onOffer(message)
        break
      case 'file.data':
        this.onData(message)
        break
      case 'file.cancel':
        this.onCancel(message.id, message.error)
        break
    }
  }

  /** A binary message: the next part of the chunk announced by the last file.data. */
  binary(data: ArrayBuffer): void {
    const chunk = this.chunk
    if (!chunk) return
    chunk.count += 1
    if (!chunk.ignore) {
      chunk.received.push(new Uint8Array(data))
      chunk.receivedBytes += data.byteLength
    }
    if (chunk.count < chunk.parts) return
    this.chunk = null
    if (chunk.ignore) return
    if (chunk.receivedBytes !== chunk.bytes || chunk.received.some((part, i) => part.byteLength > FILE_PART_BYTES || (i < chunk.received.length - 1 && part.byteLength !== FILE_PART_BYTES))) {
      this.fail(chunk.id, 'failed') // Not what the header said: never kept.
      return
    }
    this.keep(chunk)
  }

  private onOffer(offer: Extract<FileHostMessage, { type: 'file.offer' }>): void {
    // Offered before the PC heard file.hold: it takes the offer back, and makes it again once Companion is in front.
    if (this.onHold) return
    if (this.dismissed.has(offer.id)) {
      this.port.send({ type: 'file.decline', id: offer.id, error: 'dismissed' })
      return
    }
    const existing = this.snapshot.items.find((i) => i.id === offer.id)
    if (existing && existing.bytes === offer.bytes && existing.status !== 'failed') {
      // Offered again (the last session ended): from what this phone holds; all of it, when it arrived whole.
      this.port.send({ type: 'file.accept', id: offer.id, from: existing.received })
      if (existing.status === 'receiving') this.update({ receiving: true })
      return
    }
    if (existing) this.dismissItemQuietly(existing)
    if (offer.bytes > FILE_MAX_BYTES) {
      this.port.send({ type: 'file.decline', id: offer.id, error: 'too_large' })
      return
    }
    this.makeRoom()
    if (this.heldBytes() + offer.bytes > (this.env.memoryBytes ?? INBOX_MEMORY_BYTES) || this.snapshot.items.length >= MAX_INBOX_ITEMS) {
      this.port.send({ type: 'file.decline', id: offer.id, error: 'no_room' })
      this.add({ id: offer.id, name: offer.name, kind: kindOf(offer.kind), type: safeType(offer.mime), bytes: offer.bytes, received: 0, status: 'failed', error: 'no_room' })
      return
    }
    this.holdings.set(offer.id, { segments: [], pending: [], pendingBytes: 0, file: null })
    this.add({ id: offer.id, name: offer.name, kind: kindOf(offer.kind), type: safeType(offer.mime), bytes: offer.bytes, received: 0, status: 'receiving' })
    this.env.keepAwake?.(true)
    this.port.send({ type: 'file.accept', id: offer.id, from: 0 })
  }

  private onData(data: Extract<FileHostMessage, { type: 'file.data' }>): void {
    const item = this.snapshot.items.find((i) => i.id === data.id)
    const ignore = !item || item.status !== 'receiving' || data.offset !== item.received || data.offset + data.bytes > item.bytes
    this.chunk = { id: data.id, offset: data.offset, bytes: data.bytes, parts: data.parts, received: [], receivedBytes: 0, count: 0, ignore }
  }

  private onCancel(id: number, error: string): void {
    if (this.chunk?.id === id) this.chunk = null
    this.fail(id, error)
  }

  /** A whole chunk: held, acknowledged, and when it was the last, the item becomes a file. */
  private keep(chunk: Chunk): void {
    const item = this.snapshot.items.find((i) => i.id === chunk.id)
    const holding = this.holdings.get(chunk.id)
    if (!item || !holding || item.status !== 'receiving') return
    holding.pending.push(...chunk.received)
    holding.pendingBytes += chunk.bytes
    if (holding.pendingBytes >= SEGMENT_BYTES) this.seal(holding)
    const received = item.received + chunk.bytes
    this.port.send({ type: 'file.ack', id: item.id, offset: received })
    if (received < item.bytes) {
      this.setItem(item.id, { received })
      return
    }
    this.seal(holding)
    holding.file = new File(holding.segments, item.name, { type: item.type, lastModified: this.env.now() })
    holding.segments = []
    const preview = isPicture(item) || isVideo(item) ? this.env.createUrl(holding.file) : undefined
    this.setItem(item.id, { received, status: 'received', ...(preview && { preview }) })
    if (!this.snapshot.items.some((i) => i.status === 'receiving')) {
      this.env.keepAwake?.(false)
      this.update({ receiving: false })
    }
  }

  /** The parts held so far become one Blob, so their buffers can go. */
  private seal(holding: Holding): void {
    if (holding.pending.length === 0) return
    holding.segments.push(new Blob(holding.pending))
    holding.pending = []
    holding.pendingBytes = 0
  }

  private fail(id: number, error: string): void {
    const item = this.snapshot.items.find((i) => i.id === id)
    if (!item || item.status !== 'receiving') return
    this.holdings.delete(id)
    this.setItem(id, { status: 'failed', error, received: 0 })
    if (!this.snapshot.items.some((i) => i.status === 'receiving')) {
      this.env.keepAwake?.(false)
      this.update({ receiving: false })
    }
  }

  private add(item: IncomingItem): void {
    this.update({ items: [item, ...this.snapshot.items], receiving: item.status === 'receiving' || this.snapshot.receiving, offers: this.snapshot.offers + 1 })
  }

  /**
   * Room for one more under MAX_INBOX_ITEMS: the oldest failed and saved items go (they hold nothing the owner still
   * needs here). An unsaved item never goes by itself: with none of those to let go, the offer is declined instead.
   */
  private makeRoom(): void {
    const items = this.snapshot.items
    const over = items.length + 1 - MAX_INBOX_ITEMS
    if (over <= 0) return
    // Newest first in the list: reversed, the oldest come first.
    const drop = [...items.filter((i) => i.status === 'failed').reverse(), ...items.filter((i) => i.status === 'received' && i.saved).reverse()].slice(0, over)
    if (drop.length === 0) return
    this.forget(drop)
    this.update({ items: items.filter((i) => !drop.includes(i)) })
  }

  private dismissItemQuietly(item: IncomingItem): void {
    this.forget([item])
    this.update({ items: this.snapshot.items.filter((i) => i.id !== item.id) })
  }

  /** What is held and what is promised: an item arriving counts at its whole size, which it will take. */
  private heldBytes(): number {
    return this.snapshot.items.reduce((sum, i) => sum + (i.status === 'failed' ? 0 : i.bytes), 0)
  }

  private forget(items: readonly IncomingItem[]): void {
    for (const item of items) {
      if (item.preview) this.env.revokeUrl(item.preview)
      this.holdings.delete(item.id)
    }
  }

  private setItem(id: number, change: Partial<IncomingItem>): void {
    let changed = false
    const items = this.snapshot.items.map((item) => {
      if (item.id !== id) return item
      changed = true
      const next = { ...item, ...change }
      if (change.status && change.status !== 'failed') delete next.error
      return next
    })
    if (changed) this.update({ items })
  }

  private update(partial: Partial<InboxSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}

/** A kind this page knows; any other word from a newer PC is a plain file. */
function kindOf(kind: string): FileKind {
  return FILE_KINDS.find((k) => k === kind) ?? 'file'
}
