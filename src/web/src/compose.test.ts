import { describe, expect, it } from 'vitest'
import raw from './lab/fixtures/s2-ios27.json?raw'
import { Composer, SENTINEL, TRIM_ABOVE, commonPrefix, type ComposeStep } from './compose'
import { graphemes } from './keys'

const S = SENTINEL

/** A PC text box with the caret at the end: Backspace removes one grapheme (what S3 must confirm per app). */
class FakePc {
  text = ''
  backspaces = 0
  apply(step: ComposeStep): void {
    if (step.backspace) this.back(1)
    if (step.edit) {
      this.back(step.edit.back)
      this.text += step.edit.text
    }
  }
  private back(n: number): void {
    const g = graphemes(this.text)
    this.text = g.slice(0, Math.max(0, g.length - n)).join('')
    this.backspaces += n
  }
}

/** Types into a composer as Safari would report it: the field's whole value after each change. */
function typing(values: string[], inputType = 'insertText'): { steps: ComposeStep[]; composer: Composer } {
  const composer = new Composer()
  const steps = values.map((v) => composer.input(v, null, inputType))
  return { steps, composer }
}

describe('reconciliation', () => {
  it('sends plain typing one change at a time, with no Backspace', () => {
    const { steps } = typing([`${S}h`, `${S}hi`, `${S}hi `])
    expect(steps.map((s) => s.edit)).toEqual([
      { back: 0, text: 'h' },
      { back: 0, text: 'i' },
      { back: 0, text: ' ' },
    ])
    expect(steps.every((s) => s.field === undefined)).toBe(true)
  })

  it('turns an autocorrect replacement into the fewest Backspaces from the first changed character', () => {
    const composer = new Composer()
    composer.input(`${S}Teh`, null, 'insertText')
    expect(composer.input(`${S}The`, null, 'insertReplacementText').edit).toEqual({ back: 2, text: 'he' })
    composer.input(`${S}The `, null, 'insertText')
    composer.input(`${S}The recieve`, null, 'insertText')
    expect(composer.input(`${S}The receive`, null, 'insertReplacementText').edit).toEqual({ back: 4, text: 'eive' })
  })

  it('retypes the tail for a mid-text edit, so the PC caret never moves', () => {
    const composer = new Composer()
    composer.input(`${S}One two three`, null, 'insertText')
    expect(composer.input(`${S}One and two three`, 5, 'insertText').edit).toEqual({ back: 9, text: 'and two three' })
  })

  it('deletes a whole selection in one edit', () => {
    const composer = new Composer()
    composer.input(`${S}Red cherry pie`, null, 'insertText')
    expect(composer.input('', 0, 'deleteContentBackward')).toEqual({ edit: { back: 14, text: '' }, field: { value: S, caret: 1 } })
  })

  it('counts Backspaces in grapheme clusters, never UTF-16 units', () => {
    for (const cluster of ['👍🏻', '🇮🇱', '👨‍👩‍👧', '1️⃣', 'é', 'שָׁ', '𝒜']) {
      const composer = new Composer()
      composer.input(`${S}a${cluster}`, null, 'insertText')
      expect(composer.input(`${S}a`, null, 'deleteContentBackward').edit, cluster).toEqual({ back: 1, text: '' })
    }
  })

  it('never splits a cluster: a mark or skin tone joining the last character retypes that character', () => {
    const composer = new Composer()
    composer.input(`${S}cafe`, null, 'insertText')
    expect(composer.input(`${S}café`, null, 'insertText').edit).toEqual({ back: 1, text: 'é' })
    composer.input(`${S}café 👋`, null, 'insertText')
    expect(composer.input(`${S}café 👋🏽`, null, 'insertReplacementText').edit).toEqual({ back: 1, text: '👋🏽' })
    expect(commonPrefix('ש', 'שָ')).toBe(0)
    expect(commonPrefix('ab👍', 'ab👍🏻')).toBe(2)
  })

  it('sends Hebrew and mixed text as it is', () => {
    const { steps } = typing([`${S}שלום`, `${S}שלום, hello`])
    expect(steps.map((s) => s.edit?.text)).toEqual(['שלום', ', hello'])
  })

  it('marks Return so the line starts over', () => {
    const composer = new Composer()
    composer.input(`${S}line one`, null, 'insertText')
    expect(composer.input(`${S}line one\n`, null, 'insertLineBreak')).toMatchObject({ edit: { back: 0, text: '\n' }, lineBreak: true })
  })
})

