// The curated S2 fixtures (scripts/s2-fixtures.mjs, docs/s2-results.md): what Safari on the owner's
// iPhone delivered, as regression data. These tests pin the behaviors the approved capture design
// relies on, check that the file stays sanitized, and run the lab's analysis over the real streams.

import { describe, expect, it } from 'vitest'
import raw from './fixtures/s2-ios27.json?raw'
import { analyze } from './analysis'
import type { LabEvent } from './recording'

type Sel = [number | null, number | null]

interface FixtureEvent {
  type: string
  unfocused?: boolean
  value?: string
  sel?: Sel
  inputType?: string
  data?: string | null
  key?: string
  code?: string
  mods?: string
  repeat?: boolean
  composing?: boolean
  prevented?: boolean
  width?: number
  height?: number
  offsetTop?: number
  phase?: string
  name?: string
  state?: string
}

interface FixtureScenario {
  id: string
  field: { element: string; autocorrect: boolean; autocapitalize: boolean; spellcheck: boolean; sentinel: 'none' | 'zwsp' | 'space' }
  final: { value: string; sel: Sel }
  events: FixtureEvent[]
}

interface Fixtures {
  kind: string
  version: number
  source: string
  notes: string[]
  scenarios: FixtureScenario[]
}

const fixtures = JSON.parse(raw) as Fixtures
const ZWSP = String.fromCharCode(0x200b)
const CLOSED_HEIGHT = 695

function scenario(id: string): FixtureScenario {
  const found = fixtures.scenarios.find((s) => s.id === id)
  if (!found) throw new Error(`no fixture scenario ${id}`)
  return found
}

/** Each input event with the field's value just before it (the fixtures keep the order, so it can be rebuilt). */
function changes(s: FixtureScenario): { before: string; input: FixtureEvent; index: number }[] {
  const out: { before: string; input: FixtureEvent; index: number }[] = []
  let value = ''
  s.events.forEach((e, index) => {
    if (e.type === 'start' || e.type === 'reset' || e.type === 'restore') value = e.value ?? ''
    if (e.type === 'input') {
      out.push({ before: value, input: e, index })
      value = e.value ?? ''
    }
  })
  return out
}

/** The fixture in the lab's own event format, for analyze(). Times aren't kept, so each event gets its index. */
function asLabEvents(s: FixtureScenario): LabEvent[] {
  let value = ''
  return s.events.map((e, i) => {
    const { unfocused, sel, ...rest } = e
    const event = { t: i, focused: !unfocused, ...rest, ...(sel ? { selStart: sel[0], selEnd: sel[1] } : {}) } as LabEvent
    // The fixtures leave out the value at beforeinput: it is the value the previous event left.
    if (e.type === 'beforeinput') event.value = value
    if (e.value !== undefined) value = e.value
    return event
  })
}

