import type { PongTiming } from './protocol'

/** Where a delay came from. See docs/diagnostics.md for how to read them together. */
export type DiagnosticSource =
  | 'phone-to-pc' // A ping took unusually long to reach the PC (network, upload direction).
  | 'pc-to-phone' // A pong took unusually long to come back (network, download direction).
  | 'no-traffic' // The PC received nothing for a while although the phone pings 4x per second.
  | 'phone-browser' // The phone's page was busy: no animation frame, or input events handled late.
  | 'pc-host' // The host process stalled (GC pause, CPU or thread-pool starvation).
  | 'windows-input' // A SendInput call was slow.
  | 'send-backlog' // The phone's socket buffer backed up (the link stalled); motion was held back.

export const SOURCES: readonly DiagnosticSource[] = [
  'phone-to-pc',
  'pc-to-phone',
  'no-traffic',
  'phone-browser',
  'pc-host',
  'windows-input',
  'send-backlog',
]

export const THRESHOLDS = {
  networkMs: 250,
  noTrafficMs: 750,
  frameGapMs: 250,
  inputDelayMs: 150,
  hostStallMs: 100,
  windowsInputMs: 20,
  backlogMs: 100,
} as const

/** Ping interval while diagnostics are on, so short stalls are visible. */
export const DIAGNOSTIC_PING_MS = 250

export interface DiagnosticEvent {
  /** Wall-clock time (ms since epoch) of the end of the delay. */
  at: number
  source: DiagnosticSource
  ms: number
}

export interface DiagnosticsSnapshot {
  enabled: boolean
  samples: number
  networkRtt: { medianMs: number; p95Ms: number; maxMs: number } | null
  counts: Record<DiagnosticSource, number>
  /** Newest first. */
  recent: DiagnosticEvent[]
  total: number
}

/** A pong with the client-side times of its ping and its arrival (performance.now() ms). */
export interface PongSample extends PongTiming {
  pingSentAt: number
  pongReceivedAt: number
}

const WINDOW = 240 // ~1 minute of pings at 4 per second
const MERGE_MS = 1500 // One freeze often shows up in several consecutive samples.
const RECENT = 12

/**
 * Optional, in-memory diagnostics for "the cursor froze" reports. Separates network delay by
 * direction (relative one-way delays from host timestamps), phone page stalls, host stalls and slow
 * Windows input calls. Never records pointer positions or input contents, and never sends anything.
 */
export class Diagnostics {
  private readonly wallClock: () => number
  private readonly notifyDelayMs: number
  private readonly listeners = new Set<() => void>()
  private enabled = false
  private rtts: number[] = []
  private ups: number[] = []
  private downs: number[] = []
  private events: DiagnosticEvent[] = []
  private counts = emptyCounts()
  private total = 0
  private snapshot: DiagnosticsSnapshot
  private notifyTimer: ReturnType<typeof setTimeout> | null = null

  constructor(options: { wallClock?: () => number; notifyDelayMs?: number } = {}) {
    this.wallClock = options.wallClock ?? Date.now
    this.notifyDelayMs = options.notifyDelayMs ?? 500
    this.snapshot = this.buildSnapshot()
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): DiagnosticsSnapshot => this.snapshot

  get isEnabled(): boolean {
    return this.enabled
  }

  setEnabled(enabled: boolean): void {
    if (enabled === this.enabled) return
    this.enabled = enabled
    if (!enabled) this.clear()
    this.publish(true)
  }

  reset(): void {
    this.clear()
    this.publish(true)
  }

  recordPong(sample: PongSample): void {
    if (!this.enabled) return
    const hostHold = sample.sentAt - sample.receivedAt
    push(this.rtts, sample.pongReceivedAt - sample.pingSentAt - hostHold)
    // One-way delays include an unknown clock offset, so only their excess over the recent minimum counts.
    const up = sample.receivedAt - sample.pingSentAt
    const down = sample.pongReceivedAt - sample.sentAt
    push(this.ups, up)
    push(this.downs, down)
    this.check('phone-to-pc', up - Math.min(...this.ups), THRESHOLDS.networkMs)
    this.check('pc-to-phone', down - Math.min(...this.downs), THRESHOLDS.networkMs)
    this.check('no-traffic', sample.maxGapMs, THRESHOLDS.noTrafficMs)
    this.check('pc-host', sample.maxStallMs, THRESHOLDS.hostStallMs)
    this.check('windows-input', sample.maxInputMs, THRESHOLDS.windowsInputMs)
    this.publish(false)
  }

