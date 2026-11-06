// The phone keyboard's logic (M1.2), without DOM: the compose line's reconciliation (compose.ts) bound
// to the connection, edit contexts and answers, the key strip, modifiers and shortcuts. The panel
// (components/KeyboardPanel.tsx) forwards field events and taps here. Safeguards (docs/s2-results.md):
//
// - Every edit belongs to a context; the line starts over (new context, empty field) after Return, any
//   key or shortcut, a click or drag on the touchpad, a hold, the keyboard closing, a disconnection,
//   a refusal of the current context, or an answer that doesn't come within ANSWER_TIMEOUT_MS. The
//   PC refuses edits of a closed context on its side too, so nothing computed against an old line
//   can delete text on the PC.
// - Nothing is optimistic about the PC: what was sent stays pending until acknowledged, and a refusal
//   or a timeout restarts the line rather than guessing what the PC has.
// - Nothing is queued: without the keyboard (disconnected, or not over HTTPS) nothing is sent.

import { Composer, SENTINEL } from './compose'
import { graphemes, keyForCharacter, orderModifiers, type ActionDefinition, type KeyName, type Modifier } from './keys'
import { ModifierLatches, type Latches } from './modifiers'
import type { AppId } from './protocol'

/** What the controller needs from the connection (HostConnection implements it). */
export interface KeyboardPort {
  readonly keyboardEnabled: boolean
  typeText(text: string, back: number, ctx: number): number[] | null
  pressKey(key: KeyName, modifiers?: readonly Modifier[], repeat?: number): number | null
  holdModifier(modifier: Modifier, state: 'down' | 'up'): number | null
  runAction(action: ActionDefinition, app?: AppId): number | null
  onKeyboardAnswer(listener: (answer: { seq: number; error: string | null }) => void): () => void
}

/** The compose line's text field (an HTMLTextAreaElement in the app, a plain object in tests). */
export interface ComposeField {
  value: string
  readonly selectionStart: number | null
  readonly selectionEnd: number | null
  setSelectionRange(start: number, end: number): void
}

export interface KeyboardTimers {
  now(): number
  setTimeout(callback: () => void, ms: number): unknown
  clearTimeout(handle: unknown): void
}

export type KeyboardNotice =
  /** The PC refused input (a code, never the text): the line started over. `app`: the app an action was meant for. */
  | { kind: 'refused'; code: string; app?: AppId }
  /** The PC didn't answer in time: the line started over. */
  | { kind: 'unconfirmed' }
  /** A character typed with Ctrl, Alt or Win has no key (an emoji, an accented letter, a whole word). */
  | { kind: 'no-key' }
  /** Paste into the line isn't sent (Transfer does that, with its limits). */
  | { kind: 'paste' }

export interface KeyboardState {
  latches: Latches
  /** Modifiers held down on the PC (a long press on the strip). */
  held: readonly Modifier[]
  notice: { notice: KeyboardNotice; id: number } | null
  /** The line looks empty (nothing but the sentinel), so the panel shows its hint. */
  empty: boolean
}

/** An answer later than this restarts the line: the PC may have typed nothing, or something else. */
export const ANSWER_TIMEOUT_MS = 3000

/** More edits than this in flight means the PC isn't keeping up: start over. */
export const MAX_PENDING = 48

/** How long a notice stays. */
export const NOTICE_MS = 4500

/** Input types the line refuses: pasted or dropped text (Transfer sends that) and iOS undo gestures. */
const BLOCKED = new Set(['insertFromPaste', 'insertFromPasteAsQuotation', 'insertFromDrop', 'insertFromYank', 'historyUndo', 'historyRedo'])

interface Pending {
  ctx: number
  at: number
  /** An app action's app, for the notice when the PC says another app is in front. */
  app?: AppId
}

export class KeyboardController {
  private readonly port: KeyboardPort
  private readonly timers: KeyboardTimers
  private readonly composer = new Composer()
  private readonly latches = new ModifierLatches()
  private readonly pending = new Map<number, Pending>()
  private readonly listeners = new Set<() => void>()
  private field: ComposeField | null = null
  private ctx = 1
  private held: Modifier[] = []
  private notice: KeyboardState['notice'] = null
  private noticeTimer: unknown = null
  private answerTimer: unknown = null
  private stripMods: Modifier[] | null = null
  private empty = true
  private state: KeyboardState
  private readonly stopAnswers: () => void

  constructor(port: KeyboardPort, timers: KeyboardTimers) {
    this.port = port
    this.timers = timers
    this.state = { latches: this.latches.getSnapshot(), held: [], notice: null, empty: true }
    this.latches.subscribe(() => this.publish())
    this.stopAnswers = port.onKeyboardAnswer((answer) => this.onAnswer(answer.seq, answer.error))
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): KeyboardState => this.state

  /** The current edit context (for tests and diagnostics). */
  get context(): number {
    return this.ctx
  }

  get pendingCount(): number {
    return this.pending.size
  }

  dispose(): void {
    this.stopAnswers()
    this.timers.clearTimeout(this.noticeTimer)
    this.timers.clearTimeout(this.answerTimer)
  }

