import { describe, expect, it } from 'vitest'
import { MAX_TRANSFER_TEXT_BYTES } from '../protocol'
import { utf8Length } from '../transfer'
import { BLUR_ATTRIBUTION_MS, analyze, diff, findings } from './analysis'
import {
  DEFAULT_FIELD,
  LAB_KIND,
  LabLog,
  MAX_EVENTS,
  MAX_EVENT_BYTES,
  MAX_VALUE,
  buildRecording,
  clip,
  describe as describeEvent,
  describeElement,
  fieldEntry,
  inputEntry,
  keyEntry,
  viewportEntry,
  type FieldState,
  type LabEvent,
  type LabFieldConfig,
} from './recording'
import { SCENARIOS, scenarioById, scenarioField } from './scenarios'

const state = (value: string, caret = value.length): FieldState => ({ value, selectionStart: caret, selectionEnd: caret })

/** Builds a recording's events from compact steps, with increasing times. */
function events(steps: Array<Partial<LabEvent> & { type: string }>): LabEvent[] {
  return steps.map((step, i) => ({ t: step.t ?? i * 10, focused: true, ...step }) as LabEvent)
}

const input = (inputType: string, data: string | null, value: string): Partial<LabEvent> & { type: string } => ({ type: 'input', inputType, data, value })
const before = (inputType: string, data: string | null, value: string, extra: Partial<LabEvent> = {}) => ({
  type: 'beforeinput',
  inputType,
  data,
  value,
  ...extra,
})

describe('lab recording entries', () => {
  it('records keys, input and field state without anything beyond the field', () => {
    const key = keyEntry({
      type: 'keydown',
      key: 'Unidentified',
      code: '',
      keyCode: 229,
      location: 0,
      repeat: false,
      isComposing: false,
      shiftKey: true,
      ctrlKey: false,
      altKey: false,
      metaKey: false,
    })
    expect(key).toEqual({ type: 'keydown', key: 'Unidentified', code: '', keyCode: 229, location: 0, repeat: false, isComposing: false, mods: 's' })

    const entry = inputEntry(
      { type: 'beforeinput', inputType: 'insertReplacementText', data: null, isComposing: false, cancelable: true, targetRanges: 1, transfer: 'the' },
      state('teh '),
    )
    expect(entry).toEqual({
      type: 'beforeinput',
      inputType: 'insertReplacementText',
      data: null,
      isComposing: false,
      value: 'teh ',
      selStart: 4,
      selEnd: 4,
      cancelable: true,
      ranges: 1,
      transfer: 'the',
    })
    expect(inputEntry({ type: 'input', inputType: 'insertText', data: 'a', isComposing: false }, state('a'))).not.toHaveProperty('cancelable')
    expect(inputEntry({ type: 'beforeinput', inputType: 'insertFromPaste', data: null, isComposing: false, prevented: true }, state(''))).toMatchObject({
      prevented: true,
    })
  })

  it('clips long values and data', () => {
    expect(clip('x'.repeat(MAX_VALUE + 50))).toHaveLength(MAX_VALUE)
    expect(fieldEntry('start', state('y'.repeat(1000))).value).toHaveLength(MAX_VALUE)
  })

  it('describes elements by tag and class only', () => {
    expect(describeElement(null)).toBeNull()
    expect(describeElement({ tagName: 'BUTTON', className: 'lab-key extra' })).toBe('button.lab-key')
    expect(describeElement({ tagName: 'DIV', className: '' })).toBe('div')
    expect(describeElement({ tagName: 'svg', className: { baseVal: 'x' } })).toBe('svg')
  })

  it('rounds viewport sizes', () => {
    expect(viewportEntry({ width: 390.04, height: 400.26, offsetTop: 12.34, pageTop: 0, scale: 1 }, 844, 3.21)).toEqual({
      type: 'viewport',
      width: 390,
      height: 400.3,
      offsetTop: 12.3,
      pageTop: 0,
      scale: 1,
      innerHeight: 844,
      scrollY: 3.2,
    })
  })

  it('keeps at most MAX_EVENTS entries and counts the rest', () => {
    let now = 0
    const log = new LabLog(() => (now += 1))
    for (let i = 0; i < MAX_EVENTS + 5; i++) log.add({ type: 'keydown', key: 'a' }, true)
    expect(log.events).toHaveLength(MAX_EVENTS)
    expect(log.dropped).toBe(5)
    expect(log.events[0]!.t).toBe(1)
  })

  it('stays within its byte budget, so a saved recording fits one transfer', () => {
    const log = new LabLog(() => 0)
    const value = 'שלום עולם 👋 '.repeat(30).slice(0, MAX_VALUE)
    while (log.dropped === 0) log.add(inputEntry({ type: 'input', inputType: 'insertText', data: 'x', isComposing: false }, state(value)), true)
    const saved = buildRecording(log, {
      scenario: 'hebrew',
      recordedAt: new Date(0),
      durationMs: 1234.5,
      device: { userAgent: 'test', width: 390, height: 844, dpr: 3, standalone: false, secure: true },
      field: DEFAULT_FIELD,
      observations: { keyboardClosed: false, unexpectedText: true },
      final: state(value),
    })
    const json = JSON.stringify(saved)
    expect(utf8Length(JSON.stringify(log.events))).toBeLessThanOrEqual(MAX_EVENT_BYTES + log.events.length)
    expect(utf8Length(json)).toBeLessThan(MAX_TRANSFER_TEXT_BYTES)
    expect(saved).toMatchObject({ kind: LAB_KIND, version: 1, scenario: 'hebrew', durationMs: 1235, recordedAt: '1970-01-01T00:00:00.000Z' })
    expect(saved.field).toMatchObject({ ...DEFAULT_FIELD, enterkeyhint: 'enter', dir: 'auto', autocomplete: 'off' })
  })

  it('summarizes an entry on one line', () => {
    expect(describeEvent({ t: 12.4, type: 'beforeinput', focused: true, inputType: 'historyUndo', data: null, prevented: true })).toBe(
      '12ms beforeinput inputType="historyUndo" (cancelled)',
    )
    expect(describeEvent({ t: 3, type: 'pad', focused: false, phase: 'down' })).toBe('3ms pad phase="down" (unfocused)')
  })
})

