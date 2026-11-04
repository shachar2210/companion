// S2 keyboard lab: what a recording contains, and how DOM events become recorded entries. A
// development tool (docs/s2-keyboard-lab.md): it observes only the lab's own test field, never
// sends keystrokes to the PC, and a recording leaves the phone only when the user taps Save on PC.

import { utf8Length } from '../transfer'

export const LAB_KIND = 'companion-keyboard-lab'
export const LAB_VERSION = 1

/** Most entries per recording; later ones are only counted (`dropped`). */
export const MAX_EVENTS = 2000

/** Budget for the entries, in UTF-8 bytes of JSON, so a saved recording stays well under the 256 KB transfer limit. */
export const MAX_EVENT_BYTES = 200_000

/** Longest field value or event data kept per entry (the dummy phrases are much shorter). */
export const MAX_VALUE = 300

/**
 * A character kept at the start of the field, so that Backspace on a field that looks empty still
 * deletes something the page can see. The lab puts it back whenever the field becomes empty.
 */
export type Sentinel = 'none' | 'zwsp' | 'space'

export const SENTINEL_TEXT: Record<Sentinel, string> = {
  none: '',
  zwsp: '​',
  space: ' ',
}

export interface LabFieldConfig {
  element: 'textarea' | 'input'
  autocorrect: boolean
  autocapitalize: boolean
  spellcheck: boolean
  sentinel: Sentinel
  /** Cancel undo gestures (shake, three-finger swipe): beforeinput historyUndo/historyRedo. */
  blockUndo: boolean
}

export const DEFAULT_FIELD: LabFieldConfig = {
  element: 'textarea',
  autocorrect: true,
  autocapitalize: true,
  spellcheck: true,
  sentinel: 'none',
  blockUndo: false,
}

/** One recorded entry: when (ms since the start), what, and whether the lab field had the focus. */
export interface LabEvent {
  t: number
  type: string
  focused: boolean
  [field: string]: string | number | boolean | null | undefined
}

export type LabEntry = Omit<LabEvent, 't' | 'focused'>

/** What the user noticed, answered after stopping (yes/no only, no free text). */
export interface LabObservations {
  keyboardClosed: boolean
  unexpectedText: boolean
}

export interface LabRecording {
  kind: typeof LAB_KIND
  version: typeof LAB_VERSION
  scenario: string
  recordedAt: string
  durationMs: number
  device: {
    userAgent: string
    width: number
    height: number
    dpr: number
    standalone: boolean
    secure: boolean
  }
  field: LabFieldConfig & {
    enterkeyhint: string
    dir: string
    autocomplete: string
  }
  observations: LabObservations
  events: LabEvent[]
  final: FieldState
  dropped: number
}

/** The parts of a text field the recorder reads. */
export interface FieldState {
  value: string
  selectionStart: number | null
  selectionEnd: number | null
}

export function clip(value: string): string {
  return value.length > MAX_VALUE ? value.slice(0, MAX_VALUE) : value
}

function modifiers(e: { shiftKey: boolean; ctrlKey: boolean; altKey: boolean; metaKey: boolean }): string {
  return `${e.shiftKey ? 's' : ''}${e.ctrlKey ? 'c' : ''}${e.altKey ? 'a' : ''}${e.metaKey ? 'm' : ''}`
}

type KeyLike = Pick<KeyboardEvent, 'type' | 'key' | 'code' | 'keyCode' | 'location' | 'repeat' | 'isComposing' | 'shiftKey' | 'ctrlKey' | 'altKey' | 'metaKey'>

export interface InputLike {
  type: string
  inputType: string
  data: string | null
  isComposing: boolean
  cancelable?: boolean
  /** Number of static ranges from getTargetRanges(), when available. */
  targetRanges?: number | null
  /** Plain text of the event's dataTransfer (Safari puts autocorrect replacements there); never read for pastes. */
  transfer?: string | null
  /** The lab cancelled it (blocked undo or paste). */
  prevented?: boolean
}

/** keydown / keyup. */
export function keyEntry(e: KeyLike): LabEntry {
  return {
    type: e.type,
    key: e.key,
    code: e.code,
    keyCode: e.keyCode,
    location: e.location,
    repeat: e.repeat,
    isComposing: e.isComposing,
    mods: modifiers(e),
  }
}

/**
 * beforeinput (`field` before the change) or input (after it). The value is what the user typed in
 * the lab field: the scenario's dummy phrase.
 */
export function inputEntry(e: InputLike, field: FieldState): LabEntry {
  const entry: LabEntry = {
    type: e.type,
    inputType: e.inputType,
    data: e.data === null ? null : clip(e.data),
    isComposing: e.isComposing,
    value: clip(field.value),
    selStart: field.selectionStart,
    selEnd: field.selectionEnd,
  }
  if (e.type === 'beforeinput') {
    entry.cancelable = e.cancelable ?? null
    entry.ranges = e.targetRanges ?? null
    if (e.transfer !== undefined) entry.transfer = e.transfer === null ? null : clip(e.transfer)
    if (e.prevented) entry.prevented = true
  }
  return entry
}

