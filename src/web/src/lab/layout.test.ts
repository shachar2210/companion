import { describe, expect, it } from 'vitest'
import { LAB_KIND, LAB_VERSION, MAX_VALUE, type LabEvent } from './recording'
import {
  LAYOUT_QUESTIONS,
  LAYOUT_SCENARIO,
  LAYOUT_STEPS,
  NO_LAYOUT_OBSERVATIONS,
  STRIP_KEYS,
  TYPING_HINTS,
  analyzeLayout,
  buildLayoutRecording,
  layoutFindings,
} from './layoutAnalysis'

/** Builds events with the given times (ms). */
function run(steps: Array<[number, Partial<LabEvent> & { type: string }]>): LabEvent[] {
  return steps.map(([t, step]) => ({ t, focused: false, ...step }) as LabEvent)
}

const pad = (phase: 'down' | 'up' | 'cancel', pointers: number) => ({ type: 'pad', phase, pointers })
const strip = (name: string) => ({ type: 'strip', name })
const layout = (mode: 'typing' | 'normal', padHeight?: number) => ({ type: 'layout', mode, ...(padHeight === undefined ? {} : { pad: padHeight }) })

/** A run where everything worked: the pad and the keys kept the keyboard open. */
function goodRun(): LabEvent[] {
  let t = 1000
  const next = (gap = 300) => (t += gap)
  return run([
    [next(), { type: 'focus' }],
    [next(), layout('typing', 253)],
    [next(), pad('down', 1)],
    [next(), pad('up', 0)],
    [next(), pad('down', 1)],
    [next(50), pad('up', 0)],
    [next(), pad('down', 1)],
    [next(20), pad('down', 2)],
    [next(), pad('up', 1)],
    [next(20), pad('up', 0)],
    [next(), pad('down', 1)],
    [next(20), pad('down', 2)],
    [next(), pad('up', 1)],
    [next(20), pad('up', 0)],
    ...STRIP_KEYS.map((key): [number, Partial<LabEvent> & { type: string }] => [next(), strip(key.name)]),
    [next(), layout('typing', 193)],
    [next(), layout('typing', 253)],
    // ⌄ right after a pad touch: the blur is the one asked for.
    [next(), pad('down', 1)],
    [next(50), pad('up', 0)],
    [next(100), strip('close')],
    [next(20), { type: 'blur' }],
    [next(), layout('normal')],
    [next(2000), strip('open')],
    [next(40), { type: 'focus' }],
    [next(), strip('close')],
    [next(20), { type: 'blur' }],
    [next(), { type: 'viewport', height: 695 }],
    [next(), { type: 'viewport', height: 365 }],
  ])
}

describe('S2b layout test definition', () => {
  it('asks for every check the owner listed', () => {
    const steps = LAYOUT_STEPS.join('\n')
    for (const check of [/Move one finger/, /Tap the touchpad once/, /two fingers/, /Pinch/, /Type: hello pad/, /Type: after pad/, /every key/, /emoji keyboard/, /⌄/, /Open keyboard/, /landscape/, /Save on PC/]) {
      expect(steps).toMatch(check)
    }
    expect(LAYOUT_STEPS[0]).toMatch(/Start/)
    expect(LAYOUT_STEPS.at(-1)).toMatch(/Stop/)
  })

  it('keeps the hints over the touchpad short enough to fit a compact pad', () => {
    expect(TYPING_HINTS.length).toBeLessThanOrEqual(9)
    for (const hint of TYPING_HINTS) expect(hint.length).toBeLessThanOrEqual(26)
  })

  it('has the ten strip keys of the plan, once each', () => {
    expect(STRIP_KEYS.map((k) => k.label)).toEqual(['Esc', 'Tab', 'Ctrl', 'Alt', '⇧', '⊞', '←', '↑', '↓', '→'])
    expect(new Set(STRIP_KEYS.map((k) => k.name)).size).toBe(STRIP_KEYS.length)
    expect(STRIP_KEYS.some((k) => k.name === 'open' || k.name === 'close')).toBe(false)
  })

  it('asks yes/no questions only, all unanswered at first', () => {
    expect(LAYOUT_QUESTIONS.map((q) => q.key).sort()).toEqual(Object.keys(NO_LAYOUT_OBSERVATIONS).sort())
    expect(Object.values(NO_LAYOUT_OBSERVATIONS).every((v) => v === false)).toBe(true)
  })
})

