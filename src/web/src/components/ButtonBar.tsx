import { useEffect, useRef, useState, type PointerEvent } from 'react'
import type { HostConnection } from '../connection'
import type { MouseButton } from '../protocol'

interface ButtonBarProps {
  connection: HostConnection
  enabled: boolean
  dragLocked: boolean
  onDragLockChange: (locked: boolean) => void
}

/**
 * Explicit mouse buttons. Left and Right act like physical buttons (press and hold to drag with
 * another finger on the touchpad). Drag lock holds Left down until toggled off or the pad is tapped,
 * for one-handed dragging.
 */
export function ButtonBar({ connection, enabled, dragLocked, onDragLockChange }: ButtonBarProps) {
  return (
    <div className="button-bar">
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
        disabled={!enabled}
        onClick={() => onDragLockChange(!dragLocked)}
      >
        Drag
        <br />
        lock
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
