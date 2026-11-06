import { describe, expect, it } from 'vitest'
import catalog from '../../shared/actions/catalog-v1.json'
import fixtures from '../../shared/protocol/fixtures/protocol-v1.json'
import { CATALOG, CATALOG_GROUPS, catalogEntry, catalogGroup } from './actions'
import { isAppId } from './protocol'
import {
  KEYBOARD_ERRORS,
  KEY_NAMES,
  MAX_BACK,
  MAX_CHORDS,
  MAX_CONTEXT,
  MAX_KEY_REPEAT,
  MAX_TEXT_UNITS,
  MODIFIERS,
  graphemes,
  isAction,
  isChord,
  isKeyName,
  isModifier,
  isTypeable,
  keyForCharacter,
  orderModifiers,
  planEdit,
  typeableText,
} from './keys'
import { DOUBLE_TAP_MS, ModifierLatches, NO_LATCHES } from './modifiers'

type Fixture = { name: string; message?: Record<string, unknown>; raw?: string }

/** Client fixtures of one type, valid or invalid (raw cases parsed back into objects). */
function cases(validity: 'valid' | 'invalid', type: string): { name: string; message: Record<string, unknown> }[] {
  const list = fixtures.clientToHost[validity] as Fixture[]
  return list.flatMap((c) => {
    let message = c.message
    if (!message && c.raw) {
      try {
        message = JSON.parse(c.raw) as Record<string, unknown>
      } catch {
        return []
      }
    }
    return message && message.type === type ? [{ name: c.name, message }] : []
  })
}

describe('keyboard contract (protocol fixtures, "keyboard")', () => {
  it('agrees on the key table, the modifiers and the limits', () => {
    expect(KEY_NAMES).toEqual(fixtures.keyboard.keys)
    expect(MODIFIERS).toEqual(fixtures.keyboard.modifiers)
    expect(MAX_TEXT_UNITS).toBe(fixtures.keyboard.maxTextUnits)
    expect(MAX_BACK).toBe(fixtures.keyboard.maxBack)
    expect(MAX_KEY_REPEAT).toBe(fixtures.keyboard.maxRepeat)
    expect(MAX_CHORDS).toBe(fixtures.keyboard.maxChords)
    expect(MAX_CONTEXT).toBe(fixtures.keyboard.maxContext)
    expect(KEYBOARD_ERRORS).toEqual(fixtures.keyboard.errors)
  })

  it('accepts every valid action the host accepts', () => {
    for (const { name, message } of cases('valid', 'action.run')) expect(isAction(message.action), name).toBe(true)
  })

  it('refuses every action the host refuses for its content', () => {
    const invalid = cases('invalid', 'action.run').filter((c) => typeof c.message.seq === 'number')
    expect(invalid.length).toBeGreaterThan(8)
    // M1.5: a valid action with an invalid app is refused for its app, which the page never sends.
    for (const { name, message } of invalid) {
      if ('app' in message) expect(isAppId(message.app), name).toBe(false)
      else expect(isAction(message.action), name).toBe(false)
    }
  })

  it('agrees with the host on keys and modifiers in input.key and input.key_hold', () => {
    for (const { name, message } of cases('valid', 'input.key')) {
      expect(isKeyName(message.key), name).toBe(true)
      expect(((message.mods as unknown[] | undefined) ?? []).every(isModifier), name).toBe(true)
    }
    for (const { name, message } of cases('valid', 'input.key_hold')) expect(isModifier(message.key), name).toBe(true)
    for (const name of ['an unknown key', 'a key name in the wrong case', 'a key given as a number', 'a modifier sent as the key', 'a lock key that is not in the table']) {
      const found = cases('invalid', 'input.key').find((c) => c.name === name)!
      expect(isKeyName(found.message.key), name).toBe(false)
    }
    expect(isModifier(cases('invalid', 'input.key_hold').find((c) => c.name === 'holding a key that is not a modifier')!.message.key)).toBe(false)
  })

  it('agrees with the host on typeable text', () => {
    for (const { name, message } of cases('valid', 'input.text')) expect(isTypeable(String(message.text)), name).toBe(true)
    for (const name of ['typed text with a control character', 'typed text with a carriage return', 'typed text with DEL', 'typed text with NUL', 'typed text with a lone surrogate']) {
      const found = cases('invalid', 'input.text').find((c) => c.name === name)!
      expect(isTypeable(String(found.message.text)), name).toBe(false)
    }
  })
})

