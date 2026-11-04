import { useEffect, useRef, useState, type PointerEvent } from 'react'
import type { HostConnection } from '../connection'
import type { MouseButton } from '../protocol'

interface ButtonBarProps {
  connection: HostConnection
  enabled: boolean
  dragLocked: boolean
  onDragLockChange: (locked: boolean) => void
  /** Large: the full-width row (M0); compact: a group in the dock (M1.3, the default). */
  variant?: 'large' | 'compact'
}

/**
 * Explicit mouse buttons. Left and Right act like physical buttons (press and hold to drag with
 * another finger on the touchpad). Drag lock holds Left down until toggled off or the pad is tapped,
 * for one-handed dragging.
 */
export function ButtonBar({ connection, enabled, dragLocked, onDragLockChange, variant = 'large' }: ButtonBarProps) {
  return (
    <div className="button-bar" data-variant={variant} role="group" aria-label="Mouse buttons">
      <HoldButton
        label="Left"
        button="left"
        connection={connection}
        enabled={enabled}
        // Pressing Left while drag lock is on ends the drag instead of starting a new press.
        interceptPress={() => {
          if (!dragLocked) return false
          onDragLockChange(false)
          return true
        }}
      />
      <button
        type="button"
        className="drag-toggle"
        aria-pressed={dragLocked}
        aria-label={variant === 'compact' ? 'Drag lock' : undefined}
        disabled={!enabled}
        onClick={() => onDragLockChange(!dragLocked)}
      >
        {variant === 'compact' ? (
          <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
            <path
              fill="currentColor"
              d="M12 2a5 5 0 0 1 5 5v3h.5A2.5 2.5 0 0 1 20 12.5v7a2.5 2.5 0 0 1-2.5 2.5h-11A2.5 2.5 0 0 1 4 19.5v-7A2.5 2.5 0 0 1 6.5 10H7V7a5 5 0 0 1 5-5zm0 2a3 3 0 0 0-3 3v3h6V7a3 3 0 0 0-3-3zm0 9.5a1.75 1.75 0 0 0-1 3.18V18a1 1 0 0 0 2 0v-1.32a1.75 1.75 0 0 0-1-3.18z"
            />
          </svg>
        ) : (
          <>
            Drag
            <br />
            lock
          </>
        )}
      </button>
      <HoldButton label="Right" button="right" connection={connection} enabled={enabled} />
    </div>
  )
}

interface HoldButtonProps {
  label: string
  button: MouseButton
  connection: HostConnection
  enabled: boolean
  interceptPress?: () => boolean
}

function HoldButton({ label, button, connection, enabled, interceptPress }: HoldButtonProps) {
  // The ref is the source of truth (pointerup and lostpointercapture can arrive before a re-render);
  // the state only drives the pressed styling.
  const held = useRef(false)
  const [pressed, setPressed] = useState(false)

  // If the session ends while held, the host has already released the button. The disabled button
  // may never see the pointerup, so forget the press here.
  const [wasEnabled, setWasEnabled] = useState(enabled)
  if (enabled !== wasEnabled) {
    setWasEnabled(enabled)
    if (!enabled) setPressed(false)
  }
  useEffect(() => {
    if (!enabled) held.current = false
  }, [enabled])

  // Unmounted while held (the bar gives way to the Transfer panel): release, or the PC keeps it down.
  useEffect(
    () => () => {
      if (held.current) {
        held.current = false
        connection.button(button, 'up')
      }
    },
    [connection, button],
  )

  const press = (e: PointerEvent<HTMLButtonElement>) => {
    if (!enabled || held.current) return
    e.currentTarget.setPointerCapture(e.pointerId)
    if (interceptPress?.()) return
    held.current = true
    connection.button(button, 'down')
    setPressed(true)
  }

  const release = () => {
    if (!held.current) return
    held.current = false
    connection.button(button, 'up')
    setPressed(false)
  }

  return (
    <button
      type="button"
      className="mouse-button"
      data-pressed={pressed}
      disabled={!enabled}
      onPointerDown={press}
      onPointerUp={release}
      onPointerCancel={release}
      onLostPointerCapture={release}
      onContextMenu={(e) => e.preventDefault()}
    >
      {label}
    </button>
  )
}