  /** The panel's field appeared (or changed): it starts as an empty line. */
  attach(field: ComposeField | null): void {
    this.field = field
    if (field) this.restartLine()
  }

  /** beforeinput: true when the panel must cancel it (paste, drop, undo gestures). */
  shouldBlock(inputType: string): boolean {
    if (!BLOCKED.has(inputType)) return false
    if (inputType.startsWith('insertFrom') || inputType === 'insertFromYank') this.show({ kind: 'paste' })
    return true
  }

  /** input (outside composition) and compositionend: reconcile the line with what the PC has. */
  input(inputType: string): void {
    this.reconcile(inputType)
    this.updateEmpty()
  }

  /** input during a composition (an input method's marked text): nothing is sent until it ends. */
  composing(): void {
    this.updateEmpty()
  }

  private reconcile(inputType: string): void {
    const field = this.field
    if (!field) return
    if (!this.port.keyboardEnabled) {
      this.restartLine()
      return
    }
    if (this.chordPending(inputType) && this.typeChord(field, inputType)) return

    const step = this.composer.input(field.value, field.selectionStart, inputType)
    if (step.field) this.write(step.field.value, step.field.caret)
    if (step.backspace) {
      // Backspace past the start of the line: a key on the PC, which ends the context there too.
      this.track(this.port.pressKey('Backspace'))
      this.ctx += 1
      return
    }
    if (step.edit) {
      const seqs = this.port.typeText(step.edit.text, step.edit.back, this.ctx)
      if (seqs === null) {
        this.restartLine()
        return
      }
      for (const seq of seqs) this.track(seq)
      // Shift armed alone types text as it is (iOS has its own Shift), but that text was its next key: it ends.
      this.latches.consume()
    }
    if (step.lineBreak) this.restartLine()
  }

  /** selectionchange: keep the caret after the sentinel, so typing never lands before it. */
  selectionChange(): void {
    const field = this.field
    if (!field || !field.value.startsWith(SENTINEL) || field.selectionStart !== 0) return
    field.setSelectionRange(1, Math.max(1, field.selectionEnd ?? 1))
  }

  /** A strip key pressed (down), auto-repeated while held (repeat), or let go (up). */
  stripKey(key: KeyName, phase: 'down' | 'repeat' | 'up'): void {
    if (phase === 'up') {
      if (this.stripMods !== null) this.latches.consume()
      this.stripMods = null
      return
    }
    if (phase === 'down') this.stripMods = this.latches.active
    const seq = this.port.pressKey(key, this.stripMods ?? [])
    if (seq === null) return
    this.track(seq)
    this.restartLine()
  }

  /**
   * A shortcut from the catalog: its own chords, never combined with armed modifiers. It ends them, so a
   * modifier armed before is never left waiting to surprise the next key.
   */
  runAction(action: ActionDefinition, app?: AppId): void {
    this.latches.consume()
    const seq = this.port.runAction(action, app)
    if (seq === null) return
    this.track(seq, app)
    this.restartLine()
  }

  /** A tap on a modifier in the palette: releases it if it is held on the PC, otherwise arms or disarms it for the next key. */
  tapModifier(modifier: Modifier): void {
    if (this.held.includes(modifier)) {
      this.setHeld(modifier, false)
      return
    }
    this.latches.toggle(modifier)
  }

  /** The palette closed: nothing stays armed for a key the user can no longer see coming. */
  disarm(): void {
    this.latches.clear()
  }

  /**
   * Holds a modifier down on the PC until it is tapped (input.key_hold). No button offers it since the
   * palette replaced the key strip; kept for the protocol and its release guarantees.
   */
  pressAndHoldModifier(modifier: Modifier): void {
    if (this.held.includes(modifier)) return
    this.setHeld(modifier, true)
  }

  /** Releases every modifier held on the PC (leaving keyboard mode). */
  releaseHeld(): void {
    for (const modifier of [...this.held]) this.setHeld(modifier, false)
  }

  /** A click or drag on the touchpad: the PC's caret may have moved, so the line starts over. */
  padClick(): void {
    this.restartLine()
  }

  /** The field lost the focus (the keyboard closed): the line starts over. */
  blurred(): void {
    this.restartLine()
  }

  /** The PC released everything (input.release_all, e.g. the page lost the focus): nothing is held now. */
  released(): void {
    if (this.held.length > 0) {
      this.held = []
      this.publish()
    }
    this.restartLine()
  }

  /** Leaving keyboard mode: nothing stays latched or held. */
  close(): void {
    this.releaseHeld()
    this.latches.clear()
    this.restartLine()
  }

  /** The connection changed: without the keyboard, nothing is pending, held or latched. */
  connectionChanged(): void {
    if (this.port.keyboardEnabled) return
    this.pending.clear()
    this.timers.clearTimeout(this.answerTimer)
    this.answerTimer = null
    if (this.held.length > 0) {
      this.held = [] // The PC released them when the session ended.
      this.publish()
    }
    this.latches.clear()
    this.restartLine()
  }

