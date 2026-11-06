import { describe, expect, it } from 'vitest'
import { SENTINEL } from './compose'
import { ANSWER_TIMEOUT_MS, KeyboardController, MAX_PENDING, NOTICE_MS, type ComposeField, type KeyboardPort, type KeyboardTimers } from './keyboardController'
import { noticeText } from './keyboardUi'
import { planEdit, type ActionDefinition, type KeyName, type Modifier } from './keys'

const S = SENTINEL

type Sent =
  | { type: 'text'; seq: number; ctx: number; back: number; text: string }
  | { type: 'key'; seq: number; key: KeyName; mods: readonly Modifier[] }
  | { type: 'hold'; seq: number; modifier: Modifier; state: 'down' | 'up' }
  | { type: 'action'; seq: number; action: ActionDefinition; app?: string }

class FakePort implements KeyboardPort {
  keyboardEnabled = true
  sent: Sent[] = []
  private seq = 0
  private listener: ((answer: { seq: number; error: string | null }) => void) | null = null

  typeText(text: string, back: number, ctx: number): number[] | null {
    if (!this.keyboardEnabled) return null
    return planEdit(back, text).map((edit) => {
      this.sent.push({ type: 'text', seq: ++this.seq, ctx, back: edit.back, text: edit.text })
      return this.seq
    })
  }
  pressKey(key: KeyName, mods: readonly Modifier[] = []): number | null {
    if (!this.keyboardEnabled) return null
    this.sent.push({ type: 'key', seq: ++this.seq, key, mods })
    return this.seq
  }
  holdModifier(modifier: Modifier, state: 'down' | 'up'): number | null {
    if (!this.keyboardEnabled) return null
    this.sent.push({ type: 'hold', seq: ++this.seq, modifier, state })
    return this.seq
  }
  runAction(action: ActionDefinition, app?: string): number | null {
    if (!this.keyboardEnabled) return null
    this.sent.push(app === undefined ? { type: 'action', seq: ++this.seq, action } : { type: 'action', seq: ++this.seq, action, app })
    return this.seq
  }
  onKeyboardAnswer(listener: (answer: { seq: number; error: string | null }) => void): () => void {
    this.listener = listener
    return () => (this.listener = null)
  }
  answer(seq: number, error: string | null = null): void {
    this.listener?.({ seq, error })
  }
  ackAll(): void {
    for (const s of this.sent) this.answer(s.seq)
  }
  texts(): string[] {
    return this.sent.flatMap((s) => (s.type === 'text' ? [`${s.back}:${s.text}`] : []))
  }
}

class FakeField implements ComposeField {
  value = ''
  selectionStart: number | null = 0
  selectionEnd: number | null = 0
  setSelectionRange(start: number, end: number): void {
    this.selectionStart = start
    this.selectionEnd = end
  }
  /** What Safari does: the new value, the caret after the change. */
  type(value: string, caret = value.length): void {
    this.value = value
    this.selectionStart = this.selectionEnd = caret
  }
}

class ManualTimers implements KeyboardTimers {
  time = 1000
  private next = 1
  private readonly queue = new Map<number, { at: number; callback: () => void }>()
  now = (): number => this.time
  setTimeout = (callback: () => void, ms: number): unknown => {
    const id = this.next++
    this.queue.set(id, { at: this.time + ms, callback })
    return id
  }
  clearTimeout = (handle: unknown): void => {
    this.queue.delete(handle as number)
  }
  advance(ms: number): void {
    const until = this.time + ms
    for (;;) {
      const due = [...this.queue.entries()].filter(([, t]) => t.at <= until).sort((a, b) => a[1].at - b[1].at)[0]
      if (!due) break
      this.queue.delete(due[0])
      this.time = due[1].at
      due[1].callback()
    }
    this.time = until
  }
}

