import type { ReactNode } from 'react'
import type { KeyboardController } from '../keyboardController'
import { shortcutHint, type MoreItem } from '../keyboardUi'
import type { KeyName } from '../keys'
import { useRepeatingKey } from '../usePress'

// Buttons that act on touch-down and cancel it, so a focused text field keeps the focus and the iPhone
// keyboard stays open (M1.2, verified on the owner's iPhone). Shared by keyboard mode and the Actions
// panel (M1.3).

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
export function Press({ className, label, children, onDown, pressed, selected, role, disabled }: PressProps) {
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

export function KeyButton(props: { keyName: KeyName; label: string; name: string; repeat: boolean; keyboard: KeyboardController; disabled: boolean; className: string }) {
  const { handlers, pressed } = useRepeatingKey(props.keyboard, props.keyName, props.repeat)
  return (
    <button type="button" className={props.className} tabIndex={-1} aria-label={props.name} disabled={props.disabled} data-pressed={pressed || undefined} {...handlers}>
      {props.label}
    </button>
  )
}


/**
 * One item of the action library: a key (repeating where it makes sense) or a catalog shortcut. With
 * `hint`, a shortcut shows the keys it presses on the PC under its name (M1.4: "Copy · Ctrl+C" is
 * plainly a PC action, unlike Transfer's Copy to iPhone).
 */
export function MoreButton({ item, keyboard, disabled, hint = false }: { item: MoreItem; keyboard: KeyboardController; disabled: boolean; hint?: boolean }) {
  if (item.kind === 'key') {
    return <KeyButton keyName={item.key} label={item.label} name={item.label} repeat={item.repeat} keyboard={keyboard} disabled={disabled} className="more-key" />
  }
  const action = item.action
  const shortcut = hint && action ? shortcutHint(action) : null
  return (
    <Press
      className={shortcut ? 'more-key more-action has-hint' : 'more-key more-action'}
      label={shortcut ? `${item.entry.label}, ${shortcut}` : item.entry.label}
      disabled={disabled || action === null}
      onDown={() => {
        if (action) keyboard.runAction(action, item.app)
      }}
    >
      <span className="more-label">{item.label}</span>
      {shortcut && (
        <small className="more-hint" aria-hidden="true">
          {shortcut}
        </small>
      )}
    </Press>
  )
}
