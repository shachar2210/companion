// S2 keyboard lab: the DOM side of a recording. Listeners exist only while recording and are all
// removed on stop. It reads the lab's own test field (value, caret, events), focus changes, the
// visible viewport and touches on the touchpad (phase only, never coordinates). It sends nothing:
// the panel saves a recording only when the user taps Save on PC.

import {
  LabLog,
  SENTINEL_TEXT,
  compositionEntry,
  describeElement,
  fieldEntry,
  focusEntry,
  inputEntry,
  keyEntry,
  padEntry,
  selectionEntry,
  stripEntry,
  viewportEntry,
  type FieldState,
  type LabEntry,
  type LabFieldConfig,
} from './recording'

export type LabField = HTMLInputElement | HTMLTextAreaElement

/** Input types the lab cancels, so text from outside the keyboard (the iPhone clipboard) never enters a recording. */
const BLOCKED_INSERTS = new Set(['insertFromPaste', 'insertFromPasteAsQuotation', 'insertFromDrop', 'insertFromYank'])

export class LabRecorder {
  readonly log: LabLog
  /** Wall-clock start, for the saved recording. */
  readonly startedAt = new Date()
  private readonly field: LabField
  private readonly config: LabFieldConfig
  private readonly onRecord: () => void
  private readonly detachers: (() => void)[] = []
  private lastViewport = ''
  private lastSelection = ''
  private stopped = false
  /** Fingers on the touchpad, so one-finger and two-finger touches can be told apart (never where). */
  private readonly padPointers = new Set<number>()

  constructor(field: LabField, config: LabFieldConfig, onRecord: () => void, now: () => number = () => performance.now()) {
    this.field = field
    this.config = config
    this.onRecord = onRecord
    this.log = new LabLog(now)
  }

  private get sentinel(): string {
    return SENTINEL_TEXT[this.config.sentinel]
  }

  start(): void {
    const field = this.field
    this.setValue(this.sentinel)
    this.record(fieldEntry('start', this.state()))
    this.recordViewport()

    this.listen(field, 'keydown', (e) => this.record(keyEntry(e as KeyboardEvent)))
    this.listen(field, 'keyup', (e) => this.record(keyEntry(e as KeyboardEvent)))
    this.listen(field, 'beforeinput', (e) => this.onBeforeInput(e as InputEvent))
    this.listen(field, 'input', (e) => this.onInput(e as InputEvent))
    for (const type of ['compositionstart', 'compositionupdate', 'compositionend']) {
      this.listen(field, type, (e) => this.record(compositionEntry(type, (e as CompositionEvent).data ?? null)))
    }
    this.listen(field, 'focus', (e) => this.record(focusEntry('focus', describeElement((e as FocusEvent).relatedTarget as Element | null))))
    this.listen(field, 'blur', (e) => this.record(focusEntry('blur', describeElement((e as FocusEvent).relatedTarget as Element | null))))
    this.listen(field, 'select', () => this.recordSelection('select', true))
    this.listen(field, 'paste', (e) => this.block(e, 'paste'))
    this.listen(field, 'drop', (e) => this.block(e, 'drop'))
    this.listen(document, 'selectionchange', () => {
      if (document.activeElement === field) this.recordSelection('selectionchange', false)
    })
    // Capture phase, so touches are seen before the touchpad handles them; nothing is cancelled here.
    this.listen(document, 'pointerdown', (e) => this.onPointer(e, 'down'), true)
    this.listen(document, 'pointerup', (e) => this.onPointer(e, 'up'), true)
    this.listen(document, 'pointercancel', (e) => this.onPointer(e, 'cancel'), true)
    this.listen(window, 'blur', () => this.record({ type: 'window-blur' }))
    this.listen(window, 'focus', () => this.record({ type: 'window-focus' }))
    this.listen(document, 'visibilitychange', () => this.record({ type: 'visibility', state: document.visibilityState }))
    this.listen(window, 'resize', () => this.recordViewport())
    const viewport = window.visualViewport
    if (viewport) {
      this.listen(viewport, 'resize', () => this.recordViewport())
      this.listen(viewport, 'scroll', () => this.recordViewport())
    }
  }

