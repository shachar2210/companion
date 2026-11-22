// Live video on the phone (M2.2): H.264 from the PC, over the session's own authenticated WebSocket, decoded with
// WebCodecs (Safari 16.4+, Chrome) and drawn on a canvas as soon as each frame is decoded. No buffer of frames: the PC
// sends at most a few ahead of what this page acknowledged (live.ack), so what shows is never far behind the desktop.
// Frames live only in this page's memory, never stored or sent anywhere. See docs/screen-preview.md §14.

import { SCREEN_PART_BYTES, type ClientMessage, type HostMessage, type LiveQuality, type LiveState } from './protocol'

export interface LiveSnapshot {
  /** 'off': not asked for; 'starting': asked, no answer yet; then the PC's word. */
  state: 'off' | 'starting' | LiveState
  /** Why it is paused or stopped (the PC's code, or this page's: 'unsupported', 'background', 'disconnected', 'decoder'). */
  reason: string | null
  display: number
  quality: LiveQuality
  /** The picture's size (0 until running). */
  width: number
  height: number
  encoder: string | null
  /** The frame on screen: what a tap on Live names. Null before the first frame of this run. */
  shownSeq: number | null
  /** Frames drawn a second, over the last second or so; null until measured. */
  fps: number | null
  /** From the frame's last part to drawn, in ms (the phone's own decoding). */
  decodeMs: number | null
  /** The PC's numbers (live.stats). */
  stats: Extract<HostMessage, { type: 'live.stats' }> | null
}

/** What a decoded frame needs to offer: drawn, then closed. */
export interface DecodedFrame {
  readonly timestamp: number
  readonly displayWidth: number
  readonly displayHeight: number
  close(): void
}

export interface LiveDecoder {
  readonly state: string
  configure(config: { codec: string; description: Uint8Array; optimizeForLatency: boolean; codedWidth?: number; codedHeight?: number }): void
  decode(chunk: { type: 'key' | 'delta'; timestamp: number; data: Uint8Array }): void
  close(): void
}

/** The browser's parts Live uses; tests substitute fakes. */
export interface LiveEnvironment {
  /** WebCodecs with H.264 is there. */
  supported(): boolean
  createDecoder(output: (frame: DecodedFrame) => void, error: (error: unknown) => void): LiveDecoder
  now(): number
}

const browserEnvironment: LiveEnvironment = {
  supported: () => typeof globalThis.VideoDecoder === 'function' && typeof globalThis.EncodedVideoChunk === 'function',
  createDecoder: (output, error) => {
    const decoder = new VideoDecoder({ output: (frame) => output(frame), error: (e) => error(e) })
    return {
      get state() {
        return decoder.state
      },
      configure: (config) => decoder.configure(config as VideoDecoderConfig),
      decode: (chunk) => decoder.decode(new EncodedVideoChunk({ type: chunk.type, timestamp: chunk.timestamp, data: chunk.data })),
      close: () => {
        if (decoder.state !== 'closed') decoder.close()
      },
    }
  },
  now: () => performance.now(),
}

const OFF: LiveSnapshot = {
  state: 'off',
  reason: null,
  display: 0,
  quality: '720p',
  width: 0,
  height: 0,
  encoder: null,
  shownSeq: null,
  fps: null,
  decodeMs: null,
  stats: null,
}

/** The parts of one live frame, as they arrive. */
interface Assembly {
  seq: number
  key: boolean
  bytes: number
  parts: number
  chunks: ArrayBuffer[]
}

export class LiveVideoClient {
  private readonly listeners = new Set<() => void>()
  private snapshot: LiveSnapshot = OFF
  private decoder: LiveDecoder | null = null
  private configuredSps: string | null = null
  private needKey = true
  private keyAsked = false
  private assembly: Assembly | null = null
  private draw: ((frame: DecodedFrame) => void) | null = null
  private readonly arrived = new Map<number, number>()
  private readonly drawnAt: number[] = []
  private readonly send: (message: ClientMessage) => void
  private readonly env: LiveEnvironment

  constructor(send: (message: ClientMessage) => void, env: LiveEnvironment = browserEnvironment) {
    this.send = send
    this.env = env
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): LiveSnapshot => this.snapshot

  /** This browser can decode Live (WebCodecs H.264). */
  get supported(): boolean {
    return this.env.supported()
  }

  /** Live is asked for or running (a tap should name a live frame, the picture is the canvas). */
  get active(): boolean {
    return this.snapshot.state !== 'off' && this.snapshot.state !== 'stopped'
  }

  // ---- The owner's choices

  start(display: number, quality: LiveQuality): void {
    if (!this.supported) {
      this.update({ ...OFF, state: 'stopped', reason: 'unsupported', display, quality })
      return
    }
    this.resetDecoder()
    this.assembly = null
    this.update({ ...OFF, state: 'starting', display, quality })
    this.send({ type: 'live.start', display, quality })
  }

