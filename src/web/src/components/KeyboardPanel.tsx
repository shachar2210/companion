import { useEffect, useRef, useState, useSyncExternalStore, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import type { HostConnection } from '../connection'
import type { KeyboardController } from '../keyboardController'
import { HOLD_MS, STRIP, availability, placeholder, type ActionSet, type StripItem } from '../keyboardUi'
import type { LatchState } from '../modifiers'
import { tone } from '../statusTone'
import { useTypingLayout } from '../useTypingLayout'
import type { LayoutOptions } from '../viewport'
import { ActionLibrary, KeyboardNotice } from './ActionLibrary'
import { usePress } from '../usePress'
import { KeyButton, Press } from './Press'

/**
 * Pinned above the keyboard only while it is really open: iOS can hide it without a blur, and the
 * full layout (with the status bar) must come back then (docs/m1.2-keyboard.md).
 */
const TYPING_OPTIONS: LayoutOptions = { requireKeyboard: true }

interface KeyboardPanelProps {
  connection: HostConnection
  keyboard: KeyboardController
  /** The touchpad's area: the More sheet and notices appear over it. */
  padArea: HTMLElement | null
  fieldRef: RefObject<HTMLTextAreaElement | null>
  /** Back to the touchpad: keyboard mode ends. */
  onDone: () => void
  /** The active profile's app actions (M1.5), first in the More sheet; null for General. */
  appPage: ActionSet | null
}

/**
 * Keyboard mode (M1.2): the iPhone keyboard types into a one-line text field whose changes go to the
 * PC (keyboardController.ts), with a key strip, modifiers and a More sheet of shortcuts and keys.
 * While the field has the focus, the app is pinned above the keyboard with a compact touchpad
 * (useTypingLayout). Every button acts on touch-down and cancels it, so it never takes the field's
 * focus and the keyboard stays open (verified on the owner's iPhone in S2 and S2b).
 */
export function KeyboardPanel({ connection, keyboard, padArea, fieldRef, onDone, appPage }: KeyboardPanelProps) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const state = useSyncExternalStore(keyboard.subscribe, keyboard.getSnapshot)
  const store = useTypingLayout(undefined, TYPING_OPTIONS)
  const [more, setMore] = useState(false)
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
        <span className="status-dot" data-tone={tone(status)} aria-hidden="true" />
        <div className="compose-slot">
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
        <Press className="compose-button compose-more" label="More keys and shortcuts" pressed={more} onDown={() => setMore(!more)}>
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

      <div className="key-strip" role="toolbar" aria-label="Keys">
        {STRIP.map((item) => (
          <StripButton key={item.kind === 'key' ? item.key : item.modifier} item={item} keyboard={keyboard} latch={item.kind === 'modifier' ? state.latches[item.modifier] : 'off'} held={item.kind === 'modifier' && state.held.includes(item.modifier)} disabled={disabled} />
        ))}
      </div>

      {padArea &&
        more &&
        createPortal(
          <div className="keyboard-more" role="dialog" aria-label="More keys and shortcuts">
            <ActionLibrary keyboard={keyboard} disabled={disabled} quick={appPage ?? undefined} hints={false} onClose={() => setMore(false)} />
          </div>,
          padArea,
        )}

      <KeyboardNotice keyboard={keyboard} padArea={padArea} />
    </section>
  )
}

interface StripButtonProps {
  item: StripItem
  keyboard: KeyboardController
  latch: LatchState
  held: boolean
  disabled: boolean
}

function StripButton({ item, keyboard, latch, held, disabled }: StripButtonProps) {
  return item.kind === 'key' ? (
    <KeyButton keyName={item.key} label={item.label} name={item.name} repeat={item.repeat} keyboard={keyboard} disabled={disabled} className="strip-key" />
  ) : (
    <ModifierButton item={item} keyboard={keyboard} latch={latch} held={held} disabled={disabled} />
  )
}

function ModifierButton({ item, keyboard, latch, held, disabled }: { item: Extract<StripItem, { kind: 'modifier' }>; keyboard: KeyboardController; latch: LatchState; held: boolean; disabled: boolean }) {
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const long = useRef(false)
  const [pressed, setPressed] = useState(false)
  useEffect(() => () => {
    if (timer.current !== null) clearTimeout(timer.current)
  }, [])
  const handlers = usePress(
    () => {
      setPressed(true)
      long.current = false
      timer.current = setTimeout(() => {
        timer.current = null
        long.current = true
        keyboard.pressAndHoldModifier(item.modifier)
      }, HOLD_MS)
    },
    (cancelled) => {
      if (timer.current !== null) clearTimeout(timer.current)
      timer.current = null
      setPressed(false)
      if (!long.current && !cancelled) keyboard.tapModifier(item.modifier)
    },
  )
  const state = held ? 'held' : latch
  return (
    <button
      type="button"
      className="strip-key strip-modifier"
      tabIndex={-1}
      aria-label={`${item.name}${state === 'off' ? '' : state === 'once' ? ', next key' : state === 'locked' ? ', locked' : ', held down on the PC'}`}
      aria-pressed={state !== 'off'}
      disabled={disabled}
      data-latch={state}
      data-pressed={pressed || undefined}
      {...handlers}
    >
      {item.label}
    </button>
  )
}

