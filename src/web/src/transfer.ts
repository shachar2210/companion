// Text transfer between the phone and the PC (M1.1). Pure logic, no React: splitting text into parts,
// stop-and-wait sending, assembling the PC clipboard, timeouts, cancel and disconnect. See
// docs/protocol.md#text-transfer and the `transfers` section of the protocol fixtures.

import {
  MAX_TRANSFER_PARTS,
  MAX_TRANSFER_TEXT_BYTES,
  MAX_TYPE_CHARS,
  PART_TEXT_BYTES,
  TRANSFER_IDLE_TIMEOUT_MS,
  type ClientMessage,
  type HostMessage,
  type TransferDelivery,
} from './protocol'

/** Above this much unsent data the next part waits a frame, like motion does. */
const MAX_BUFFERED_BYTES = 8 * 1024

/** Bytes a code point takes inside a JSON string, escaped exactly as JSON.stringify does. */
export function escapedLength(codePoint: number): number {
  switch (codePoint) {
    case 0x22: // "
    case 0x5c: // \
    case 0x08:
    case 0x0c:
    case 0x0a:
    case 0x0d:
    case 0x09:
      return 2
  }
  if (codePoint < 0x20) return 6
  if (codePoint >= 0xd800 && codePoint <= 0xdfff) return 6 // A lone surrogate (only if not made well-formed).
  if (codePoint < 0x80) return 1
  if (codePoint < 0x800) return 2
  if (codePoint < 0x10000) return 3
  return 4
}

/** UTF-8 size of well-formed text. */
export function utf8Length(text: string): number {
  let bytes = 0
  for (const character of text) {
    const codePoint = character.codePointAt(0)!
    bytes += codePoint < 0x80 ? 1 : codePoint < 0x800 ? 2 : codePoint < 0x10000 ? 3 : 4
  }
  return bytes
}

/**
 * Splits text into parts whose JSON-escaped size is at most `maxEscapedBytes`, at code point
 * boundaries (an emoji is never split). The host uses the same rule, so both sides agree on sizes.
 */
export function splitText(text: string, maxEscapedBytes = PART_TEXT_BYTES): string[] {
  const parts: string[] = []
  let start = 0
  let size = 0
  let index = 0
  for (const character of text) {
    const cost = escapedLength(character.codePointAt(0)!)
    if (size + cost > maxEscapedBytes && index > start) {
      parts.push(text.slice(start, index))
      start = index
      size = 0
    }
    size += cost
    index += character.length
  }
  parts.push(text.slice(start))
  return parts
}

/**
 * Text as the host accepts it: lone surrogates (possible in pasted text) become U+FFFD, and NUL
 * characters, which would end text early on the Windows clipboard, are removed.
 */
export function cleanText(text: string): string {
  let result = ''
  for (const character of text) {
    const codePoint = character.codePointAt(0)!
    if (codePoint === 0) continue
    result += codePoint >= 0xd800 && codePoint <= 0xdfff ? String.fromCharCode(0xfffd) : character
  }
  return result
}

/** The text as an http(s) URL if it is exactly one (surrounding whitespace allowed), otherwise null. */
export function httpUrl(text: string): string | null {
  const trimmed = text.trim()
  if (trimmed.length === 0 || trimmed.length > 2048 || /\s/.test(trimmed)) return null
  try {
    const url = new URL(trimmed)
    return url.protocol === 'http:' || url.protocol === 'https:' ? url.href : null
  } catch {
    return null
  }
}

/**
 * Why a transfer did not complete. Host codes (docs/protocol.md) plus local ones: `not_available`
 * (no clipboard feature on this connection), `too_long_to_type`, `disconnected`.
 */
export type TransferError = string

export type Outgoing =
  | { kind: 'idle' }
  | { kind: 'sending'; deliver: TransferDelivery; sent: number; parts: number }
  | { kind: 'delivering'; deliver: TransferDelivery }
  | { kind: 'done'; deliver: TransferDelivery; characters: number; warning?: string }
  | { kind: 'failed'; deliver: TransferDelivery; error: TransferError; bytes?: number }

export type Incoming =
  | { kind: 'idle' }
  | { kind: 'requesting' }
  | { kind: 'receiving'; received: number; parts: number }
  | { kind: 'failed'; error: TransferError; bytes?: number }

export interface ReceivedText {
  text: string
  at: number
}

export interface TransferSnapshot {
  /** The session is ready and the host granted the clipboard feature. */
  available: boolean
  /** A session is ready (whether or not transfer is allowed on it). */
  connected: boolean
  /** The session runs over TLS. */
  secure: boolean
  outgoing: Outgoing
  incoming: Incoming
  /** The latest text from the PC: in memory only, never stored. */
  received: ReceivedText | null
}

export interface TransferPort {
  send(message: ClientMessage): void
  /** Bytes queued in the socket but not yet sent. */
  bufferedAmount(): number
}

export interface TransferTimers {
  setTimeout(callback: () => void, ms: number): unknown
  clearTimeout(handle: unknown): void
  scheduleFrame(callback: () => void): void
  now(): number
}

