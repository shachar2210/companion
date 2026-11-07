// What the keyboard panel shows (M1.2), kept apart from React so it can be tested: the palette's
// pages and modifiers, and the words for notices and states.

import { catalogEntry, catalogGroup, type CatalogEntry } from './actions'
import { appName } from './apps'
import type { AppId } from './protocol'
import type { KeyboardNotice } from './keyboardController'
import { isModifier, type ActionDefinition, type KeyName, type Modifier } from './keys'

/** The modifiers the palette can arm for the next key (Win is the Windows logo key). */
export const MODIFIER_BUTTONS: readonly { modifier: Modifier; label: string; name: string }[] = [
  { modifier: 'ctrl', label: 'Ctrl', name: 'Control' },
  { modifier: 'alt', label: 'Alt', name: 'Alt' },
  { modifier: 'shift', label: 'Shift', name: 'Shift' },
  { modifier: 'win', label: 'Win', name: 'Windows key' },
]

/**
 * The line under the modifiers while one is armed: what the next key will be. Win alone never opens Start
 * (Shortcuts › Start does, in one tap), so the hint says where Start is when only Win is armed. Null when
 * nothing is armed: then there is no line at all.
 */
export function armedHint(armed: readonly Modifier[]): string | null {
  if (armed.length === 0) return null
  const names = armed.map((m) => MODIFIER_NAMES[m]).join('+')
  return armed.length === 1 && armed[0] === 'win' ? `${names} + next key (Start: Shortcuts)` : `${names} + next key`
}

/**
 * One button of the action library. An action carries the keys it presses (the catalog's, or the user's
 * own for a configurable one; null when none is set yet) and, for an app action, the app it is meant for.
 */
export type MoreItem =
  | { kind: 'key'; key: KeyName; label: string; repeat: boolean }
  | { kind: 'action'; entry: CatalogEntry; label: string; action: ActionDefinition | null; app?: AppId }

export interface MorePage {
  id: string
  label: string
  /** Grid columns for the page. */
  columns: number
  items: readonly MoreItem[]
  /** Keyboard mode shows the modifiers (Ctrl, Alt, Shift, Win for the next key) above this page's keys. */
  modifiers?: boolean
}

const keys = (list: [KeyName, string][], repeat = false): MoreItem[] => list.map(([key, label]) => ({ kind: 'key', key, label, repeat }))
/** Shorter names where the catalog's don't fit a quarter of the sheet (the full name stays the button's label for VoiceOver). */
const SHORT: Readonly<Record<string, string>> = { 'show-desktop': 'Desktop', 'task-manager': 'Task Mgr', 'switch-app': 'Switch app', 'previous-track': 'Previous', 'next-track': 'Next', 'play-pause': 'Play/Pause', 'volume-up': 'Volume +', 'volume-down': 'Volume −' }
/** The button for a catalog entry, with its own keys unless others are given (a user's keys for a configurable one). */
export function actionItem(entry: CatalogEntry, action: ActionDefinition | null = entry.action): MoreItem {
  return { kind: 'action', entry, label: shortLabel(entry), action, ...(entry.app !== undefined && { app: entry.app }) }
}

/** The label for a button: the catalog's short name, then the M1.2 short names, then the full name. */
export function shortLabel(entry: CatalogEntry): string {
  return entry.short ?? SHORT[entry.id] ?? entry.label
}

const actions = (group: string): MoreItem[] => catalogGroup(group).map((entry) => actionItem(entry))

/**
 * The palette behind keyboard mode's … button (and the Actions panel's library): shortcuts (with Start),
 * the keys the iPhone keyboard doesn't have (Esc, Tab and the arrows first), F-keys and media keys.
 */
export const MORE_PAGES: readonly MorePage[] = [
  { id: 'shortcuts', label: 'Shortcuts', columns: 4, items: [...actions('edit'), ...actions('windows')] },
  {
    id: 'keys',
    label: 'Keys',
    columns: 7,
    modifiers: true,
    items: [
      ...keys([['Escape', 'Esc']]),
      ...keys([['Tab', 'Tab'], ['ArrowLeft', '←'], ['ArrowUp', '↑'], ['ArrowDown', '↓'], ['ArrowRight', '→'], ['Delete', 'Del'], ['Home', 'Home'], ['End', 'End'], ['PageUp', 'PgUp'], ['PageDown', 'PgDn']], true),
      ...keys([['Insert', 'Ins'], ['PrintScreen', 'PrtSc'], ['ContextMenu', 'Menu']]),
    ],
  },
  {
    id: 'function',
    label: 'F1–F12',
    columns: 6,
    modifiers: true,
    items: keys(Array.from({ length: 12 }, (_, i): [KeyName, string] => [`F${i + 1}` as KeyName, `F${i + 1}`])),
  },
  { id: 'media', label: 'Media', columns: 3, items: actions('media') },
]