describe('S2 fixtures (owner’s iPhone, iOS 27)', () => {
  it('are sanitized: no timestamps, device data or identifiers', () => {
    expect(fixtures.kind).toBe('companion-s2-fixtures')
    expect(fixtures.version).toBe(1)
    expect(Object.keys(fixtures)).toEqual(['kind', 'version', 'source', 'notes', 'scenarios'])
    const allowed = new Set([
      'type', 'unfocused', 'value', 'sel', 'inputType', 'data', 'key', 'code', 'mods', 'repeat', 'composing', 'prevented', 'width', 'height', 'offsetTop', 'phase', 'name', 'state',
    ])
    for (const s of fixtures.scenarios) {
      expect(Object.keys(s)).toEqual(['id', 'field', 'final', 'events'])
      expect(Object.keys(s.field).sort()).toEqual(['autocapitalize', 'autocorrect', 'element', 'sentinel', 'spellcheck'])
      for (const e of s.events) for (const key of Object.keys(e)) expect(allowed.has(key), `${s.id}: ${key}`).toBe(true)
    }
    for (const forbidden of ['userAgent', 'recordedAt', 'durationMs', '"t":', 'Mozilla', 'iPhone OS', 'dpr', 'standalone', 'related']) expect(raw).not.toContain(forbidden)
    expect(raw).not.toMatch(/\d{4}-\d{2}-\d{2}T\d{2}/)
    expect(raw).not.toMatch(/[A-Za-z]:\\|\/Users\//)
  })

  it('cover the core scenarios except dictation, which the owner skipped', () => {
    expect(fixtures.scenarios.map((s) => s.id)).toEqual([
      'english', 'autocorrect', 'autocorrect-off', 'predictions', 'predictions-2', 'replace', 'delete', 'delete-sentinel', 'hebrew', 'mixed', 'emoji', 'swipe', 'cursor', 'return', 'touchpad', 'strip', 'keyboard',
    ])
  })

  it('every change came with an input event, and every input event changed the field', () => {
    for (const s of fixtures.scenarios) {
      const list = changes(s)
      for (const { before, input } of list) expect(input.value, `${s.id}: ${input.inputType}`).not.toBe(before)
      const last = list.at(-1)?.input.value ?? s.events.find((e) => e.type === 'start')?.value
      const afterReset = s.events.findLast((e) => e.type === 'reset' || e.type === 'restore' || e.type === 'input')
      expect(afterReset?.value ?? last, s.id).toBe(s.final.value)
    }
  })

  it('show no composition at all (English, Hebrew, emoji, swipe, predictions)', () => {
    for (const s of fixtures.scenarios) {
      expect(s.events.some((e) => e.type.startsWith('composition') || e.composing), s.id).toBe(false)
    }
  })

  it('Backspace on an empty field produces no event, but a zero-width sentinel catches every one', () => {
    const plain = scenario('delete')
    const emptied = changes(plain).find((c) => c.input.value === '')!
    const after = plain.events.slice(emptied.index + 1)
    expect(after.filter((e) => e.type === 'keydown' || e.type === 'beforeinput' || e.type === 'input')).toEqual([])

    const guarded = scenario('delete-sentinel')
    expect(guarded.field.sentinel).toBe('zwsp')
    const sentinelDeletes = changes(guarded).filter((c) => c.before === ZWSP && c.input.value === '')
    const restores = guarded.events.filter((e) => e.type === 'restore')
    expect(sentinelDeletes.length).toBe(24)
    expect(restores.length).toBe(sentinelDeletes.length)
    for (const c of sentinelDeletes) expect(guarded.events[c.index + 1]?.type).toBe('restore')
    // Held long enough, iOS deletes by word: on the sentinel, that is still one event per deletion.
    expect(sentinelDeletes.some((c) => c.input.inputType === 'deleteWordBackward')).toBe(true)
    expect(guarded.final.value).toBe(`${ZWSP}Again`)
  })

  it('corrections and predictions replace exactly the word the selection covers', () => {
    let replacements = 0
    for (const s of fixtures.scenarios) {
      let value = ''
      s.events.forEach((e, i) => {
        if (e.value !== undefined && e.type !== 'beforeinput') value = e.value
        if (e.type !== 'beforeinput' || e.inputType !== 'insertReplacementText') return
        const [start, end] = e.sel as [number, number]
        const next = s.events.slice(i + 1).find((n) => n.type === 'input')!
        expect(next.inputType).toBe('insertReplacementText')
        expect(value.slice(0, start) + e.data + value.slice(end), s.id).toBe(next.value)
        replacements += 1
      })
    }
    expect(replacements).toBe(7)
  })

  it('key events are optional: swipe, predictions and automatic spaces come without one', () => {
    expect(scenario('swipe').events.some((e) => e.type === 'keydown')).toBe(false)
    expect(changes(scenario('swipe')).map((c) => c.input.data)).toEqual(['Hello', ' world'])
    for (const id of ['predictions', 'predictions-2']) {
      const s = scenario(id)
      s.events.forEach((e, i) => {
        if (e.type !== 'beforeinput' || e.inputType !== 'insertReplacementText') return
        const previous = s.events.slice(0, i).findLast((p) => p.type === 'keydown' || p.type === 'input')
        expect(previous?.type, `${id}: a tapped prediction has no key event`).toBe('input')
      })
    }
    // Hebrew letters have a key but no physical code; the shift flag reflects iOS auto-shift.
    expect(scenario('hebrew').events.find((e) => e.type === 'keydown' && e.key === 'ש')?.code).toBe('Unidentified')
    expect(scenario('replace').events.find((e) => e.type === 'keydown' && e.key === 'Backspace' && e.mods === 's')).toBeDefined()
  })

  it('one Backspace removes a whole emoji, flag or skin-tone sequence', () => {
    const deletes = changes(scenario('emoji')).filter((c) => c.input.inputType === 'deleteContentBackward')
    expect(deletes.map((c) => [...c.before].length - [...(c.input.value ?? '')].length)).toEqual([2, 2])
    expect(deletes.map((c) => c.before.length - (c.input.value ?? '').length)).toEqual([4, 4])
  })

  it('the keyboard covers the page: the visible height shrinks and Safari scrolls the page', () => {
    for (const s of fixtures.scenarios) {
      const focus = s.events.findIndex((e) => e.type === 'focus')
      if (focus < 0) continue
      const after = s.events.slice(focus).filter((e) => e.type === 'viewport')
      expect(after.some((e) => (e.height ?? CLOSED_HEIGHT) < CLOSED_HEIGHT), s.id).toBe(true)
      expect(after.some((e) => (e.offsetTop ?? 0) > 0), s.id).toBe(true)
    }
    // Closed, open (two keyboard heights), emoji keyboard, landscape; 413 was a transitional value.
    const heights = new Set(fixtures.scenarios.flatMap((s) => s.events.filter((e) => e.type === 'viewport').map((e) => e.height)))
    expect([...heights]).toEqual(expect.arrayContaining([69, 305, 312, 365, 392, 695]))
  })

  it('touching the pad in the lab layout happened only with the keyboard closed (scenario 15 was not testable)', () => {
    const s = scenario('touchpad')
    const pads = s.events.filter((e) => e.type === 'pad')
    expect(pads.length).toBeGreaterThan(0)
    expect(pads.every((e) => e.unfocused)).toBe(true)
  })

  it('the lab analysis reads the real recordings consistently', () => {
    for (const s of fixtures.scenarios) {
      const result = analyze({ events: asLabEvents(s), final: { value: s.final.value, selectionStart: s.final.sel[0], selectionEnd: s.final.sel[1] }, field: s.field })
      expect(result.missedChanges, s.id).toBe(0)
      expect(result.compositions, s.id).toBe(0)
    }
    const plain = analyze({ events: asLabEvents(scenario('delete')), final: { value: '', selectionStart: 0, selectionEnd: 0 }, field: { sentinel: 'none' } })
    expect(plain.emptyBackspace).toEqual({ beforeinput: 0, keydown: 0 })
    const guarded = scenario('delete-sentinel')
    const sentinel = analyze({ events: asLabEvents(guarded), final: { value: guarded.final.value, selectionStart: 6, selectionEnd: 6 }, field: { sentinel: 'zwsp' } })
    expect(sentinel.sentinelRestores).toBe(24)
    expect(sentinel.emptyBackspace.beforeinput).toBe(24)
  })
})