function setup() {
  const port = new FakePort()
  const timers = new ManualTimers()
  const field = new FakeField()
  const keyboard = new KeyboardController(port, timers)
  keyboard.attach(field)
  /** Types `text` (the line's new content after the sentinel) as an input event. */
  const type = (text: string, inputType = 'insertText', caret?: number) => {
    field.type(S + text, caret === undefined ? undefined : caret + 1)
    keyboard.input(inputType)
  }
  return { port, timers, field, keyboard, type }
}

describe('the compose line', () => {
  it('starts as an empty line with the caret after the sentinel', () => {
    const { field } = setup()
    expect(field.value).toBe(S)
    expect(field.selectionStart).toBe(1)
  })

  it('sends each change as it happens, in one context, until the PC acknowledges it', () => {
    const { port, keyboard, type } = setup()
    const ctx = keyboard.context
    type('T')
    type('Te')
    type('Teh')
    type('The', 'insertReplacementText')
    expect(port.texts()).toEqual(['0:T', '0:e', '0:h', '2:he'])
    expect(port.sent.every((s) => s.type === 'text' && s.ctx === ctx)).toBe(true)
    expect(keyboard.pendingCount).toBe(4)
    port.ackAll()
    expect(keyboard.pendingCount).toBe(0)
  })

  it('starts over after Return, in a new context', () => {
    const { port, keyboard, field, type } = setup()
    const ctx = keyboard.context
    type('hi')
    type('hi\n', 'insertLineBreak')
    expect(port.texts()).toEqual(['0:hi', '0:\n'])
    expect(field.value).toBe(S)
    expect(keyboard.context).toBe(ctx + 1)
    type('x')
    expect(port.sent.at(-1)).toMatchObject({ type: 'text', ctx: ctx + 1, back: 0, text: 'x' })
  })

  it('turns Backspace on the empty line into one PC Backspace, which ends the context', () => {
    const { port, keyboard, field } = setup()
    const ctx = keyboard.context
    field.type('', 0)
    keyboard.input('deleteContentBackward')
    expect(port.sent).toEqual([{ type: 'key', seq: 1, key: 'Backspace', mods: [] }])
    expect(field.value).toBe(S)
    expect(keyboard.context).toBe(ctx + 1)
  })

  it('keeps the caret after the sentinel', () => {
    const { keyboard, field, type } = setup()
    type('abc')
    field.setSelectionRange(0, 0)
    keyboard.selectionChange()
    expect(field.selectionStart).toBe(1)
  })

  it('blocks paste and drop with a hint, and iOS undo gestures silently', () => {
    const { keyboard } = setup()
    expect(keyboard.shouldBlock('insertFromPaste')).toBe(true)
    expect(keyboard.getSnapshot().notice?.notice).toEqual({ kind: 'paste' })
    expect(keyboard.shouldBlock('historyUndo')).toBe(true)
    expect(keyboard.shouldBlock('insertText')).toBe(false)
  })

  it('says when the line looks empty (for the hint), without a new snapshot per keystroke', () => {
    const { keyboard, field, port, type } = setup()
    expect(keyboard.getSnapshot().empty).toBe(true)
    type('a')
    expect(keyboard.getSnapshot().empty).toBe(false)
    type('ab')
    const snapshot = keyboard.getSnapshot()
    type('abc')
    expect(keyboard.getSnapshot()).toBe(snapshot)
    type('', 'deleteContentBackward')
    expect(keyboard.getSnapshot().empty).toBe(true)
    type('x')
    keyboard.padClick()
    expect(keyboard.getSnapshot().empty).toBe(true)
    // An input method's marked text hides the hint, and nothing is sent before the composition ends.
    const sent = port.sent.length
    field.type(S + 'に')
    keyboard.composing()
    expect(keyboard.getSnapshot().empty).toBe(false)
    expect(port.sent).toHaveLength(sent)
  })

  it('starts over after a touchpad click and when the keyboard closes', () => {
    const { keyboard, field, type, port } = setup()
    const ctx = keyboard.context
    type('teh')
    keyboard.padClick()
    expect(field.value).toBe(S)
    expect(keyboard.context).toBe(ctx + 1)
    type('x')
    expect(port.sent.at(-1)).toMatchObject({ ctx: ctx + 1, back: 0, text: 'x' })
    keyboard.blurred()
    expect(keyboard.context).toBe(ctx + 2)
  })
})