describe('the sentinel', () => {
  it('turns Backspace on the empty line into one PC Backspace and puts the sentinel back', () => {
    const composer = new Composer()
    expect(composer.input('', 0, 'deleteContentBackward')).toEqual({ backspace: true, field: { value: S, caret: 1 } })
    // iOS's word-by-word deletion while Backspace is held counts the same.
    expect(composer.input('', 0, 'deleteWordBackward')).toEqual({ backspace: true, field: { value: S, caret: 1 } })
  })

  it('sends nothing when the sentinel goes while text follows the caret', () => {
    const composer = new Composer()
    composer.input(`${S}abc`, null, 'insertText')
    expect(composer.input('abc', 0, 'deleteContentBackward')).toEqual({ field: { value: `${S}abc`, caret: 1 } })
  })

  it('handles text typed before the sentinel and an autocorrect that swallowed it', () => {
    const composer = new Composer()
    composer.input(`${S}bc`, null, 'insertText')
    expect(composer.input(`a${S}bc`, 1, 'insertText')).toEqual({ edit: { back: 2, text: 'abc' }, field: { value: `${S}abc`, caret: 2 } })
    expect(composer.input('Abc', 3, 'insertReplacementText')).toEqual({ edit: { back: 3, text: 'Abc' }, field: { value: `${S}Abc`, caret: 4 } })
  })

  it('is never sent to the PC', () => {
    const { steps } = typing([`${S}x`, `${S}x${S}y`])
    expect(steps.flatMap((s) => (s.edit ? [s.edit.text] : [])).join('')).not.toContain(S)
  })
})

describe('long lines', () => {
  it('keep their last words after a space, and Backspace past them still reaches the PC', () => {
    const composer = new Composer()
    const pc = new FakePc()
    const full = Array.from({ length: 120 }, (_, i) => `w${i}`).join(' ') + ' '
    let value = S
    let trims = 0
    for (const ch of full) {
      value += ch
      const step = composer.input(value, null, 'insertText')
      pc.apply(step)
      if (step.field) {
        value = step.field.value
        trims += 1
      }
    }
    expect(trims).toBeGreaterThan(0)
    expect(value.length).toBeLessThan(TRIM_ABOVE)
    expect(pc.text).toBe(full)
    const kept = composer.sent
    expect(value).toBe(S + kept)
    expect(kept.startsWith('w')).toBe(true) // Cut after a space, never inside a word.

    // Delete the kept line, then Backspace once more: the PC loses exactly one more character.
    pc.apply(composer.input(S, 1, 'deleteContentBackward'))
    const beyond = composer.input('', 0, 'deleteContentBackward')
    pc.apply(beyond)
    expect(beyond.backspace).toBe(true)
    expect(pc.text).toBe(full.slice(0, full.length - kept.length - 1))
  })
})

interface FixtureEvent {
  type: string
  inputType?: string
  value?: string
  sel?: [number | null, number | null]
  composing?: boolean
}

interface FixtureScenario {
  id: string
  field: { sentinel: string }
  final: { value: string }
  events: FixtureEvent[]
}

describe('replaying the owner’s S2 recordings', () => {
  const scenarios = (JSON.parse(raw) as { scenarios: FixtureScenario[] }).scenarios

  it('reproduces exactly the field’s text on a simulated PC, for every recording', () => {
    for (const scenario of scenarios) {
      const composer = new Composer()
      const pc = new FakePc()
      pc.text = 'Text already on the PC. '
      let before = pc.text // What the PC keeps when the line starts over (the lab's Reset field).
      let beyond = 0
      for (const event of scenario.events) {
        if (event.type === 'reset') {
          before += composer.sent
          composer.reset()
        }
        if (event.type !== 'input' || event.composing) continue
        const step = composer.input(event.value ?? '', event.sel?.[0] ?? null, event.inputType ?? '')
        if (step.backspace) beyond += 1
        pc.apply(step)
      }
      // Backspace past the empty line deletes what was on the PC before it, one character each.
      const kept = graphemes(before)
      const expected = kept.slice(0, kept.length - beyond).join('') + scenario.final.value.split(S).join('')
      expect(pc.text, scenario.id).toBe(expected)
    }
  })

  it('sends one PC Backspace for each of the 24 Backspaces on the sentinel-only field', () => {
    const scenario = scenarios.find((s) => s.id === 'delete-sentinel')!
    const composer = new Composer()
    let backspaces = 0
    for (const event of scenario.events) {
      if (event.type !== 'input') continue
      if (composer.input(event.value ?? '', event.sel?.[0] ?? null, event.inputType ?? '').backspace) backspaces += 1
    }
    expect(backspaces).toBe(24)
  })

  it('never needs more Backspaces in one edit than the protocol allows after splitting', () => {
    for (const scenario of scenarios) {
      const composer = new Composer()
      for (const event of scenario.events) {
        if (event.type === 'reset') composer.reset()
        if (event.type !== 'input') continue
        const edit = composer.input(event.value ?? '', null, event.inputType ?? '').edit
        if (edit) expect(edit.back).toBeLessThanOrEqual(64)
      }
    }
  })
})
