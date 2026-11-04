import { useEffect, useRef, useState, useSyncExternalStore, type PointerEvent as ReactPointerEvent, type ReactNode, type RefObject } from 'react'
import { createPortal } from 'react-dom'
import type { HostConnection } from '../connection'
import type { KeyboardController } from '../keyboardController'
import {
  HOLD_MS,
  MORE_PAGES,
  REPEAT_DELAY_MS,
  REPEAT_INTERVAL_MS,
  STRIP,
  availability,
  noticeText,
  placeholder,
  type MoreItem,
  type StripItem,
} from '../keyboardUi'
import type { KeyName } from '../keys'
import type { LatchState } from '../modifiers'
import { tone } from '../statusTone'
import { useTypingLayout } from '../useTypingLayout'
import type { LayoutOptions } from '../viewport'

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
}

/**
 * Keyboard mode (M1.2): the iPhone keyboard types into a one-line text field whose changes go to the
 * PC (keyboardController.ts), with a key strip, modifiers and a More sheet of shortcuts and keys.
 * While the field has the focus, the app is pinned above the keyboard with a compact touchpad
 * (useTypingLayout). Every button acts on touch-down and cancels it, so it never takes the field's
 * focus and the keyboard stays open (verified on the owner's iPhone in S2 and S2b).
 */
export function KeyboardPanel({ connection, keyboard, padArea, fieldRef, onDone }: KeyboardPanelProps) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const state = useSyncExternalStore(keyboard.subscribe, keyboard.getSnapshot)
  const store = useTypingLayout(undefined, TYPING_OPTIONS)
  const [more, setMore] = useState<string | null>(null)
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

  const page = MORE_PAGES.find((p) => p.id === more) ?? null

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
        <Press className="compose-button compose-more" label="More keys and shortcuts" pressed={more !== null} onDown={() => setMore(more ? null : MORE_PAGES[0]!.id)}>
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
        page &&
        createPortal(
          <div className="keyboard-more" role="dialog" aria-label="More keys and shortcuts">
            <div className="keyboard-more-tabs" role="tablist">
              {MORE_PAGES.map((p) => (
                <Press key={p.id} className="keyboard-more-tab" label={p.label} role="tab" selected={p.id === page.id} onDown={() => setMore(p.id)}>
                  {p.label}
                </Press>
              ))}
              <Press className="keyboard-more-close" label="Close" onDown={() => setMore(null)}>
                <svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true">
                  <path d="M6 6l12 12M18 6L6 18" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" />
                </svg>
              </Press>
            </div>
            <div className="keyboard-more-grid" style={{ gridTemplateColumns: `repeat(${page.columns}, minmax(0, 1fr))` }} role="tabpanel">
              {page.items.map((item) => (
                <MoreButton key={item.kind === 'key' ? item.key : item.entry.id} item={item} keyboard={keyboard} disabled={disabled} />
              ))}
            </div>
          </div>,
          padArea,
        )}

      {padArea &&
        state.notice &&
        createPortal(
          <p key={state.notice.id} className="keyboard-notice" role="status">
            {noticeText(state.notice.notice)}
          </p>,
          padArea,
        )}
    </section>
  )
}

interface PressProps {
  className: string
  label: string
  children: ReactNode
  onDown: () => void
  pressed?: boolean
  selected?: boolean
  role?: string
  disabled?: boolean
}

/** A button that acts on touch-down and cancels it, so the text field keeps the focus and the keyboard stays open. */
function Press({ className, label, children, onDown, pressed, selected, role, disabled }: PressProps) {
  return (
    <button
      type="button"
      className={className}
      tabIndex={-1}
      aria-label={label}
      aria-pressed={pressed}
      aria-selected={selected}
      role={role}
      disabled={disabled}
      onPointerDown={(e) => {
        e.preventDefault()
        onDown()
      }}
      onMouseDown={(e) => e.preventDefault()}
    >
      {children}
    </button>
  )
}

/**
 * Presses that last: a key repeats while held (arrows, Tab, Delete, the page keys); a modifier is
 * one-shot on a tap and held down on the PC on a long press.
 */
function usePress(start: () => void, end: (cancelled: boolean) => void) {
  const active = useRef<number | null>(null)
  const down = (e: ReactPointerEvent<HTMLButtonElement>) => {
    e.preventDefault()
    if (active.current !== null) return
    active.current = e.pointerId
    try {
      e.currentTarget.setPointerCapture(e.pointerId)
    } catch {
      // Synthetic or already captured pointers can't be captured again.
    }
    start()
  }
  const finish = (e: ReactPointerEvent<HTMLButtonElement>, cancelled: boolean) => {
    if (active.current !== e.pointerId) return
    active.current = null
    end(cancelled)
  }
  return {
    onPointerDown: down,
    onPointerUp: (e: ReactPointerEvent<HTMLButtonElement>) => finish(e, false),
    onPointerCancel: (e: ReactPointerEvent<HTMLButtonElement>) => finish(e, true),
    onLostPointerCapture: (e: ReactPointerEvent<HTMLButtonElement>) => finish(e, false),
    onMouseDown: (e: { preventDefault: () => void }) => e.preventDefault(),
  }
}

function useRepeatingKey(keyboard: KeyboardController, key: KeyName, repeat: boolean) {
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null)
  const [pressed, setPressed] = useState(false)
  const stop = () => {
    if (timer.current !== null) clearTimeout(timer.current)
    timer.current = null
  }
  useEffect(() => stop, [])
  const handlers = usePress(
    () => {
      setPressed(true)
      keyboard.stripKey(key, 'down')
      if (!repeat) return
      const tick = () => {
        keyboard.stripKey(key, 'repeat')
        timer.current = setTimeout(tick, REPEAT_INTERVAL_MS)
      }
      timer.current = setTimeout(tick, REPEAT_DELAY_MS)
    },
    () => {
      stop()
      setPressed(false)
      keyboard.stripKey(key, 'up')
    },
  )
  return { handlers, pressed }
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

function KeyButton(props: { keyName: KeyName; label: string; name: string; repeat: boolean; keyboard: KeyboardController; disabled: boolean; className: string }) {
  const { handlers, pressed } = useRepeatingKey(props.keyboard, props.keyName, props.repeat)
  return (
    <button type="button" className={props.className} tabIndex={-1} aria-label={props.name} disabled={props.disabled} data-pressed={pressed || undefined} {...handlers}>
      {props.label}
    </button>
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

function MoreButton({ item, keyboard, disabled }: { item: MoreItem; keyboard: KeyboardController; disabled: boolean }) {
  if (item.kind === 'key') {
    return <KeyButton keyName={item.key} label={item.label} name={item.label} repeat={item.repeat} keyboard={keyboard} disabled={disabled} className="more-key" />
  }
  return (
    <Press className="more-key more-action" label={item.entry.label} disabled={disabled} onDown={() => keyboard.runAction(item.entry.action)}>
      {item.label}
    </Press>
  )
}