  /** Time between two animation frames while the page is visible. */
  recordFrameGap(ms: number): void {
    if (this.enabled && this.check('phone-browser', ms, THRESHOLDS.frameGapMs)) this.publish(false)
  }

  /** How late an input event was handled after the browser created it. */
  recordInputDelay(ms: number): void {
    if (this.enabled && this.check('phone-browser', ms, THRESHOLDS.inputDelayMs)) this.publish(false)
  }

  /** How long motion was held back because the socket's send buffer was backed up. */
  recordBacklog(ms: number): void {
    if (this.enabled && this.check('send-backlog', ms, THRESHOLDS.backlogMs)) this.publish(false)
  }

  /** Plain-text summary to screenshot or paste into a bug report. */
  report(): string {
    const s = this.snapshot
    const lines = [`Companion diagnostics (${s.samples} pings)`]
    if (s.networkRtt) {
      lines.push(`Network round trip: median ${fmt(s.networkRtt.medianMs)}, p95 ${fmt(s.networkRtt.p95Ms)}, max ${fmt(s.networkRtt.maxMs)}`)
    }
    for (const source of SOURCES) lines.push(`${source}: ${s.counts[source]}`)
    for (const event of s.recent) lines.push(`${new Date(event.at).toLocaleTimeString()} ${event.source} ${fmt(event.ms)}`)
    return lines.join('\n')
  }

  private check(source: DiagnosticSource, ms: number, threshold: number): boolean {
    if (!(ms >= threshold)) return false
    const at = this.wallClock()
    const last = this.events.find((e) => e.source === source)
    if (last && at - last.at <= MERGE_MS) {
      last.ms = Math.max(last.ms, ms)
      last.at = at
      return true
    }
    this.events.unshift({ at, source, ms })
    this.events.length = Math.min(this.events.length, 50)
    this.counts[source] += 1
    this.total += 1
    return true
  }

  private clear(): void {
    this.rtts = []
    this.ups = []
    this.downs = []
    this.events = []
    this.counts = emptyCounts()
    this.total = 0
  }

  /** Rebuilds the snapshot at most every notifyDelayMs (pongs arrive 4x per second). */
  private publish(immediately: boolean): void {
    const flush = () => {
      this.notifyTimer = null
      this.snapshot = this.buildSnapshot()
      for (const listener of this.listeners) listener()
    }
    if (immediately || this.notifyDelayMs <= 0) {
      if (this.notifyTimer) clearTimeout(this.notifyTimer)
      flush()
    } else if (!this.notifyTimer) {
      this.notifyTimer = setTimeout(flush, this.notifyDelayMs)
    }
  }

  private buildSnapshot(): DiagnosticsSnapshot {
    const sorted = [...this.rtts].sort((a, b) => a - b)
    return {
      enabled: this.enabled,
      samples: sorted.length,
      networkRtt: sorted.length
        ? { medianMs: nearestRank(sorted, 0.5), p95Ms: nearestRank(sorted, 0.95), maxMs: sorted[sorted.length - 1] ?? 0 }
        : null,
      counts: { ...this.counts },
      recent: this.events.slice(0, RECENT).map((e) => ({ ...e })),
      total: this.total,
    }
  }
}

/** Measures gaps between animation frames while diagnostics are on and the page is visible. */
export function startFrameMonitor(diagnostics: Diagnostics): () => void {
  let last: number | null = null
  let handle = 0
  const frame = (now: number) => {
    if (last !== null && document.visibilityState === 'visible') diagnostics.recordFrameGap(now - last)
    last = now
    handle = requestAnimationFrame(frame)
  }
  // Frames stop while the page is hidden; don't count that as a stall.
  const onVisibility = () => {
    last = null
  }
  document.addEventListener('visibilitychange', onVisibility)
  handle = requestAnimationFrame(frame)
  return () => {
    cancelAnimationFrame(handle)
    document.removeEventListener('visibilitychange', onVisibility)
  }
}

function emptyCounts(): Record<DiagnosticSource, number> {
  return Object.fromEntries(SOURCES.map((s) => [s, 0])) as Record<DiagnosticSource, number>
}

function push(values: number[], value: number): void {
  values.push(value)
  if (values.length > WINDOW) values.shift()
}

function nearestRank(sorted: number[], percentile: number): number {
  const index = Math.max(0, Math.ceil(percentile * sorted.length) - 1)
  return sorted[Math.min(index, sorted.length - 1)] ?? 0
}

function fmt(ms: number): string {
  return ms >= 1000 ? `${(ms / 1000).toFixed(1)} s` : `${Math.round(ms)} ms`
}
