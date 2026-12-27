import { describe, expect, it } from 'vitest'
import fixtures from '../../shared/protocol/fixtures/protocol-v1.json'
import { BUTTON_ICON_DEFAULTS, BUTTON_ICONS, BUTTON_ICON_GRID, isButtonIcon } from './buttonIcons'
import { tile } from './buttons'
import { BUTTON_KINDS, parseHostMessage } from './protocol'

// SVG path data as the PC reads it too (IconPath): commands, then numbers (and 0/1 arc flags).
const ARGS: Record<string, number> = { M: 2, L: 2, H: 1, V: 1, C: 6, S: 4, Q: 4, T: 2, A: 7, Z: 0 }
function commands(path: string): { command: string; numbers: number[] }[] {
  const out: { command: string; numbers: number[] }[] = []
  const tokens = path.match(/[a-zA-Z]|[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?/g) ?? []
  expect(tokens.join('').length).toBe(path.replace(/[\s,]/g, '').length) // Nothing but commands, numbers and separators.
  for (const token of tokens) {
    if (/[a-zA-Z]/.test(token)) out.push({ command: token, numbers: [] })
    else {
      const last = out.at(-1)
      if (!last) throw new Error(`a number before any command in ${path}`)
      last.numbers.push(Number(token))
    }
  }
  return out
}

describe('the buttons\' shared icons (M2.5)', () => {
  it('are named, have unique ids, and a default for every kind, as the fixtures say', () => {
    expect(BUTTON_ICONS.size).toBe(48)
    for (const [id, icon] of BUTTON_ICONS) {
      expect(id).toMatch(/^[a-z][a-z-]{0,15}$/)
      expect(icon.name.trim().length).toBeGreaterThan(0)
    }
    expect(Object.keys(BUTTON_ICON_DEFAULTS).sort()).toEqual([...BUTTON_KINDS].sort())
    expect(BUTTON_ICON_DEFAULTS).toEqual(fixtures.buttons.iconDefaults)
    for (const id of Object.values(BUTTON_ICON_DEFAULTS)) expect(isButtonIcon(id)).toBe(true)
    expect(isButtonIcon('<svg>')).toBe(false)
    expect(isButtonIcon(undefined)).toBe(false)
  })

  it('are well-formed paths inside their grid', () => {
    for (const { id, path } of BUTTON_ICONS.values()) {
      const list = commands(path)
      expect(list[0]?.command, id).toMatch(/[Mm]/)
      for (const { command, numbers } of list) {
        const per = ARGS[command.toUpperCase()]
        if (per === undefined) throw new Error(`${id}: '${command}' is not a path command`)
        if (per === 0) expect(numbers, id).toEqual([])
        else expect(numbers.length % per, `${id}: ${command} ${numbers.join(' ')}`).toBe(0)
        if (command === 'M' || command === 'L') {
          for (const n of numbers) {
            expect(n, id).toBeGreaterThanOrEqual(0)
            expect(n, id).toBeLessThanOrEqual(BUTTON_ICON_GRID)
          }
        }
      }
    }
  })

  it('come from the set only: a tile without one gets its kind\'s, and an unknown id is refused', () => {
    expect(tile({ id: 'b1Xk2pQ7', label: 'Notes', kind: 'text', color: 'teal' }).icon).toBe('pen')
    expect(tile({ id: 'b1Xk2pQ7', label: 'Future', kind: 'robot', color: 'teal' }).icon).toBe('app') // An unknown kind reads as an app.
    expect(tile({ id: 'b1Xk2pQ7', label: 'Music', kind: 'app', color: 'green', image: 'iVBORw0KGgo=' }).icon).toBeUndefined()
    const sent = { v: 1, type: 'buttons.state', buttons: [{ id: 'b1Xk2pQ7', label: 'Music', kind: 'app', color: 'green', icon: 'music' }] }
    expect(parseHostMessage(JSON.stringify(sent))).toMatchObject({ ok: true })
    const markup = { ...sent, buttons: [{ ...sent.buttons[0], icon: '<path d="M0 0"/>' }] }
    expect(parseHostMessage(JSON.stringify(markup))).toMatchObject({ ok: false, error: 'invalid_field' })
  })
})
