import { useSyncExternalStore, type ReactNode } from 'react'
import type { HostConnection } from '../connection'
import type { MouseButtonsSetting } from '../settings'
import { ButtonBar } from './ButtonBar'

/** The panels that take the space under the touchpad, one at a time. */
export type PanelKind = 'keyboard' | 'transfer' | 'actions'

interface DockProps {
  panel: PanelKind | null
  /** Opens a panel, or closes it when it is already open. */
  onToggle: (panel: PanelKind) => void
  connection: HostConnection
  /** A session is ready: mouse buttons work. */
  ready: boolean
  mouseButtons: MouseButtonsSetting
  dragLocked: boolean
  onDragLockChange: (locked: boolean) => void
}

/**
 * The one row of controls under the touchpad (M1.3, the dock approved in docs/reports/m1-plan.md §8): the
 * three modes on the left, the mouse buttons as a compact group on the right. It stays in place
 * while a panel is open, so every mode is one tap away and the active one closes with a second tap.
 * Keyboard needs a tap of its own (onClick), because it opens the iPhone keyboard within the tap.
 */
export function Dock({ panel, onToggle, connection, ready, mouseButtons, dragLocked, onDragLockChange }: DockProps) {
  // M2.3: photos still on their way show on the Transfer button while its panel is closed (open, it shows them itself);
  // M2.4: so does what arrives from the PC, until it's saved.
  const photos = useSyncExternalStore(connection.photos.subscribe, connection.photos.getSnapshot)
  const inbox = useSyncExternalStore(connection.inbox.subscribe, connection.inbox.getSnapshot)
  const sendingPhotos = photos.send.kind === 'waiting' || photos.send.kind === 'sending' || photos.send.kind === 'finishing'
  const fromPc = inbox.receiving || inbox.items.some((item) => item.status === 'received' && !item.saved)
  const sending = panel !== 'transfer' && (sendingPhotos || fromPc)
  const busyName = sendingPhotos ? 'Transfer, sending photos' : inbox.receiving ? 'Transfer, receiving from your PC' : 'Transfer, something from your PC'
  return (
    <nav className="dock" aria-label="Modes">
      <div className="dock-modes">
        <DockButton className="keyboard-toggle" label="Keyboard" active={panel === 'keyboard'} onClick={() => onToggle('keyboard')} icon={KEYBOARD} />
        <DockButton className="transfer-toggle" label="Transfer" accessibleName={sending ? busyName : undefined} busy={sending} active={panel === 'transfer'} onClick={() => onToggle('transfer')} icon={TRANSFER} />
        <DockButton className="actions-toggle" label="Actions" active={panel === 'actions'} onClick={() => onToggle('actions')} icon={ACTIONS} />
      </div>
      {mouseButtons === 'compact' && <ButtonBar variant="compact" connection={connection} enabled={ready} dragLocked={dragLocked} onDragLockChange={onDragLockChange} />}
    </nav>
  )
}

function DockButton({ className, label, accessibleName, active, busy = false, onClick, icon }: { className: string; label: string; accessibleName?: string; active: boolean; busy?: boolean; onClick: () => void; icon: ReactNode }) {
  return (
    <button type="button" className={`dock-button ${className}`} aria-label={accessibleName ?? label} aria-expanded={active} data-busy={busy ? 'true' : undefined} onClick={onClick}>
      {icon}
      <span className="dock-label" aria-hidden="true">
        {label}
      </span>
    </button>
  )
}

const KEYBOARD = (
  <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
    <path
      fill="currentColor"
      d="M4 6h16a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2zm0 2v8h16V8H4zm2 1.5h2v2H6v-2zm3.5 0h2v2h-2v-2zm3.5 0h2v2h-2v-2zm3.5 0h2v2h-2v-2zM6 13h2v1.5H6V13zm3.5 0h5v1.5h-5V13zm6.5 0h2v1.5h-2V13z"
    />
  </svg>
)

const TRANSFER = (
  <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
    <path
      fill="currentColor"
      d="M9 2h6a2 2 0 0 1 2 2h1.5A1.5 1.5 0 0 1 20 5.5v15a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 20.5v-15A1.5 1.5 0 0 1 5.5 4H7a2 2 0 0 1 2-2zm0 2v1h6V4H9zM6 6v14h12V6h-1a2 2 0 0 1-2 1H9a2 2 0 0 1-2-1H6zm2.5 4h7a1 1 0 0 1 0 2h-7a1 1 0 0 1 0-2zm0 4h5a1 1 0 0 1 0 2h-5a1 1 0 0 1 0-2z"
    />
  </svg>
)

const ACTIONS = (
  <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
    <path fill="currentColor" d="M5 3h5a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2zm0 2v5h5V5H5zm9-2h5a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2zm0 2v5h5V5h-5zM5 12h5a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2zm0 2v5h5v-5H5zm11.5-2a1 1 0 0 1 1 1v2.5H20a1 1 0 1 1 0 2h-2.5V20a1 1 0 1 1-2 0v-2.5H13a1 1 0 1 1 0-2h2.5V13a1 1 0 0 1 1-1z" />
  </svg>
)