export function compositionEntry(type: string, data: string | null): LabEntry {
  return { type, data: data === null ? null : clip(data) }
}

export function selectionEntry(type: string, field: FieldState): LabEntry {
  return { type, selStart: field.selectionStart, selEnd: field.selectionEnd }
}

/** start, reset (the lab's Reset button) and restore (the sentinel put back): a change made by the lab itself. */
export function fieldEntry(type: 'start' | 'reset' | 'restore', field: FieldState): LabEntry {
  return {
    type,
    value: clip(field.value),
    selStart: field.selectionStart,
    selEnd: field.selectionEnd,
  }
}

/** focus / blur of the field; `related` describes the element taking or giving the focus (tag and class, never content). */
export function focusEntry(type: 'focus' | 'blur', related: string | null): LabEntry {
  return { type, related }
}

/** A touch on the touchpad: the phase and how many fingers are on the pad afterwards (never where). */
export function padEntry(phase: 'down' | 'up' | 'cancel', pointers?: number): LabEntry {
  return pointers === undefined ? { type: 'pad', phase } : { type: 'pad', phase, pointers }
}

export function stripEntry(name: string): LabEntry {
  return { type: 'strip', name }
}

export interface ViewportLike {
  width: number
  height: number
  offsetTop: number
  pageTop: number
  scale: number
}

export function viewportEntry(viewport: ViewportLike, innerHeight: number, scrollY: number): LabEntry {
  const round = (n: number) => Math.round(n * 10) / 10
  return {
    type: 'viewport',
    width: round(viewport.width),
    height: round(viewport.height),
    offsetTop: round(viewport.offsetTop),
    pageTop: round(viewport.pageTop),
    scale: round(viewport.scale * 100) / 100,
    innerHeight,
    scrollY: round(scrollY),
  }
}

/** A short description of an element for focus changes: tag and first class, never text or attributes. */
export function describeElement(element: { tagName: string; className?: unknown } | null): string | null {
  if (!element) return null
  const className = typeof element.className === 'string' ? element.className.trim().split(/\s+/)[0] : ''
  return `${element.tagName.toLowerCase()}${className ? `.${className}` : ''}`
}

/** Collects entries with timestamps, within a count and a byte budget. */
export class LabLog {
  readonly events: LabEvent[] = []
  dropped = 0
  private bytes = 0
  private readonly start: number
  private readonly now: () => number

  constructor(now: () => number) {
    this.now = now
    this.start = now()
  }

  /** Milliseconds since the log started. */
  elapsed(): number {
    return Math.round((this.now() - this.start) * 10) / 10
  }

  add(entry: LabEntry, focused: boolean): LabEvent | null {
    const event = { t: this.elapsed(), focused, ...entry } as LabEvent
    const size = utf8Length(JSON.stringify(event)) + 1
    if (this.events.length >= MAX_EVENTS || this.bytes + size > MAX_EVENT_BYTES) {
      this.dropped += 1
      return null
    }
    this.bytes += size
    this.events.push(event)
    return event
  }
}

/** One line for the live log: just the essentials of an entry. */
export function describe(event: LabEvent): string {
  const parts: string[] = [`${event.t.toFixed(0)}ms`, event.type]
  for (const name of ['inputType', 'key', 'data', 'phase', 'pointers', 'name', 'mode', 'height', 'pad', 'related', 'state']) {
    const value = event[name]
    if (value !== undefined && value !== null && value !== '') parts.push(`${name}=${JSON.stringify(value)}`)
  }
  if (event.prevented) parts.push('(cancelled)')
  if (!event.focused) parts.push('(unfocused)')
  return parts.join(' ')
}

export interface RecordingContext {
  scenario: string
  recordedAt: Date
  durationMs: number
  device: LabRecording['device']
  field: LabFieldConfig
  observations: LabObservations
  final: FieldState
}

/** The recording as saved: every entry plus the context needed to read it later. */
export function buildRecording(log: Pick<LabLog, 'events' | 'dropped'>, context: RecordingContext): LabRecording {
  return {
    kind: LAB_KIND,
    version: LAB_VERSION,
    scenario: context.scenario,
    recordedAt: context.recordedAt.toISOString(),
    durationMs: Math.round(context.durationMs),
    device: context.device,
    field: {
      ...context.field,
      enterkeyhint: 'enter',
      dir: 'auto',
      autocomplete: 'off',
    },
    observations: context.observations,
    events: log.events,
    final: { ...context.final, value: clip(context.final.value) },
    dropped: log.dropped,
  }
}