describe('grapheme clusters', () => {
  it('keep emoji sequences, flags, keycaps, combining marks and niqqud whole', () => {
    expect(graphemes('a👍🏻b')).toEqual(['a', '👍🏻', 'b'])
    expect(graphemes('🇮🇱👨‍👩‍👧1️⃣')).toEqual(['🇮🇱', '👨‍👩‍👧', '1️⃣'])
    expect(graphemes('café')).toEqual(['c', 'a', 'f', 'é'])
    expect(graphemes('שָׁלוֹם')).toHaveLength(4)
    expect(graphemes('𝒜𝒜')).toEqual(['𝒜', '𝒜'])
  })
})

describe('shortcuts typed on the iOS keyboard', () => {
  it('map letters, digits and punctuation to their keys, with Shift for capitals and shifted symbols', () => {
    expect(keyForCharacter('c')).toEqual({ key: 'KeyC', shift: false })
    expect(keyForCharacter('T')).toEqual({ key: 'KeyT', shift: true })
    expect(keyForCharacter('7')).toEqual({ key: 'Digit7', shift: false })
    expect(keyForCharacter('/')).toEqual({ key: 'Slash', shift: false })
    expect(keyForCharacter('?')).toEqual({ key: 'Slash', shift: true })
    expect(keyForCharacter('+')).toEqual({ key: 'Equal', shift: true })
    expect(keyForCharacter(' ')).toEqual({ key: 'Space', shift: false })
  })

  it('map Hebrew letters to their place on a standard Israeli keyboard', () => {
    expect(keyForCharacter('ב')).toEqual({ key: 'KeyC', shift: false }) // Ctrl+ב copies.
    expect(keyForCharacter('ה')).toEqual({ key: 'KeyV', shift: false }) // Ctrl+ה pastes.
    expect(keyForCharacter('ז')).toEqual({ key: 'KeyZ', shift: false }) // Ctrl+ז undoes.
    expect(keyForCharacter('ש')).toEqual({ key: 'KeyA', shift: false }) // Ctrl+ש selects all.
    expect(keyForCharacter('ת')).toEqual({ key: 'Comma', shift: false })
    const letters = 'אבגדהוזחטיכךלמםנןסעפףצץקרשת'
    expect([...letters].every((l) => keyForCharacter(l) !== null)).toBe(true)
    expect(new Set([...letters].map((l) => keyForCharacter(l)!.key)).size).toBe(letters.length)
  })

  it('have no key for emoji, accented letters or anything else', () => {
    for (const other of ['👍', 'é', 'ß', 'ü', '€', String.fromCharCode(10), 'ab', '']) expect(keyForCharacter(other), other).toBeNull()
  })
})

describe('chords and modifiers', () => {
  it('want distinct modifiers first and at most one key, last', () => {
    expect(isChord(['ctrl', 'shift', 'KeyZ'])).toBe(true)
    expect(isChord(['win'])).toBe(true)
    expect(isChord(['Escape'])).toBe(true)
    expect(isChord(['ctrl', 'alt', 'shift', 'win', 'Delete'])).toBe(true)
    expect(isChord([])).toBe(false)
    expect(isChord(['KeyC', 'ctrl'])).toBe(false)
    expect(isChord(['KeyA', 'KeyB'])).toBe(false)
    expect(isChord(['shift', 'shift', 'KeyA'])).toBe(false)
    expect(isChord(['Hyper'])).toBe(false)
    expect(isChord('ctrl')).toBe(false)
  })

  it('orders modifiers the way the host presses them', () => {
    expect(orderModifiers(['win', 'ctrl', 'shift', 'ctrl'])).toEqual(['ctrl', 'shift', 'win'])
  })
})

describe('typing text', () => {
  it('makes text typeable: line breaks become LF, other controls go, lone surrogates become U+FFFD', () => {
    expect(typeableText('a\r\nb\rc\u0007d\u007fe\u0000')).toBe('a\nb\ncde')
    expect(typeableText('x\ud800y')).toBe('x�y')
    expect(typeableText('שלום 👋\tok')).toBe('שלום 👋\tok')
  })

  it('plans an edit within the protocol limits, Backspaces first', () => {
    expect(planEdit(0, '')).toEqual([])
    expect(planEdit(3, '')).toEqual([{ back: 3, text: '' }])
    expect(planEdit(2, 'the ')).toEqual([{ back: 2, text: 'the ' }])
    expect(planEdit(150, 'x')).toEqual([
      { back: 64, text: '' },
      { back: 64, text: '' },
      { back: 22, text: 'x' },
    ])
  })

  it('splits long text without ever splitting an emoji', () => {
    const text = 'a'.repeat(255) + '👋' + 'b'.repeat(300)
    const edits = planEdit(1, text)

    expect(edits.map((e) => e.text.length)).toEqual([255, 256, 46])
    expect(edits.map((e) => e.back)).toEqual([1, 0, 0])
    expect(edits.map((e) => e.text).join('')).toBe(text)
    for (const edit of edits) {
      expect(edit.text.length).toBeLessThanOrEqual(MAX_TEXT_UNITS)
      expect(isTypeable(edit.text)).toBe(true)
    }
  })
})

