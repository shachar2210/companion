// Keyboard (M1.2): the protocol's key names and limits, and the host's checks mirrored here, so the
// phone never sends what the host would refuse. The contract is the "keyboard" section of
// src/shared/protocol/fixtures/protocol-v1.json; keys.test.ts checks that both agree. Nothing here
// depends on how Safari reports typing: the text-capture design waits for the S2 lab results.

export const MAX_TEXT_UNITS = 256
export const MAX_BACK = 64
export const MAX_KEY_REPEAT = 32
export const MAX_CHORDS = 4

/** Modifiers in the order the host presses them (released in reverse). */
export const MODIFIERS = ['ctrl', 'alt', 'shift', 'win'] as const
export type Modifier = (typeof MODIFIERS)[number]

/** W3C UI Events `code` names; the PC presses the Windows virtual key printed on each. */
export const KEY_NAMES = [
  'KeyA', 'KeyB', 'KeyC', 'KeyD', 'KeyE', 'KeyF', 'KeyG', 'KeyH', 'KeyI', 'KeyJ', 'KeyK', 'KeyL', 'KeyM',
  'KeyN', 'KeyO', 'KeyP', 'KeyQ', 'KeyR', 'KeyS', 'KeyT', 'KeyU', 'KeyV', 'KeyW', 'KeyX', 'KeyY', 'KeyZ',
  'Digit0', 'Digit1', 'Digit2', 'Digit3', 'Digit4', 'Digit5', 'Digit6', 'Digit7', 'Digit8', 'Digit9',
  'F1', 'F2', 'F3', 'F4', 'F5', 'F6', 'F7', 'F8', 'F9', 'F10', 'F11', 'F12',
  'F13', 'F14', 'F15', 'F16', 'F17', 'F18', 'F19', 'F20', 'F21', 'F22', 'F23', 'F24',
  'Enter', 'Tab', 'Space', 'Backspace', 'Delete', 'Escape', 'Insert',
  'ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End', 'PageUp', 'PageDown',
  'PrintScreen', 'ContextMenu',
  'Minus', 'Equal', 'BracketLeft', 'BracketRight', 'Backslash', 'Semicolon', 'Quote', 'Backquote', 'Comma', 'Period', 'Slash',
  'MediaPlayPause', 'MediaTrackNext', 'MediaTrackPrevious', 'MediaStop',
  'AudioVolumeUp', 'AudioVolumeDown', 'AudioVolumeMute',
] as const
export type KeyName = (typeof KEY_NAMES)[number]

/** Up to four distinct modifiers followed by at most one key. */
export type Chord = readonly (Modifier | KeyName)[]

/** The only action kind (docs/m1-plan.md §6): chords pressed in order, nothing left held. */
export interface KeysAction {
  kind: 'keys'
  chords: readonly Chord[]
}

export type ActionDefinition = KeysAction

const KEY_SET: ReadonlySet<string> = new Set(KEY_NAMES)
const MODIFIER_SET: ReadonlySet<string> = new Set(MODIFIERS)

export function isModifier(value: unknown): value is Modifier {
  return typeof value === 'string' && MODIFIER_SET.has(value)
}

export function isKeyName(value: unknown): value is KeyName {
  return typeof value === 'string' && KEY_SET.has(value)
}

/** Distinct modifiers, in press order. */
export function orderModifiers(modifiers: Iterable<Modifier>): Modifier[] {
  const wanted = new Set(modifiers)
  return MODIFIERS.filter((m) => wanted.has(m))
}

/** The host's rule for a chord: 1-5 names, distinct modifiers first, at most one key, last. */
export function isChord(value: unknown): value is Chord {
  if (!Array.isArray(value) || value.length < 1 || value.length > MODIFIERS.length + 1) return false
  const seen = new Set<string>()
  let key = false
  for (const name of value) {
    if (key) return false
    if (isModifier(name)) {
      if (seen.has(name)) return false
      seen.add(name)
    } else if (isKeyName(name)) {
      key = true
    } else {
      return false
    }
  }
  return true
}

/** The host's rule for action.run's action: a known kind with valid parameters. */
export function isAction(value: unknown): value is ActionDefinition {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return false
  const action = value as { kind?: unknown; chords?: unknown }
  return action.kind === 'keys' && Array.isArray(action.chords) && action.chords.length >= 1 && action.chords.length <= MAX_CHORDS && action.chords.every(isChord)
}

/** Text the host will type: no control characters except LF and TAB, no DEL, no lone surrogates. */
export function isTypeable(text: string): boolean {
  for (let i = 0; i < text.length; i++) {
    const unit = text.charCodeAt(i)
    if ((unit < 0x20 && unit !== 0x0a && unit !== 0x09) || unit === 0x7f) return false
    if (unit >= 0xd800 && unit <= 0xdbff) {
      const next = text.charCodeAt(i + 1)
      if (!(next >= 0xdc00 && next <= 0xdfff)) return false
      i += 1
    } else if (unit >= 0xdc00 && unit <= 0xdfff) {
      return false
    }
  }
  return true
}

/**
 * Text made typeable: CR LF and lone CR become LF, other control characters and DEL are dropped,
 * lone surrogates become U+FFFD.
 */
export function typeableText(text: string): string {
  let result = ''
  const normalized = text.replace(/\r\n?/g, '\n')
  for (const character of normalized) {
    const codePoint = character.codePointAt(0)!
    if ((codePoint < 0x20 && codePoint !== 0x0a && codePoint !== 0x09) || codePoint === 0x7f) continue
    result += codePoint >= 0xd800 && codePoint <= 0xdfff ? '�' : character
  }
  return result
}

/** One input.text body. */
export interface TextEdit {
  back: number
  text: string
}

/**
 * An edit (delete `back` characters, then type `text`) as input.text bodies within the protocol's
 * limits, in the order they must be sent: extra Backspaces first, then the text in pieces of at most
 * MAX_TEXT_UNITS UTF-16 units, never splitting a surrogate pair. Text is made typeable first.
 */
export function planEdit(back: number, text: string): TextEdit[] {
  const edits: TextEdit[] = []
  let remaining = Math.max(0, Math.floor(back))
  while (remaining > MAX_BACK) {
    edits.push({ back: MAX_BACK, text: '' })
    remaining -= MAX_BACK
  }

  const clean = typeableText(text)
  let start = 0
  while (start < clean.length) {
    let end = Math.min(start + MAX_TEXT_UNITS, clean.length)
    const last = clean.charCodeAt(end - 1)
    if (end < clean.length && last >= 0xd800 && last <= 0xdbff) end -= 1
    edits.push({ back: remaining, text: clean.slice(start, end) })
    remaining = 0
    start = end
  }

  if (remaining > 0) edits.push({ back: remaining, text: '' })
  return edits
}
