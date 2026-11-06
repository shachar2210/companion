import { describe, expect, it } from 'vitest'
import { generalEntries } from './actions'
import { KEYBOARD_ERRORS, MODIFIERS, isAction, isKeyName } from './keys'
import { MORE_PAGES, STRIP, availability, noticeText, placeholder } from './keyboardUi'
import { TYPING_METRICS } from './viewport'

describe('the key strip', () => {
  it('has the ten keys of the plan: Esc, Tab, the four modifiers and the arrows', () => {
    expect(STRIP.map((item) => item.label)).toEqual(['Esc', 'Tab', 'Ctrl', 'Alt', '⇧', '⊞', '←', '↑', '↓', '→'])
    expect(STRIP.flatMap((item) => (item.kind === 'modifier' ? [item.modifier] : []))).toEqual([...MODIFIERS])
    for (const item of STRIP) if (item.kind === 'key') expect(isKeyName(item.key), item.label).toBe(true)
  })

  it('names every key for VoiceOver', () => {
    for (const item of STRIP) expect(item.name.length).toBeGreaterThan(1)
  })
})

describe('the More sheet', () => {
  it('offers every catalog shortcut, valid keys and F1-F12', () => {
    const actions = MORE_PAGES.flatMap((page) => page.items.flatMap((item) => (item.kind === 'action' ? [item.entry.id] : [])))
    expect(actions.sort()).toEqual(generalEntries().map((entry) => entry.id).sort())
    for (const page of MORE_PAGES) {
      for (const item of page.items) {
        if (item.kind === 'key') expect(isKeyName(item.key), item.label).toBe(true)
        else {
          expect(isAction(item.action), item.entry.id).toBe(true)
          expect(item.app, item.entry.id).toBeUndefined() // App actions live in their app's page and row (M1.5).
        }
      }
    }
    expect(MORE_PAGES.find((page) => page.id === 'function')!.items.map((item) => item.label)).toEqual(Array.from({ length: 12 }, (_, i) => `F${i + 1}`))
  })

  it('fits every page over the touchpad left by the emoji keyboard on the owner’s iPhone (305 px visible)', () => {
    const pad = 305 - 2 * TYPING_METRICS.padding - TYPING_METRICS.composeRow - TYPING_METRICS.strip - 2 * TYPING_METRICS.gap
    for (const page of MORE_PAGES) {
      const rows = Math.ceil(page.items.length / page.columns)
      const height = 4 * 2 + 6 * 2 + 36 + 6 + rows * 38 + (rows - 1) * 6 // inset, padding, tabs, gap, rows (styles.css)
      expect(height, page.id).toBeLessThanOrEqual(pad)
    }
  })

  it('keeps labels short enough for a quarter of the sheet', () => {
    for (const page of MORE_PAGES) for (const item of page.items) expect(item.label.length, item.label).toBeLessThanOrEqual(10)
  })
})

describe('words', () => {
  it('explain every refusal code specifically, without the text', () => {
    const generic = noticeText({ kind: 'refused', code: 'something_new' })
    for (const code of KEYBOARD_ERRORS) expect(noticeText({ kind: 'refused', code }), code).not.toBe(generic)
    expect(noticeText({ kind: 'paste' })).toContain('Transfer')
  })

  it('say why typing is unavailable', () => {
    expect(availability(false, false, false)).toBe('disconnected')
    expect(availability(true, false, false)).toBe('needs-https')
    expect(availability(true, true, false)).toBe('needs-https')
    expect(availability(true, true, true)).toBe('ready')
    expect(placeholder('needs-https')).toContain('HTTPS')
  })

  it('keep the field’s hint within the field on a 390 pt wide iPhone (about 180 px at 17 px)', () => {
    for (const state of ['ready', 'needs-https', 'disconnected'] as const) expect(placeholder(state).length, state).toBeLessThanOrEqual(20)
  })
})