describe('answers from the PC', () => {
  it('restart the line on a refusal of the current context, with a notice', () => {
    const { port, keyboard, field, type } = setup()
    type('abc')
    port.answer(1, 'context_changed')
    expect(keyboard.getSnapshot().notice?.notice).toEqual({ kind: 'refused', code: 'context_changed' })
    expect(field.value).toBe(S)
  })

  it('never throw away newer typing for a refusal of an older context', () => {
    const { port, keyboard, field, type } = setup()
    type('a')
    keyboard.padClick() // A new context.
    type('new')
    port.answer(1, 'elevated_target')
    expect(field.value).toBe(`${S}new`)
    expect(keyboard.getSnapshot().notice?.notice).toEqual({ kind: 'refused', code: 'elevated_target' })
  })

  it('restart the line when an answer is late, and forget what was pending', () => {
    const { port, keyboard, field, type, timers } = setup()
    type('a')
    timers.advance(ANSWER_TIMEOUT_MS - 1)
    port.answer(1)
    type('ab')
    timers.advance(ANSWER_TIMEOUT_MS - 1)
    expect(field.value).toBe(`${S}ab`)
    timers.advance(1)
    expect(field.value).toBe(S)
    expect(keyboard.pendingCount).toBe(0)
    expect(keyboard.getSnapshot().notice?.notice).toEqual({ kind: 'unconfirmed' })
  })

  it('give up when too much is in flight', () => {
    const { keyboard, field, type } = setup()
    let text = ''
    for (let i = 0; i <= MAX_PENDING; i++) {
      text += 'x'
      type(text)
    }
    expect(field.value).toBe(S)
    expect(keyboard.pendingCount).toBe(0)
  })

  it('show a notice for a while', () => {
    const { port, keyboard, type, timers } = setup()
    type('a')
    port.answer(1, 'no_target')
    timers.advance(NOTICE_MS)
    expect(keyboard.getSnapshot().notice).toBeNull()
  })
})