describe('lab analysis', () => {
  it('finds the changed region between two values', () => {
    expect(diff('teh ', 'the ')).toEqual({ start: 1, removed: 'eh', inserted: 'he' })
    expect(diff('abc', 'abcd')).toEqual({ start: 3, removed: '', inserted: 'd' })
    expect(diff('abc', 'ab')).toEqual({ start: 2, removed: 'c', inserted: '' })
    expect(diff('aaa', 'aa')).toEqual({ start: 2, removed: 'a', inserted: '' })
    expect(diff('same', 'same')).toEqual({ start: 4, removed: '', inserted: '' })
  })

  it('follows plain typing at the end of the text', () => {
    const result = analyze({
      events: events([
        { type: 'start', value: '', selStart: 0, selEnd: 0 },
        { type: 'keydown', key: 'h' },
        before('insertText', 'h', ''),
        input('insertText', 'h', 'h'),
        before('insertText', 'i', 'h'),
        input('insertText', 'i', 'hi'),
      ]),
      final: state('hi'),
    })
    expect(result.edits.map((e) => [e.removed, e.inserted, e.atEnd])).toEqual([
      ['', 'h', true],
      ['', 'i', true],
    ])
    expect(result.missedChanges).toBe(0)
    expect(result.inputTypes).toEqual({ insertText: 2 })
    expect(findings(result)).toContain('Every change came with an input event.')
  })

  it('reports an autocorrect replacement as one change, and changes that skipped the input event', () => {
    const result = analyze({
      events: events([
        { type: 'start', value: '', selStart: 0, selEnd: 0 },
        input('insertText', 'teh', 'teh'),
        before('insertReplacementText', null, 'teh', { transfer: 'the' }),
        input('insertReplacementText', null, 'the'),
        // Safari changed the field without an input event before this beforeinput:
        before('insertText', ' ', 'the!'),
        input('insertText', ' ', 'the! '),
      ]),
      final: state('the! '),
    })
    expect(result.replacements).toBe(1)
    expect(result.edits[1]).toMatchObject({ inputType: 'insertReplacementText', at: 1, removed: 'eh', inserted: 'he' })
    expect(result.missedChanges).toBe(1)
    expect(findings(result)).toContain('1 change(s) came WITHOUT an input event.')
  })

  it('counts a final value the events never explained', () => {
    const result = analyze({ events: events([{ type: 'start', value: '', selStart: 0, selEnd: 0 }, input('insertText', 'a', 'a')]), final: state('ab') })
    expect(result.missedChanges).toBe(1)
  })

  it('detects Backspace on an empty field, with or without a sentinel', () => {
    const plain = analyze({
      events: events([{ type: 'start', value: '', selStart: 0, selEnd: 0 }, { type: 'keydown', key: 'Backspace' }, before('deleteContentBackward', null, '')]),
      final: state(''),
    })
    expect(plain.emptyBackspace).toEqual({ beforeinput: 1, keydown: 1 })
    expect(plain.backspaceKeydowns).toBe(1)

    const sentinel = '​'
    const kept = analyze({
      field: { sentinel: 'zwsp' },
      events: events([
        { type: 'start', value: sentinel, selStart: 1, selEnd: 1 },
        input('insertText', 'a', `${sentinel}a`),
        input('deleteContentBackward', null, sentinel),
        { type: 'keydown', key: 'Backspace' },
        before('deleteContentBackward', null, sentinel),
        input('deleteContentBackward', null, ''),
        { type: 'restore', value: sentinel, selStart: 1, selEnd: 1 },
      ]),
      final: state(sentinel),
    })
    expect(kept.emptyBackspace).toEqual({ beforeinput: 1, keydown: 1 })
    expect(kept.sentinelRestores).toBe(1)
    expect(kept.missedChanges).toBe(0)
    expect(kept.deletions).toBe(2)

    // A long hold switches iOS to deleting by word; on the sentinel it still counts as Backspace.
    const held = analyze({
      field: { sentinel: 'zwsp' },
      events: events([
        { type: 'start', value: sentinel, selStart: 1, selEnd: 1 },
        before('deleteWordBackward', null, sentinel),
        input('deleteWordBackward', null, ''),
        { type: 'restore', value: sentinel, selStart: 1, selEnd: 1 },
      ]),
      final: state(sentinel),
    })
    expect(held.emptyBackspace.beforeinput).toBe(1)
  })

  it('attributes a blur to the pad or a strip button only when it follows one closely', () => {
    const result = analyze({
      events: events([
        { type: 'start', value: '', selStart: 0, selEnd: 0, t: 0 },
        { type: 'pad', phase: 'down', t: 100 },
        { type: 'blur', related: null, t: 150 },
        { type: 'strip', name: 'escape', t: 2000 },
        { type: 'blur', related: 'button.lab-key', t: 2100 },
        { type: 'pad', phase: 'down', t: 4000 },
        { type: 'blur', related: null, t: 4000 + BLUR_ATTRIBUTION_MS + 1 },
        { type: 'window-blur', t: 9000 },
      ]),
      final: state(''),
    })
    expect(result.pad).toEqual({ touches: 2, blurs: 1 })
    expect(result.strip).toEqual({ taps: 1, blurs: 1 })
    expect(result.otherBlurs).toBe(1)
    expect(result.windowBlurs).toBe(1)
  })

  it('counts undo gestures, blocked pastes, compositions, caret moves and viewport heights', () => {
    const result = analyze({
      events: events([
        { type: 'start', value: 'ab', selStart: 2, selEnd: 2 },
        before('historyUndo', null, 'ab', { cancelable: true, prevented: true }),
        before('insertFromPaste', null, 'ab', { prevented: true }),
        { type: 'paste', prevented: true },
        { type: 'compositionstart', data: '' },
        { type: 'compositionend', data: 'に' },
        { type: 'selectionchange', selStart: 1, selEnd: 1 },
        { type: 'selectionchange', selStart: 1, selEnd: 1 },
        { type: 'select', selStart: 0, selEnd: 2 },
        { type: 'viewport', height: 844 },
        { type: 'viewport', height: 480.5 },
        { type: 'viewport', height: 844 },
      ]),
      final: state('ab'),
    })
    expect(result.undo).toEqual({ seen: 1, cancelable: 1, prevented: 1 })
    expect(result.blockedPastes).toBe(2)
    expect(result.compositions).toBe(1)
    expect(result.selectionMoves).toBe(2)
    expect(result.viewportHeights).toEqual([480.5, 844])
    expect(findings(result)).toContain('Visible heights seen: 480.5, 844 px.')
  })

  it('treats the lab’s own reset as a new baseline, not a missed change', () => {
    const result = analyze({
      events: events([
        { type: 'start', value: '', selStart: 0, selEnd: 0 },
        input('insertText', 'abc', 'abc'),
        { type: 'reset', value: '', selStart: 0, selEnd: 0 },
        before('insertText', 'd', ''),
        input('insertText', 'd', 'd'),
      ]),
      final: state('d'),
    })
    expect(result.missedChanges).toBe(0)
    expect(result.edits.at(-1)).toMatchObject({ removed: '', inserted: 'd', atEnd: true })
  })
})

