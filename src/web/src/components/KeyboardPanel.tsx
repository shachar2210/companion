import { useEffect, useState, useSyncExternalStore, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import type { HostConnection } from '../connection'
import type { KeyboardController } from '../keyboardController'
import { availability, placeholder, type ActionSet } from '../keyboardUi'
import { tone } from '../statusTone'
import { useTypingLayout } from '../useTypingLayout'
import type { LayoutOptions } from '../viewport'
import { ActionLibrary, KeyboardNotice } from './ActionLibrary'
import { Press } from './Press'

/**
 * Pinned above the keyboard only while it is really open: iOS can hide it without a blur, and the
 * full layout (with the status bar) must come back then (docs/m1.2-keyboard.md).
 */
const TYPING_OPTIONS: LayoutOptions = { requireKeyboard: true }

interface KeyboardPanelProps {
  connection: HostConnection
  keyboard: KeyboardController
  /** The touchpad's area: the palette takes its top, notices appear over it. */
  padArea: HTMLElement | null
  fieldRef: RefObject<HTMLTextAreaElement | null>
  /** Back to the touchpad: keyboard mode ends. */
  onDone: () => void
  /** The active profile's app actions (M1.5), first in the palette; null for General. */
  appPage: ActionSet | null
  /** The palette opened or closed: the pad area lays it out above the touchpad (App owns the pad area). */
  onPaletteChange: (open: boolean) => void
}

/**
 * Keyboard mode (M1.2): the iPhone keyboard types into a one-line text field whose changes go to the
 * PC (keyboardController.ts). One row: the field, … for the palette of shortcuts and keys, and Done.
 * While the field has the focus, the app is pinned above the keyboard with a compact touchpad
 * (useTypingLayout). Every button acts on touch-down and cancels it, so it never takes the field's
 * focus and the keyboard stays open (verified on the owner's iPhone in S2 and S2b).
 *
 * The palette (…) sits at the top of the touchpad's area as a sibling of the touchpad, never over it: the
 * pad area becomes a column (palette, then the pad, data-palette), so the palette is as tall as the open
 * page needs and the rest stays a working touchpad. No backdrop: a touch on the pad is the pad's.
 */
export function KeyboardPanel({ connection, keyboard, padArea, fieldRef, onDone, appPage, onPaletteChange }: KeyboardPanelProps) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const state = useSyncExternalStore(keyboard.subscribe, keyboard.getSnapshot)
  const store = useTypingLayout(undefined, TYPING_OPTIONS)
  const [more, setMore] = useState(false)
  const closeMore = () => {
    setMore(false)
    keyboard.disarm() // Nothing stays armed for a key the user can no longer see coming.
  }

  // The pad area lays out the palette above the touchpad while it is open (styles.css: .pad-area[data-palette]),
  // and back to the whole touchpad when it closes or keyboard mode ends.
  const paletteOpen = Boolean(padArea) && more
  useEffect(() => {
    if (!paletteOpen) return
    onPaletteChange(true)
    return () => onPaletteChange(false)
  }, [paletteOpen, onPaletteChange])
  const status = snapshot.status
  const ready = status.kind === 'ready'
  const usable = availability(ready, ready && status.secure, ready && status.features.includes('keyboard'))
  const disabled = usable !== 'ready'

  // Native listeners: beforeinput can be cancelled (React's onBeforeInput is a different event), and
  // input carries inputType. Changes go to the controller, which owns the field's value.
  useEffect(() => {
    const field = fieldRef.current
    if (!field) return
    keyboard.attach(field)
    const before = (e: Event) => {
      if (keyboard.shouldBlock((e as InputEvent).inputType)) e.preventDefault()
    }
    const input = (e: Event) => {
      const event = e as InputEvent
      if (event.isComposing) keyboard.composing()
      else keyboard.input(event.inputType)
    }
    const compositionEnd = () => keyboard.input('insertText')
    const selection = () => {
      if (document.activeElement === field) keyboard.selectionChange()
    }
    // A hidden page (app switch, lock) gives up the focus: iOS doesn't bring the keyboard back on
    // return, and a field that keeps the focus without a keyboard is a state nobody can see.
    const hidden = () => {
      if (document.visibilityState === 'hidden' && document.activeElement === field) field.blur()
    }
    const pageHide = () => {
      if (document.activeElement === field) field.blur()
    }
    field.addEventListener('beforeinput', before)
    field.addEventListener('input', input)
    field.addEventListener('compositionend', compositionEnd)
    document.addEventListener('selectionchange', selection)
    document.addEventListener('visibilitychange', hidden)
    window.addEventListener('pagehide', pageHide)
    return () => {
      field.removeEventListener('beforeinput', before)
      field.removeEventListener('input', input)
      field.removeEventListener('compositionend', compositionEnd)
      document.removeEventListener('selectionchange', selection)
      document.removeEventListener('visibilitychange', hidden)
      window.removeEventListener('pagehide', pageHide)
      keyboard.attach(null)
    }
  }, [keyboard, fieldRef])

  return (
    <section className="keyboard-panel" aria-label="Keyboard" data-disabled={disabled || undefined}>
      <div className="compose-row">
        <div className="compose-slot">
          {/* The connection, inside the field: the row keeps the touchpad's edges. */}
          <span className="status-dot" data-tone={tone(status)} aria-hidden="true" />
          <textarea
            ref={fieldRef}
            className="compose-field"
            rows={1}
            readOnly={disabled}
            autoCapitalize="off"
            autoComplete="off"
            enterKeyHint="enter"
            dir="auto"
            placeholder={placeholder(usable)}
            aria-label="Text for the PC"
            onFocus={() => store.setTyping(true)}
            onBlur={() => {
              store.setTyping(false)
              keyboard.blurred()
            }}
          />
          {/* The field always holds the sentinel, so its own placeholder never shows: this stands in. */}
          {state.empty && (
            <span className="compose-placeholder" aria-hidden="true">
              {placeholder(usable)}
            </span>
          )}
        </div>
        <Press className="compose-button compose-more" label="More keys and shortcuts" pressed={more} onDown={() => (more ? closeMore() : setMore(true))}>
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <circle cx="5" cy="12" r="2" fill="currentColor" />
            <circle cx="12" cy="12" r="2" fill="currentColor" />
            <circle cx="19" cy="12" r="2" fill="currentColor" />
          </svg>
        </Press>
        <Press className="compose-button compose-done" label="Done: back to the touchpad" onDown={onDone}>
          Done
        </Press>
      </div>

      {padArea &&
        more &&
        createPortal(
          <div className="keyboard-more" role="region" aria-label="More keys and shortcuts">
            <ActionLibrary
              keyboard={keyboard}
              disabled={disabled}
              quick={appPage ?? undefined}
              hints={false}
              onClose={closeMore}
              modifiers={{ latches: state.latches, onTap: (modifier) => keyboard.tapModifier(modifier) }}
            />
          </div>,
          padArea,
        )}

      <KeyboardNotice keyboard={keyboard} padArea={padArea} />
    </section>
  )
}