describe('keys, modifiers and shortcuts', () => {
  it('sends a palette key with the armed modifiers, repeats it with the same ones, then disarms them', () => {
    const { port, keyboard, field, type } = setup()
    type('abc')
    keyboard.tapModifier('shift')
    keyboard.stripKey('ArrowLeft', 'down')
    keyboard.stripKey('ArrowLeft', 'repeat')
    keyboard.stripKey('ArrowLeft', 'up')
    keyboard.stripKey('ArrowLeft', 'down')
    expect(port.sent.slice(1)).toEqual([
      { type: 'key', seq: 2, key: 'ArrowLeft', mods: ['shift'] },
      { type: 'key', seq: 3, key: 'ArrowLeft', mods: ['shift'] },
      { type: 'key', seq: 4, key: 'ArrowLeft', mods: [] },
    ])
    expect(field.value).toBe(S) // A key moves the PC's caret: the line starts over.
  })

  it('turns a letter typed with Ctrl armed into the shortcut, never text', () => {
    const { port, keyboard, field, type } = setup()
    type('hi')
    keyboard.tapModifier('ctrl')
    type('hic')
    expect(port.sent.at(-1)).toEqual({ type: 'key', seq: 2, key: 'KeyC', mods: ['ctrl'] })
    expect(port.texts()).toEqual(['0:hi'])
    expect(field.value).toBe(S)
    expect(keyboard.getSnapshot().latches.ctrl).toBe('off')
  })

  it('maps Hebrew letters by position and capitals with Shift', () => {
    const { port, keyboard, type } = setup()
    keyboard.tapModifier('ctrl')
    type('ב')
    keyboard.tapModifier('ctrl')
    type('T')
    expect(port.sent).toEqual([
      { type: 'key', seq: 1, key: 'KeyC', mods: ['ctrl'] },
      { type: 'key', seq: 2, key: 'KeyT', mods: ['ctrl', 'shift'] },
    ])
  })

  it('never locks: a quick second tap disarms, and an armed modifier serves one key only', () => {
    const { port, keyboard, timers, type } = setup()
    keyboard.tapModifier('ctrl')
    timers.advance(100)
    keyboard.tapModifier('ctrl') // Before: a double tap locked it. Now: off again.
    expect(keyboard.getSnapshot().latches.ctrl).toBe('off')
    type('z')
    expect(port.sent.at(-1)).toMatchObject({ type: 'text', text: 'z' })

    keyboard.tapModifier('ctrl')
    type('zy')
    expect(port.sent.filter((s) => s.type === 'key').map((s) => (s.type === 'key' ? `${s.mods.join('+')}+${s.key}` : ''))).toEqual(['ctrl+KeyY'])
    type('a')
    expect(port.sent.at(-1)).toMatchObject({ type: 'text', text: 'a' })
  })

  it('opens Start in one tap: the Start shortcut is Win alone, never combined with or waiting on an armed key', () => {
    const { port, keyboard } = setup()
    keyboard.tapModifier('win') // Armed for the next key: nothing is sent yet.
    expect(port.sent).toEqual([])
    keyboard.runAction({ kind: 'keys', chords: [['win']] })
    expect(port.sent).toEqual([{ type: 'action', seq: 1, action: { kind: 'keys', chords: [['win']] } }])
    expect(keyboard.getSnapshot().latches.win).toBe('off') // A shortcut ends whatever was armed.
    keyboard.stripKey('ArrowLeft', 'down')
    keyboard.stripKey('ArrowLeft', 'up')
    expect(port.sent.at(-1)).toEqual({ type: 'key', seq: 2, key: 'ArrowLeft', mods: [] })
  })

  it('combines armed Win with a palette key (Win+Left snaps a window), then disarms it', () => {
    const { port, keyboard } = setup()
    keyboard.tapModifier('win')
    keyboard.tapModifier('shift')
    keyboard.stripKey('ArrowLeft', 'down')
    keyboard.stripKey('ArrowLeft', 'up')
    expect(port.sent).toEqual([{ type: 'key', seq: 1, key: 'ArrowLeft', mods: ['shift', 'win'] }])
    expect(keyboard.getSnapshot().latches).toEqual({ ctrl: 'off', alt: 'off', shift: 'off', win: 'off' })
  })

  it('disarms everything when the palette closes, sending nothing', () => {
    const { port, keyboard } = setup()
    keyboard.tapModifier('alt')
    keyboard.tapModifier('win')
    keyboard.disarm()
    expect(keyboard.getSnapshot().latches).toEqual({ ctrl: 'off', alt: 'off', shift: 'off', win: 'off' })
    expect(port.sent).toEqual([])
  })

  it('sends Ctrl+Enter, Shift+Enter and Ctrl+Backspace from the iOS keys', () => {
    const { port, keyboard, field, type } = setup()
    keyboard.tapModifier('ctrl')
    type('\n', 'insertLineBreak')
    keyboard.tapModifier('shift')
    type('\n', 'insertLineBreak')
    keyboard.tapModifier('ctrl')
    field.type('', 0)
    keyboard.input('deleteContentBackward')
    expect(port.sent.map((s) => (s.type === 'key' ? `${s.mods.join('+')}+${s.key}` : s.type))).toEqual(['ctrl+Enter', 'shift+Enter', 'ctrl+Backspace'])
  })

  it('types text normally with only Shift armed (iOS has its own Shift), and that text ends it', () => {
    const { port, keyboard, type } = setup()
    keyboard.tapModifier('shift')
    type('a')
    expect(port.sent).toEqual([{ type: 'text', seq: 1, ctx: keyboard.context, back: 0, text: 'a' }])
    expect(keyboard.getSnapshot().latches.shift).toBe('off')
  })

  it('has no shortcut for an emoji or a whole word, and says so', () => {
    const { port, keyboard, field, type } = setup()
    keyboard.tapModifier('alt')
    type('👍')
    expect(port.sent).toEqual([])
    expect(field.value).toBe(S)
    expect(keyboard.getSnapshot().notice?.notice).toEqual({ kind: 'no-key' })
    keyboard.tapModifier('ctrl')
    type('hello', 'insertText')
    expect(port.sent).toEqual([])
  })

  it('still holds a modifier on the PC when asked (protocol; no button offers it now) and releases it on a tap', () => {
    const { port, keyboard, type } = setup()
    keyboard.pressAndHoldModifier('alt')
    expect(keyboard.getSnapshot().held).toEqual(['alt'])
    keyboard.stripKey('Tab', 'down')
    keyboard.stripKey('Tab', 'up')
    type('f') // Alt is down on the PC: this is Alt+F there.
    keyboard.tapModifier('alt')
    expect(port.sent).toEqual([
      { type: 'hold', seq: 1, modifier: 'alt', state: 'down' },
      { type: 'key', seq: 2, key: 'Tab', mods: [] },
      { type: 'key', seq: 3, key: 'KeyF', mods: [] },
      { type: 'hold', seq: 4, modifier: 'alt', state: 'up' },
    ])
    expect(keyboard.getSnapshot().held).toEqual([])
  })

  it('runs a catalog shortcut by its own chords and starts the line over', () => {
    const { port, keyboard, field, type } = setup()
    type('abc')
    keyboard.runAction({ kind: 'keys', chords: [['ctrl', 'KeyA']] })
    expect(port.sent.at(-1)).toMatchObject({ type: 'action', action: { kind: 'keys', chords: [['ctrl', 'KeyA']] } })
    expect(field.value).toBe(S)
  })

  it('names the app when the PC refuses an app action because another app is in front (M1.5)', () => {
    const { port, keyboard } = setup()
    keyboard.runAction({ kind: 'keys', chords: [['Space']] }, 'ableton')
    expect(port.sent.at(-1)).toMatchObject({ type: 'action', app: 'ableton' })
    port.answer(port.sent.at(-1)!.seq, 'wrong_app')
    const notice = keyboard.getSnapshot().notice!.notice
    expect(notice).toEqual({ kind: 'refused', code: 'wrong_app', app: 'ableton' })
    expect(noticeText(notice)).toBe('Ableton Live isn’t in front on the PC, so nothing was pressed.')
  })

  it('releases held modifiers and clears latches when keyboard mode closes', () => {
    const { port, keyboard } = setup()
    keyboard.pressAndHoldModifier('shift')
    keyboard.tapModifier('ctrl')
    keyboard.close()
    expect(port.sent.at(-1)).toEqual({ type: 'hold', seq: 2, modifier: 'shift', state: 'up' })
    expect(keyboard.getSnapshot().latches.ctrl).toBe('off')
    expect(keyboard.getSnapshot().held).toEqual([])
  })
})

describe('without the keyboard', () => {
  it('sends nothing and keeps the line empty, so nothing can replay later', () => {
    const { port, keyboard, field, type } = setup()
    port.keyboardEnabled = false
    type('typed while away')
    expect(port.sent).toEqual([])
    expect(field.value).toBe(S)
    keyboard.stripKey('Enter', 'down')
    expect(port.sent).toEqual([])
  })

  it('forgets held modifiers, latches and pending input when the session ends', () => {
    const { port, keyboard, type } = setup()
    keyboard.pressAndHoldModifier('alt')
    keyboard.tapModifier('ctrl')
    type('x')
    port.keyboardEnabled = false
    keyboard.connectionChanged()
    expect(keyboard.getSnapshot().held).toEqual([])
    expect(keyboard.getSnapshot().latches.ctrl).toBe('off')
    expect(keyboard.pendingCount).toBe(0)
  })
})