describe('built-in actions (src/shared/actions/catalog-v1.json)', () => {
  it('offers every entry, each one an action the host accepts or one the user sets the keys for', () => {
    expect(CATALOG).toHaveLength(catalog.actions.length)
    for (const entry of CATALOG) {
      if (entry.action === null) expect(entry.configurable, entry.id).toBe(true)
      else expect(isAction(entry.action), entry.id).toBe(true)
    }
    expect(catalogEntry('ableton-tap-tempo')).toMatchObject({ app: 'ableton', action: null, configurable: true })
    expect(catalogEntry('ableton-metronome')).toMatchObject({ app: 'ableton', action: { kind: 'keys', chords: [['KeyO']] }, configurable: true, since: 12 })
    expect(catalogEntry('vscode-terminal')).toMatchObject({ app: 'vscode', short: 'Terminal', configurable: false })
  })

  it('has unique ids and known groups', () => {
    expect(new Set(CATALOG.map((e) => e.id)).size).toBe(CATALOG.length)
    const groups = new Set(CATALOG_GROUPS.map((g) => g.id))
    for (const entry of CATALOG) expect(groups.has(entry.group), entry.id).toBe(true)
    expect(catalogEntry('copy')?.action).toEqual({ kind: 'keys', chords: [['ctrl', 'KeyC']] })
    expect(catalogGroup('media').map((e) => e.id)).toContain('play-pause')
    expect(catalogEntry('nope')).toBeUndefined()
  })
})

describe('modifier latches', () => {
  it('apply a single tap to the next key only', () => {
    const latches = new ModifierLatches()
    latches.tap('ctrl', 0)
    expect(latches.getSnapshot()).toEqual({ ...NO_LATCHES, ctrl: 'once' })
    expect(latches.active).toEqual(['ctrl'])

    latches.consume()
    expect(latches.getSnapshot()).toEqual(NO_LATCHES)
    expect(latches.active).toEqual([])
  })

  it('lock on a quick double tap until tapped again', () => {
    const latches = new ModifierLatches()
    latches.tap('shift', 1000)
    latches.tap('shift', 1000 + DOUBLE_TAP_MS)
    expect(latches.getSnapshot().shift).toBe('locked')

    latches.consume()
    latches.consume()
    expect(latches.active).toEqual(['shift'])

    latches.tap('shift', 5000)
    expect(latches.getSnapshot().shift).toBe('off')
  })

  it('turn a slow second tap into off, not a lock', () => {
    const latches = new ModifierLatches()
    latches.tap('alt', 0)
    latches.tap('alt', DOUBLE_TAP_MS + 1)
    expect(latches.getSnapshot().alt).toBe('off')
  })

  it('combine one-shot and locked modifiers in press order, and clear everything at once', () => {
    const latches = new ModifierLatches()
    const changes: number[] = []
    latches.subscribe(() => changes.push(1))
    latches.tap('win', 0)
    latches.tap('ctrl', 10)
    latches.tap('ctrl', 20)
    expect(latches.active).toEqual(['ctrl', 'win'])

    latches.consume()
    expect(latches.getSnapshot()).toEqual({ ...NO_LATCHES, ctrl: 'locked' })

    latches.clear()
    latches.clear()
    expect(latches.getSnapshot()).toEqual(NO_LATCHES)
    expect(changes).toHaveLength(5) // Three taps, one consume, one clear.
  })

  it('do not lock across different modifiers', () => {
    const latches = new ModifierLatches()
    latches.tap('ctrl', 0)
    latches.tap('alt', 10)
    latches.tap('ctrl', 20)
    expect(latches.getSnapshot()).toEqual({ ...NO_LATCHES, alt: 'once' })
  })
})