const defaultTimers: TransferTimers = {
  setTimeout: (callback, ms) => setTimeout(callback, ms),
  clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
  scheduleFrame: (callback) => requestAnimationFrame(() => callback()),
  now: () => Date.now(),
}

type TransferHostMessage = Extract<HostMessage, { type: 'transfer.text' | 'transfer.ack' | 'transfer.result' }>

/**
 * Both transfer directions of one connection. Sends a part only after the previous one was
 * acknowledged (stop-and-wait) and while the socket is not backed up, so at most one ~16 KB part is
 * ever queued ahead of pointer input. Everything in flight ends with the session; nothing is retried
 * automatically (the text stays in the field, and the user taps again).
 */
export class TransferClient {
  private readonly port: TransferPort
  private readonly timers: TransferTimers
  private readonly idPrefix: string
  private readonly listeners = new Set<() => void>()
  private snapshot: TransferSnapshot = {
    available: false,
    connected: false,
    secure: false,
    outgoing: { kind: 'idle' },
    incoming: { kind: 'idle' },
    received: null,
  }

  private counter = 0
  private out: { id: string; deliver: TransferDelivery; parts: string[]; next: number; characters: number } | null = null
  private outTimer: unknown = null
  private sendPending = false
  private inbound: { id: string; parts: string[]; total: number; size: number } | null = null
  private inTimer: unknown = null

  constructor(port: TransferPort, timers: TransferTimers = defaultTimers, random: () => number = Math.random) {
    this.port = port
    this.timers = timers
    this.idPrefix = Math.floor(random() * 36 ** 4).toString(36)
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): TransferSnapshot => this.snapshot

  /** A session became ready; transfer is available only if the host granted the clipboard feature. */
  sessionStarted(features: readonly string[], secure: boolean): void {
    this.update({ available: features.includes('clipboard'), connected: true, secure })
  }

  /** The session ended: anything in flight is lost (the host delivers nothing partial). */
  sessionEnded(): void {
    this.clearOutgoing()
    this.clearIncoming()
    const { outgoing, incoming } = this.snapshot
    this.update({
      available: false,
      connected: false,
      outgoing: outgoing.kind === 'sending' || outgoing.kind === 'delivering' ? { kind: 'failed', deliver: outgoing.deliver, error: 'disconnected' } : outgoing,
      incoming: incoming.kind === 'requesting' || incoming.kind === 'receiving' ? { kind: 'failed', error: 'disconnected' } : incoming,
    })
  }

  /** True while text is on its way to the PC or being delivered there. */
  get isSending(): boolean {
    return this.out !== null
  }

  /** Starts sending text to the PC. Returns false (with the reason in the snapshot) if it can't start. */
  send(text: string, deliver: TransferDelivery): boolean {
    if (this.out) return false
    const fail = (error: TransferError, bytes?: number) => {
      this.update({ outgoing: { kind: 'failed', deliver, error, ...(bytes !== undefined && { bytes }) } })
      return false
    }
    if (!this.snapshot.available) return fail('not_available')
    const clean = cleanText(text)
    if (clean.length === 0) return fail('empty')
    const bytes = utf8Length(clean)
    if (bytes > MAX_TRANSFER_TEXT_BYTES) return fail('too_large', bytes)
    if (deliver === 'type' && clean.length > MAX_TYPE_CHARS) return fail('too_long_to_type')
    const parts = splitText(clean)
    if (parts.length > MAX_TRANSFER_PARTS) return fail('too_large', bytes)

    this.out = { id: this.nextId(), deliver, parts, next: 0, characters: clean.length }
    this.update({ outgoing: { kind: 'sending', deliver, sent: 0, parts: parts.length } })
    this.sendNextPart()
    return true
  }

  /** Abandons text on its way to the PC. While the PC is typing it, typing stops between chunks. */
  cancel(): void {
    const out = this.out
    if (!out) return
    this.port.send({ type: 'transfer.cancel', id: out.id })
    this.clearOutgoing()
    this.update({ outgoing: { kind: 'failed', deliver: out.deliver, error: 'cancelled' } })
  }

  /** Asks for the PC clipboard. Only ever on an explicit tap. */
  requestClipboard(): boolean {
    if (!this.snapshot.available || this.inbound) return false
    this.inbound = { id: this.nextId(), parts: [], total: 0, size: 0 }
    this.port.send({ type: 'clipboard.get', id: this.inbound.id })
    this.restartIncomingTimer()
    this.update({ incoming: { kind: 'requesting' } })
    return true
  }

  cancelIncoming(): void {
    const inbound = this.inbound
    if (!inbound) return
    this.port.send({ type: 'transfer.cancel', id: inbound.id })
    this.clearIncoming()
    this.update({ incoming: { kind: 'idle' } })
  }

  /** Forgets the received text (it only ever lives in memory). */
  clearReceived(): void {
    this.update({ received: null, incoming: { kind: 'idle' } })
  }