  stop(reason: string | null = null): void {
    if (this.snapshot.state === 'off') return
    const wasActive = this.active
    this.resetDecoder()
    this.assembly = null
    this.update({ ...OFF, display: this.snapshot.display, quality: this.snapshot.quality, reason })
    if (wasActive) this.send({ type: 'live.stop' })
  }

  /** The app went to the background (or the screen locked): Live stops at once and says why. */
  pageHidden(): void {
    if (this.active) this.stop('background')
  }

  /** The session ended: nothing survives it; the owner starts Live again. */
  sessionEnded(): void {
    this.resetDecoder()
    this.assembly = null
    if (this.snapshot.state !== 'off') this.update({ ...this.snapshot, state: 'stopped', reason: 'disconnected', stats: null })
  }

  /** The page's canvas (or null when it goes): decoded frames are drawn on it, at the video's own size. */
  attachCanvas(canvas: HTMLCanvasElement | null): void {
    if (!canvas) {
      this.draw = null
      return
    }
    const context = canvas.getContext('2d', { alpha: false, desynchronized: true }) as CanvasRenderingContext2D | null
    this.draw = context
      ? (frame) => {
          if (canvas.width !== frame.displayWidth || canvas.height !== frame.displayHeight) {
            canvas.width = frame.displayWidth
            canvas.height = frame.displayHeight
          }
          context.drawImage(frame as unknown as CanvasImageSource, 0, 0)
        }
      : null
  }

  /** Tests: draw somewhere else. */
  attachDrawer(draw: ((frame: DecodedFrame) => void) | null): void {
    this.draw = draw
  }

  /** Asks the PC for a key frame (the picture looks wrong, or the decoder lost its place). */
  requestKeyFrame(): void {
    if (this.snapshot.state !== 'running' || this.keyAsked) return
    this.keyAsked = true
    this.send({ type: 'live.key' })
  }

  // ---- The PC's messages

  handle(message: Extract<HostMessage, { type: 'live.state' | 'live.frame' | 'live.stats' }>): void {
    switch (message.type) {
      case 'live.state':
        this.onState(message)
        break
      case 'live.frame':
        this.assembly = { seq: message.seq, key: message.key, bytes: message.bytes, parts: message.parts, chunks: [] }
        break
      case 'live.stats':
        if (this.active) this.update({ stats: message })
        break
    }
  }

  /** A binary part of the live frame announced last. */
  binary(data: ArrayBuffer): void {
    const assembly = this.assembly
    if (!assembly) return
    if (data.byteLength === 0 || data.byteLength > SCREEN_PART_BYTES) {
      this.assembly = null
      this.requestKeyFrame()
      return
    }
    assembly.chunks.push(data)
    if (assembly.chunks.length < assembly.parts) return
    this.assembly = null
    const bytes = new Uint8Array(assembly.bytes)
    let offset = 0
    for (const chunk of assembly.chunks) {
      if (offset + chunk.byteLength > bytes.length) return this.requestKeyFrame()
      bytes.set(new Uint8Array(chunk), offset)
      offset += chunk.byteLength
    }
    if (offset !== assembly.bytes) return this.requestKeyFrame()
    this.decodeFrame(assembly.seq, assembly.key, bytes)
  }

  // ---- Internals

  private onState(message: Extract<HostMessage, { type: 'live.state' }>): void {
    if (this.snapshot.state === 'off') return // Stopped here already: a late answer changes nothing.
    if (message.state === 'running') {
      // A (new) start: from a key frame. The canvas keeps its last picture until the first new one is drawn.
      if (message.width !== this.snapshot.width || message.height !== this.snapshot.height || this.snapshot.state !== 'running') this.resetDecoder()
      this.update({ state: 'running', reason: null, display: message.display, width: message.width, height: message.height, encoder: message.encoder ?? null })
    } else if (message.state === 'paused') {
      this.resetDecoder()
      this.update({ state: 'paused', reason: message.reason ?? null })
    } else {
      this.resetDecoder()
      this.update({ state: 'stopped', reason: message.reason ?? null, stats: null })
    }
  }