describe('S2b layout analysis', () => {
  it('reports a run where the pad and the keys kept the keyboard open', () => {
    const result = analyzeLayout(goodRun())
    expect(result).toMatchObject({
      padTouches: 5,
      twoFingerTouches: 2,
      padBlurs: 0,
      keyTaps: 10,
      keyBlurs: 0,
      untestedKeys: [],
      openButton: 'opened',
      keyboardOpens: 2,
      keyboardCloses: 2,
      padHeights: [253, 193],
      changesDuringTouch: 0,
      viewportHeights: [365, 695],
    })
    const lines = layoutFindings(result).join('\n')
    expect(lines).toContain('5 touch(es) while typing (2 with two fingers); the keyboard stayed open every time.')
    expect(lines).toContain('10 tap(s) while typing; the keyboard stayed open every time.')
    expect(lines).toContain('Every key was tapped.')
    expect(lines).toContain('⌨ Open keyboard gave the field the focus.')
    expect(lines).toContain('Touchpad heights while typing: 253, 193 px.')
  })

  it('reports a pad touch or a key that closed the keyboard, and an open button that failed', () => {
    const result = analyzeLayout(
      run([
        [100, { type: 'focus' }],
        [500, pad('down', 1)],
        [560, { type: 'blur' }],
        [700, pad('up', 0)],
        [2000, { type: 'focus' }],
        [2500, strip('tab')],
        [2550, { type: 'blur' }],
        [5000, strip('open')],
        [7000, { type: 'focus' }],
      ]),
    )
    expect(result).toMatchObject({ padTouches: 1, padBlurs: 1, keyTaps: 1, keyBlurs: 1, openButton: 'failed' })
    expect(result.untestedKeys).toEqual(['Esc', 'Ctrl', 'Alt', '⇧', '⊞', '←', '↑', '↓', '→'])
    const lines = layoutFindings(result).join('\n')
    expect(lines).toContain('the keyboard closed right after 1 of them.')
    expect(lines).toContain('⌨ Open keyboard did not give the field the focus.')
    expect(lines).toContain('Not tapped while typing: Esc Ctrl Alt ⇧ ⊞ ← ↑ ↓ →.')
  })

  it('ignores touches and keys while the keyboard is closed', () => {
    const result = analyzeLayout(run([[100, pad('down', 1)], [200, pad('down', 2)], [300, pad('up', 1)], [400, pad('up', 0)], [500, strip('escape')]]))
    expect(result).toMatchObject({ padTouches: 0, twoFingerTouches: 0, keyTaps: 0, openButton: null })
    expect(layoutFindings(result)).toContain('Touchpad: not touched while typing.')
    expect(layoutFindings(result)).toContain('⌨ Open keyboard was not tapped.')
  })

  it('counts layout changes during a touch, and a hidden pad', () => {
    const result = analyzeLayout(run([[100, { type: 'focus' }], [200, pad('down', 1)], [300, layout('typing', 120)], [400, pad('up', 0)], [500, layout('typing', 0)]]))
    expect(result.changesDuringTouch).toBe(1)
    expect(result.padHeights).toEqual([120, 0])
    const lines = layoutFindings(result).join('\n')
    expect(lines).toContain('1 layout change(s) happened during a touch')
    expect(lines).toContain('Touchpad heights while typing: 120 px (hidden when too short).')
  })

  it('works without finger counts (S2 recordings)', () => {
    const events = run([[100, { type: 'focus' }], [200, { type: 'pad', phase: 'down' }], [250, { type: 'pad', phase: 'down' }], [300, { type: 'pad', phase: 'up' }], [350, { type: 'pad', phase: 'up' }]])
    expect(analyzeLayout(events)).toMatchObject({ padTouches: 1, twoFingerTouches: 1 })
  })
})

describe('S2b layout recording', () => {
  it('is a lab recording of the layout scenario, with the field following the iPhone settings', () => {
    const recording = buildLayoutRecording(
      { events: goodRun(), dropped: 0 },
      {
        recordedAt: new Date('2026-11-04T10:00:00Z'),
        durationMs: 1234.4,
        device: { userAgent: 'test', width: 393, height: 852, dpr: 3, standalone: false, secure: true },
        observations: { ...NO_LAYOUT_OBSERVATIONS, padComfortable: true },
        final: { value: 'x'.repeat(MAX_VALUE + 50), selectionStart: 0, selectionEnd: 0 },
      },
    )
    expect(recording).toMatchObject({ kind: LAB_KIND, version: LAB_VERSION, scenario: LAYOUT_SCENARIO, durationMs: 1234, dropped: 0 })
    expect(recording.field).toMatchObject({ autocorrect: 'device', spellcheck: 'device', autocapitalize: 'off', sentinel: 'zwsp' })
    expect(recording.observations.padComfortable).toBe(true)
    expect(recording.final.value.length).toBe(MAX_VALUE)
    // The PC chooses the file name from the scenario: s2-layout-<date>-<time>-<n>.json.
    expect(LAYOUT_SCENARIO).toMatch(/^[a-z0-9-]{1,32}$/)
  })
})
