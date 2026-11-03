import type { ConnectionSnapshot, ConnectionStatus } from '../connection'
import { transport } from '../environment'

interface StatusBarProps {
  snapshot: ConnectionSnapshot
  showLatency: boolean
  /** Diagnostic events recorded so far, or null when diagnostics are off. */
  diagnosticEvents: number | null
  onOpenSettings: () => void
}

export function StatusBar({ snapshot, showLatency, diagnosticEvents, onOpenSettings }: StatusBarProps) {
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

function tone(status: ConnectionStatus): 'ok' | 'busy' | 'bad' {
  switch (status.kind) {
    case 'ready':
      return 'ok'
    case 'stopped':
      return 'bad'
    default:
      return 'busy'
  }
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