  /** Starts a new context with an empty line. */
  restartLine(): void {
    this.ctx += 1
    this.composer.reset()
    this.write(SENTINEL, 1)
  }

  /** Ctrl, Alt or Win active (latched or held) turns the next character into a shortcut; Shift does for Return and Backspace. */
  private chordPending(inputType: string): boolean {
    const active = new Set<Modifier>([...this.latches.active, ...this.held])
    if (active.has('ctrl') || active.has('alt') || active.has('win')) return true
    return active.has('shift') && (inputType === 'insertLineBreak' || /^delete\w*Backward$/.test(inputType))
  }

  /** Sends the change as a chord instead of text, puts the line back as it was, and starts over. */
  private typeChord(field: ComposeField, inputType: string): boolean {
    const before = SENTINEL + this.composer.sent
    const after = field.value.split(SENTINEL).join('')
    let key: KeyName | null = null
    let shift = false
    if (inputType === 'insertLineBreak') key = 'Enter'
    else if (/^delete\w*Backward$/.test(inputType)) key = 'Backspace'
    else if (after.startsWith(this.composer.sent)) {
      const added = graphemes(after.slice(this.composer.sent.length))
      const mapped = added.length === 1 ? keyForCharacter(added[0]!) : null
      if (mapped) {
        key = mapped.key
        shift = mapped.shift
      }
    }

    this.write(before, before.length) // The character never becomes text.
    if (key === null) {
      this.show({ kind: 'no-key' })
      this.latches.consume()
      return true
    }
    const mods = orderModifiers([...this.latches.active, ...(shift ? (['shift'] as Modifier[]) : [])].filter((m) => !this.held.includes(m)))
    const seq = this.port.pressKey(key, mods)
    this.latches.consume()
    if (seq !== null) this.track(seq)
    this.restartLine()
    return true
  }

  private setHeld(modifier: Modifier, down: boolean): void {
    const seq = this.port.holdModifier(modifier, down ? 'down' : 'up')
    if (seq === null) return
    this.track(seq)
    this.held = down ? orderModifiers([...this.held, modifier]) : this.held.filter((m) => m !== modifier)
    if (down) this.latches.unlatch(modifier)
    this.restartLine()
    this.publish()
  }

  private track(seq: number | null, app?: AppId): void {
    if (seq === null) return
    this.pending.set(seq, app === undefined ? { ctx: this.ctx, at: this.timers.now() } : { ctx: this.ctx, at: this.timers.now(), app })
    if (this.pending.size > MAX_PENDING) {
      this.giveUp()
      return
    }
    if (this.answerTimer === null) this.answerTimer = this.timers.setTimeout(() => this.checkAnswers(), ANSWER_TIMEOUT_MS)
  }

  private onAnswer(seq: number, error: string | null): void {
    const entry = this.pending.get(seq)
    if (!entry) return
    this.pending.delete(seq)
    if (error === null) return
    this.show(entry.app === undefined ? { kind: 'refused', code: error } : { kind: 'refused', code: error, app: entry.app })
    // Only a refusal in the current context restarts the line: an older one restarted it already,
    // and restarting again would throw away what was typed since.
    if (entry.ctx === this.ctx) this.restartLine()
  }

  private checkAnswers(): void {
    this.answerTimer = null
    const now = this.timers.now()
    let oldest = Number.POSITIVE_INFINITY
    for (const entry of this.pending.values()) oldest = Math.min(oldest, entry.at)
    if (oldest === Number.POSITIVE_INFINITY) return
    if (now - oldest >= ANSWER_TIMEOUT_MS) {
      this.giveUp()
      return
    }
    this.answerTimer = this.timers.setTimeout(() => this.checkAnswers(), ANSWER_TIMEOUT_MS - (now - oldest))
  }

  /** No trust in the line anymore: forget what is pending and start over. */
  private giveUp(): void {
    this.pending.clear()
    this.timers.clearTimeout(this.answerTimer)
    this.answerTimer = null
    this.show({ kind: 'unconfirmed' })
    this.restartLine()
  }

  private show(notice: KeyboardNotice): void {
    this.timers.clearTimeout(this.noticeTimer)
    this.notice = { notice, id: (this.notice?.id ?? 0) + 1 }
    this.noticeTimer = this.timers.setTimeout(() => {
      this.notice = null
      this.publish()
    }, NOTICE_MS)
    this.publish()
  }

  private write(value: string, caret: number): void {
    const field = this.field
    if (!field) return
    if (field.value !== value) field.value = value
    try {
      field.setSelectionRange(caret, caret)
    } catch {
      // A field that isn't rendered yet has no selection.
    }
    this.updateEmpty()
  }

  /** Publishes only when the line turns empty or stops being empty, not on every keystroke. */
  private updateEmpty(): void {
    const empty = this.field === null || this.field.value.split(SENTINEL).join('') === ''
    if (empty === this.empty) return
    this.empty = empty
    this.publish()
  }

  private publish(): void {
    this.state = { latches: this.latches.getSnapshot(), held: this.held, notice: this.notice, empty: this.empty }
    for (const listener of this.listeners) listener()
  }
}