  /** Clears a finished or failed outgoing status. */
  dismissOutgoing(): void {
    if (!this.out) this.update({ outgoing: { kind: 'idle' } })
  }

  dispose(): void {
    this.clearOutgoing()
    this.clearIncoming()
    this.listeners.clear()
  }

  handle(message: TransferHostMessage): void {
    switch (message.type) {
      case 'transfer.ack':
        this.onAck(message.id, message.part)
        break
      case 'transfer.result':
        this.onResult(message)
        break
      case 'transfer.text':
        this.onPart(message.id, message.part, message.parts, message.text)
        break
    }
  }

  private onAck(id: string, part: number): void {
    const out = this.out
    if (!out || out.id !== id || part !== out.next - 1) return
    if (out.next < out.parts.length) {
      this.update({ outgoing: { kind: 'sending', deliver: out.deliver, sent: out.next, parts: out.parts.length } })
      this.sendNextPart()
    } else {
      // Every part arrived; the PC now writes, pastes or types it, then sends the result.
      this.restartOutgoingTimer()
      this.update({ outgoing: { kind: 'delivering', deliver: out.deliver } })
    }
  }

  private onResult(message: Extract<TransferHostMessage, { type: 'transfer.result' }>): void {
    const out = this.out
    if (out && out.id === message.id) {
      this.clearOutgoing()
      this.update({
        outgoing: message.ok
          ? { kind: 'done', deliver: out.deliver, characters: out.characters, ...(message.warning !== undefined && { warning: message.warning }) }
          : { kind: 'failed', deliver: out.deliver, error: message.error ?? 'failed', ...(message.bytes !== undefined && { bytes: message.bytes }) },
      })
      return
    }
    if (this.inbound && this.inbound.id === message.id) {
      this.clearIncoming()
      this.update({ incoming: { kind: 'failed', error: message.error ?? 'failed', ...(message.bytes !== undefined && { bytes: message.bytes }) } })
    }
  }

  private onPart(id: string, part: number, parts: number, text: string): void {
    const inbound = this.inbound
    if (!inbound || inbound.id !== id) return
    if (part !== inbound.parts.length || (part > 0 && parts !== inbound.total)) {
      this.failIncoming('out_of_order')
      return
    }
    inbound.total = parts
    inbound.size += text.length
    if (inbound.size > MAX_TRANSFER_TEXT_BYTES) {
      this.failIncoming('too_large')
      return
    }
    inbound.parts.push(text)
    this.port.send({ type: 'transfer.ack', id, part })
    if (inbound.parts.length < parts) {
      this.restartIncomingTimer()
      this.update({ incoming: { kind: 'receiving', received: inbound.parts.length, parts } })
      return
    }
    this.clearIncoming()
    this.update({ incoming: { kind: 'idle' }, received: { text: inbound.parts.join(''), at: this.timers.now() } })
  }

  private failIncoming(error: TransferError): void {
    const inbound = this.inbound
    if (inbound) this.port.send({ type: 'transfer.cancel', id: inbound.id })
    this.clearIncoming()
    this.update({ incoming: { kind: 'failed', error } })
  }

  /** Sends the next part, unless the socket is backed up (then it tries again next frame). */
  private sendNextPart(): void {
    const out = this.out
    if (!out || this.sendPending) return
    if (this.port.bufferedAmount() > MAX_BUFFERED_BYTES) {
      this.sendPending = true
      this.timers.scheduleFrame(() => {
        this.sendPending = false
        this.sendNextPart()
      })
      return
    }
    const part = out.next
    out.next += 1
    this.port.send({ type: 'transfer.text', id: out.id, deliver: out.deliver, part, parts: out.parts.length, text: out.parts[part]! })
    this.restartOutgoingTimer()
  }

  private restartOutgoingTimer(): void {
    if (this.outTimer !== null) this.timers.clearTimeout(this.outTimer)
    this.outTimer = this.timers.setTimeout(() => {
      const out = this.out
      if (!out) return
      this.port.send({ type: 'transfer.cancel', id: out.id })
      this.clearOutgoing()
      this.update({ outgoing: { kind: 'failed', deliver: out.deliver, error: 'timeout' } })
    }, TRANSFER_IDLE_TIMEOUT_MS)
  }

  private restartIncomingTimer(): void {
    if (this.inTimer !== null) this.timers.clearTimeout(this.inTimer)
    this.inTimer = this.timers.setTimeout(() => this.failIncoming('timeout'), TRANSFER_IDLE_TIMEOUT_MS)
  }

  private clearOutgoing(): void {
    if (this.outTimer !== null) this.timers.clearTimeout(this.outTimer)
    this.outTimer = null
    this.out = null
  }

  private clearIncoming(): void {
    if (this.inTimer !== null) this.timers.clearTimeout(this.inTimer)
    this.inTimer = null
    this.inbound = null
  }

  private nextId(): string {
    this.counter += 1
    return `${this.idPrefix}-${this.counter.toString(36)}`
  }

  private update(partial: Partial<TransferSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}