  /** Removes every listener; returns the field's final state. */
  stop(): FieldState {
    this.stopped = true
    for (const detach of this.detachers.splice(0)) detach()
    return this.state()
  }

  /** A tap on one of the lab's test buttons (they send nothing). */
  strip(name: string): void {
    this.record(stripEntry(name))
  }

  /** An entry the page makes itself, such as the layout it applied (S2b). */
  note(entry: LabEntry): void {
    this.record(entry)
  }

  /** The lab's Reset button: empties the field (or puts the sentinel back) without moving the focus. */
  reset(): void {
    this.setValue(this.sentinel)
    this.record(fieldEntry('reset', this.state()))
  }

  private onBeforeInput(e: InputEvent): void {
    const inputType = e.inputType
    const blocked = BLOCKED_INSERTS.has(inputType) || (this.config.blockUndo && (inputType === 'historyUndo' || inputType === 'historyRedo'))
    if (blocked) e.preventDefault()
    const ranges = typeof e.getTargetRanges === 'function' ? e.getTargetRanges().length : null
    // Pasted or dropped text is never read; for other input types, Safari may put the text in dataTransfer.
    const transfer = BLOCKED_INSERTS.has(inputType) || !e.dataTransfer ? undefined : e.dataTransfer.getData('text/plain')
    this.record(
      inputEntry(
        {
          type: 'beforeinput',
          inputType,
          data: e.data,
          isComposing: e.isComposing,
          cancelable: e.cancelable,
          targetRanges: ranges,
          transfer,
          prevented: blocked,
        },
        this.state(),
      ),
    )
  }

  private onInput(e: InputEvent): void {
    this.record(
      inputEntry(
        {
          type: 'input',
          inputType: e.inputType,
          data: e.data,
          isComposing: e.isComposing,
        },
        this.state(),
      ),
    )
    if (this.sentinel !== '' && this.field.value === '' && !e.isComposing) {
      this.setValue(this.sentinel)
      this.record(fieldEntry('restore', this.state()))
    }
  }

  private onPointer(e: Event, phase: 'down' | 'up' | 'cancel'): void {
    const target = e.target
    if (!(target instanceof Element && target.closest('.touchpad'))) return
    const id = (e as PointerEvent).pointerId
    if (phase === 'down') this.padPointers.add(id)
    else this.padPointers.delete(id)
    this.record(padEntry(phase, this.padPointers.size))
  }

  private block(e: Event, type: 'paste' | 'drop'): void {
    e.preventDefault()
    this.record({ type, prevented: true })
  }

  private recordSelection(type: string, always: boolean): void {
    const state = this.state()
    const key = `${state.selectionStart}:${state.selectionEnd}:${state.value.length}`
    if (!always && key === this.lastSelection) return
    this.lastSelection = key
    this.record(selectionEntry(type, state))
  }

  private recordViewport(): void {
    const viewport = window.visualViewport ?? {
      width: window.innerWidth,
      height: window.innerHeight,
      offsetTop: 0,
      pageTop: window.scrollY,
      scale: 1,
    }
    const entry = viewportEntry(viewport, window.innerHeight, window.scrollY)
    const key = JSON.stringify(entry)
    if (key === this.lastViewport) return
    this.lastViewport = key
    this.record(entry)
  }

  private record(entry: LabEntry): void {
    if (this.stopped) return
    this.log.add(entry, document.activeElement === this.field)
    this.onRecord()
  }

  private setValue(value: string): void {
    this.field.value = value
    try {
      this.field.setSelectionRange(value.length, value.length)
    } catch {
      // Not every input type has a selection.
    }
  }

  private state(): FieldState {
    return {
      value: this.field.value,
      selectionStart: this.field.selectionStart,
      selectionEnd: this.field.selectionEnd,
    }
  }

  private listen(target: EventTarget, type: string, handler: (e: Event) => void, capture = false): void {
    target.addEventListener(type, handler, capture)
    this.detachers.push(() => target.removeEventListener(type, handler, capture))
  }
}