describe('lab scenarios', () => {
  it('have unique ids that are safe as PC file names', () => {
    const ids = SCENARIOS.map((s) => s.id)
    expect(new Set(ids).size).toBe(ids.length)
    for (const id of ids) expect(id).toMatch(/^[a-z0-9-]{1,32}$/)
  })

  it('give every scenario a question and steps that end by stopping', () => {
    for (const s of SCENARIOS) {
      expect(s.question.length, s.id).toBeGreaterThan(10)
      expect(s.steps.length, s.id).toBeGreaterThanOrEqual(2)
      expect(s.steps.join(' '), s.id).toMatch(/Stop/)
    }
  })

  it('list the core scenarios first and apply their field setup', () => {
    const firstOptional = SCENARIOS.findIndex((s) => s.optional)
    expect(SCENARIOS.slice(firstOptional).every((s) => s.optional)).toBe(true)
    expect(scenarioField(scenarioById('delete-sentinel')!)).toEqual<LabFieldConfig>({ ...DEFAULT_FIELD, sentinel: 'zwsp' })
    expect(scenarioField(scenarioById('autocorrect-off')!)).toMatchObject({ autocorrect: false, spellcheck: false })
    expect(scenarioField(scenarioById('return-input')!).element).toBe('input')
    expect(scenarioField(scenarioById('english')!)).toEqual(DEFAULT_FIELD)
  })

  it('cover every behavior S2 must answer', () => {
    const ids = new Set(SCENARIOS.map((s) => s.id))
    for (const id of [
      'english',
      'hebrew',
      'autocorrect',
      'predictions',
      'replace',
      'delete',
      'delete-sentinel',
      'emoji',
      'swipe',
      'dictation',
      'composition',
      'cursor',
      'touchpad',
      'keyboard',
      'strip',
    ]) {
      expect(ids.has(id), id).toBe(true)
    }
  })
})