  private decodeFrame(seq: number, key: boolean, annexB: Uint8Array): void {
    if (this.snapshot.state !== 'running') return
    const nals = splitAnnexB(annexB)
    if (key) {
      const sps = nals.find((n) => (n[0]! & 0x1f) === 7)
      const pps = nals.find((n) => (n[0]! & 0x1f) === 8)
      const spsKey = sps ? hex(sps) : null
      if (sps && pps && (spsKey !== this.configuredSps || !this.decoder || this.decoder.state === 'closed')) {
        this.ensureDecoder()
        try {
          this.decoder!.configure({ codec: codecString(sps), description: avcDescription(sps, pps), optimizeForLatency: true })
          this.configuredSps = spsKey
        } catch {
          this.failDecoder()
          return
        }
      }
      if (this.configuredSps) this.needKey = false
      this.keyAsked = false
    }
    if (this.needKey || !this.decoder || this.decoder.state !== 'configured') {
      // Can't decode this one (no key frame yet): acknowledge it so the PC goes on, and ask for a key frame.
      this.send({ type: 'live.ack', seq })
      this.requestKeyFrame()
      return
    }
    const slices = nals.filter((n) => {
      const type = n[0]! & 0x1f
      return type !== 7 && type !== 8 && type !== 9 // Parameter sets are in the description; no access unit delimiters.
    })
    this.arrived.set(seq, this.env.now())
    try {
      this.decoder.decode({ type: key ? 'key' : 'delta', timestamp: seq * 1000, data: toAvcc(slices) })
    } catch {
      this.arrived.delete(seq)
      this.failDecoder()
    }
  }

  private ensureDecoder(): void {
    if (this.decoder && this.decoder.state !== 'closed') return
    this.decoder = this.env.createDecoder(
      (frame) => this.onDecoded(frame),
      () => this.failDecoder(),
    )
  }

  private onDecoded(frame: DecodedFrame): void {
    const seq = Math.round(frame.timestamp / 1000)
    try {
      if (this.snapshot.state === 'running') this.draw?.(frame)
    } finally {
      frame.close()
    }
    if (this.snapshot.state !== 'running') return
    const now = this.env.now()
    const arrived = this.arrived.get(seq)
    for (const old of this.arrived.keys()) if (old <= seq) this.arrived.delete(old)
    this.drawnAt.push(now)
    while (this.drawnAt.length > 0 && now - this.drawnAt[0]! > 1000) this.drawnAt.shift()
    const fps = this.drawnAt.length >= 2 ? ((this.drawnAt.length - 1) * 1000) / Math.max(1, now - this.drawnAt[0]!) : null
    this.send({ type: 'live.ack', seq })
    this.update({ shownSeq: seq, fps: fps === null ? this.snapshot.fps : Math.round(fps * 10) / 10, decodeMs: arrived === undefined ? this.snapshot.decodeMs : Math.round(now - arrived) })
  }

  /** The decoder failed (corrupt data, a reset by the browser): a new one from the next key frame. */
  private failDecoder(): void {
    this.resetDecoder()
    this.requestKeyFrame()
  }

  private resetDecoder(): void {
    this.decoder?.close()
    this.decoder = null
    this.configuredSps = null
    this.needKey = true
    this.keyAsked = false
    this.arrived.clear()
    this.drawnAt.length = 0
  }

  private update(partial: Partial<LiveSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}

// ---- H.264 helpers (pure; tested)

/** The NAL units of an Annex B access unit, without their start codes. */
export function splitAnnexB(data: Uint8Array): Uint8Array[] {
  const units: Uint8Array[] = []
  let start = -1
  let i = 0
  while (i + 2 < data.length) {
    if (data[i] === 0 && data[i + 1] === 0 && (data[i + 2] === 1 || (data[i + 2] === 0 && i + 3 < data.length && data[i + 3] === 1))) {
      const codeLength = data[i + 2] === 1 ? 3 : 4
      if (start >= 0) units.push(data.subarray(start, i))
      start = i + codeLength
      i = start
    } else {
      i++
    }
  }
  if (start >= 0 && start < data.length) units.push(data.subarray(start))
  return units.filter((u) => u.length > 0)
}

/** NAL units with 4-byte big-endian lengths (the 'avc' format WebCodecs takes with a description). */
export function toAvcc(units: Uint8Array[]): Uint8Array {
  const out = new Uint8Array(units.reduce((sum, u) => sum + 4 + u.length, 0))
  let offset = 0
  for (const unit of units) {
    new DataView(out.buffer).setUint32(offset, unit.length)
    out.set(unit, offset + 4)
    offset += 4 + unit.length
  }
  return out
}

/** An AVCDecoderConfigurationRecord (avcC) for one SPS and one PPS (Baseline/Main: no extension fields). */
export function avcDescription(sps: Uint8Array, pps: Uint8Array): Uint8Array {
  const out = new Uint8Array(11 + sps.length + pps.length)
  out.set([1, sps[1]!, sps[2]!, sps[3]!, 0xff, 0xe1, sps.length >> 8, sps.length & 0xff])
  out.set(sps, 8)
  const at = 8 + sps.length
  out.set([1, pps.length >> 8, pps.length & 0xff], at)
  out.set(pps, at + 3)
  return out
}

/** 'avc1.PPCCLL' from the SPS: profile, constraint flags, level. */
export function codecString(sps: Uint8Array): string {
  return `avc1.${[sps[1]!, sps[2]!, sps[3]!].map((b) => b.toString(16).padStart(2, '0')).join('')}`
}

function hex(bytes: Uint8Array): string {
  let out = ''
  for (const b of bytes) out += b.toString(16).padStart(2, '0')
  return out
}