/**
 * A named set of actions shown together: the quick row today; per-app rows, favorites or a user's
 * own layout later (M1.3 keeps them data, so those become new sets, not new components).
 */
export interface ActionSet {
  id: string
  label: string
  items: readonly MoreItem[]
}

/** The everyday shortcuts, one tap away in the Actions panel (the full library is below them). */
const QUICK_IDS = ['copy', 'paste', 'undo', 'select-all', 'switch-app', 'show-desktop'] as const

/**
 * The quick actions for the app in front of the PC. There is one default set for now; the parameter is
 * where app-specific sets (VS Code: Git, Terminal, Run) will plug in once the PC reports the app.
 */
export function quickActions(_context: { app?: string } = {}): ActionSet {
  const items = QUICK_IDS.map((id): MoreItem => {
    const entry = catalogEntry(id)
    if (!entry) throw new Error(`no catalog entry ${id}`)
    return actionItem(entry)
  })
  return { id: 'quick', label: 'Quick', items }
}

const MODIFIER_NAMES: Readonly<Record<Modifier, string>> = { ctrl: 'Ctrl', alt: 'Alt', shift: 'Shift', win: 'Win' }
const KEY_SHORT: Readonly<Partial<Record<KeyName, string>>> = {
  Escape: 'Esc', ArrowLeft: '←', ArrowRight: '→', ArrowUp: '↑', ArrowDown: '↓', Delete: 'Del', Backspace: '⌫', Enter: 'Enter', Space: 'Space',
  PageUp: 'PgUp', PageDown: 'PgDn', Insert: 'Ins', PrintScreen: 'PrtSc', ContextMenu: 'Menu',
  Minus: '-', Equal: '=', BracketLeft: '[', BracketRight: ']', Backslash: '\\', Semicolon: ';', Quote: "'", Backquote: '`', Comma: ',', Period: '.', Slash: '/',
}

/**
 * The shortcut an action presses on the PC, as Windows writes it ("Ctrl+C", "Alt+Tab", "Win+D"), or
 * null for keys that have no keyboard spelling worth showing (media keys). Shown under a quick action
 * (M1.4) so it reads as something done on the PC, not on this phone.
 */
export function shortcutHint(action: ActionDefinition): string | null {
  const chords = action.chords.map((chord) => {
    const parts = chord.map((part) => {
      if (isModifier(part)) return MODIFIER_NAMES[part]
      if (part.startsWith('Media') || part.startsWith('Audio')) return null
      return KEY_SHORT[part] ?? part.replace(/^Key|^Digit/, '')
    })
    return parts.includes(null) ? null : parts.join('+')
  })
  return chords.includes(null) ? null : chords.join(', ')
}

/** Arrows, Tab, Delete and the page keys repeat while pressed, like a keyboard. */
export const REPEAT_DELAY_MS = 400
export const REPEAT_INTERVAL_MS = 70

const REFUSALS: Readonly<Record<string, string>> = {
  modifier_held: 'Not typed: a modifier key is held down on the PC.',
  elevated_target: 'Not typed: the app in front runs as administrator.',
  no_target: 'Not typed: nothing on the PC has the keyboard focus.',
  input_failed: 'The PC couldn’t type that.',
  context_changed: 'The PC’s focus changed, so the line started over.',
}

export function noticeText(notice: KeyboardNotice): string {
  switch (notice.kind) {
    case 'refused':
      if (notice.code === 'wrong_app') return notice.app ? `${appName(notice.app)} isn’t in front on the PC, so nothing was pressed.` : 'That app isn’t in front on the PC, so nothing was pressed.'
      return REFUSALS[notice.code] ?? 'The PC didn’t type that.'
    case 'unconfirmed':
      return 'The PC didn’t confirm typing, so the line started over.'
    case 'no-key':
      return 'There’s no key for that in a shortcut.'
    case 'paste':
      return 'Pasting here isn’t sent: use Transfer › Paste on PC.'
  }
}

export type KeyboardAvailability = 'ready' | 'needs-https' | 'disconnected'

/** Why the Actions panel can't run anything right now, or null when it can. */
export function actionsUnavailable(state: KeyboardAvailability): string | null {
  switch (state) {
    case 'ready':
      return null
    case 'needs-https':
      return 'Shortcuts and keys need the secure (HTTPS) connection.'
    case 'disconnected':
      return 'Not connected to your PC.'
  }
}

export function availability(ready: boolean, secure: boolean, offered: boolean): KeyboardAvailability {
  if (!ready) return 'disconnected'
  return secure && offered ? 'ready' : 'needs-https'
}

/** The text field's hint: short enough for the field on a 390 pt wide iPhone (keyboardUi.test.ts). */
export function placeholder(state: KeyboardAvailability): string {
  switch (state) {
    case 'ready':
      return 'Type for the PC'
    case 'needs-https':
      return 'Typing needs HTTPS'
    case 'disconnected':
      return 'Not connected'
  }
}
