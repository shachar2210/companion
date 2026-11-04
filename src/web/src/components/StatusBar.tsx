import type { ConnectionSnapshot, ConnectionStatus } from '../connection'
import { transport } from '../environment'
import { tone } from '../statusTone'

interface StatusBarProps {
  snapshot: ConnectionSnapshot
  showLatency: boolean
  /** Diagnostic events recorded so far, or null when diagnostics are off. */
  diagnosticEvents: number | null
  transferOpen: boolean
  /** Opens or closes the Transfer panel; without it (the keyboard lab) the button is hidden. */
  onToggleTransfer?: () => void
  keyboardOpen?: boolean
  /** Enters or leaves keyboard mode; without it (the labs) the button is hidden. */
  onToggleKeyboard?: () => void
  onOpenSettings: () => void
}

export function StatusBar({ snapshot, showLatency, diagnosticEvents, transferOpen, onToggleTransfer, keyboardOpen = false, onToggleKeyboard, onOpenSettings }: StatusBarProps) {
  const { status, latency } = snapshot
  const link = transport(location.protocol)
  return (
    <header className="status-bar">
      <span className="status-dot" data-tone={tone(status)} aria-hidden="true" />
      <span className="status-text" role="status">
        {label(status)}
      </span>
      {showLatency && status.kind === 'ready' && latency && (
        <span
          className="latency"
          title={`Ping round trip phone → PC → phone, median / 95th percentile of the last ${latency.samples} pings`}
        >
          {Math.round(latency.medianMs)} / {Math.round(latency.p95Ms)} ms
        </span>
      )}
      {diagnosticEvents !== null && (
        <button type="button" className="diag-badge" onClick={onOpenSettings} title="Diagnostics on: delays recorded">
          DIAG {diagnosticEvents}
        </button>
      )}
      <span className="dev-badge" data-secure={link.secure} title={link.description}>
        {link.badge}
      </span>
      {onToggleKeyboard && (
        <button type="button" className="icon-button keyboard-toggle" aria-label="Keyboard" aria-expanded={keyboardOpen} onClick={onToggleKeyboard}>
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <path
              fill="currentColor"
              d="M4 6h16a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2zm0 2v8h16V8H4zm2 1.5h2v2H6v-2zm3.5 0h2v2h-2v-2zm3.5 0h2v2h-2v-2zm3.5 0h2v2h-2v-2zM6 13h2v1.5H6V13zm3.5 0h5v1.5h-5V13zm6.5 0h2v1.5h-2V13z"
            />
          </svg>
        </button>
      )}
      {onToggleTransfer && (
        <button
          type="button"
          className="icon-button transfer-toggle"
          aria-label="Transfer text"
          aria-expanded={transferOpen}
          onClick={onToggleTransfer}
        >
          <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
            <path
              fill="currentColor"
              d="M9 2h6a2 2 0 0 1 2 2h1.5A1.5 1.5 0 0 1 20 5.5v15a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 20.5v-15A1.5 1.5 0 0 1 5.5 4H7a2 2 0 0 1 2-2zm0 2v1h6V4H9zM6 6v14h12V6h-1a2 2 0 0 1-2 1H9a2 2 0 0 1-2-1H6zm2.5 4h7a1 1 0 0 1 0 2h-7a1 1 0 0 1 0-2zm0 4h5a1 1 0 0 1 0 2h-5a1 1 0 0 1 0-2z"
            />
          </svg>
        </button>
      )}
      <button type="button" className="icon-button" aria-label="Settings" onClick={onOpenSettings}>
        <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
          <path
            fill="currentColor"
            d="M19.4 13a7.6 7.6 0 0 0 0-2l2-1.6-2-3.4-2.4 1a7 7 0 0 0-1.7-1L15 3.5h-4L10.7 6a7 7 0 0 0-1.7 1l-2.4-1-2 3.4L6.6 11a7.6 7.6 0 0 0 0 2l-2 1.6 2 3.4 2.4-1a7 7 0 0 0 1.7 1l.3 2.5h4l.3-2.5a7 7 0 0 0 1.7-1l2.4 1 2-3.4zM13 15.5a3.5 3.5 0 1 1 0-7 3.5 3.5 0 0 1 0 7z"
            transform="translate(-1 0)"
          />
        </svg>
      </button>
    </header>
  )
}

function label(status: ConnectionStatus): string {
  switch (status.kind) {
    case 'connecting':
      return 'Connecting…'
    case 'awaiting_approval':
      return 'Approve on your PC'
    case 'ready':
      return `Connected · ${status.hostName}`
    case 'reconnecting':
      return 'Reconnecting…'
    case 'suspended':
      return 'Paused'
    case 'stopped':
      return status.reason === 'replaced' ? 'Another device has control' : 'Not connected'
  }
}
