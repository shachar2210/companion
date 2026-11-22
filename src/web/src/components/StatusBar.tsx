import type { ConnectionSnapshot } from '../connection'
import { transport } from '../environment'
import { statusLabel, tone } from '../statusTone'

interface StatusBarProps {
  snapshot: ConnectionSnapshot
  /** The ping round trip next to the status (Settings › Developer). */
  showLatency: boolean
  /** Diagnostic events recorded so far, or null when diagnostics are off. */
  diagnosticEvents: number | null
  onOpenSettings: () => void
  /** M2.1: opens Screen Preview; null when the PC doesn't offer it on this connection (the button is then hidden). */
  onOpenScreen: (() => void) | null
}

/**
 * The top bar, kept calm (M1.3): the connection in a word and the PC's name, and Settings. Developer
 * details (latency, diagnostics) appear only when turned on in Settings. The development transport
 * always shows its DEV · HTTP label; HTTPS, the normal case, is a small lock.
 */
export function StatusBar({ snapshot, showLatency, diagnosticEvents, onOpenSettings, onOpenScreen }: StatusBarProps) {
  const { status, latency } = snapshot
  const link = transport(location.protocol)
  return (
    <header className="status-bar">
      <span className="status-dot" data-tone={tone(status)} aria-hidden="true" />
      <span className="status-text" role="status">
        {statusLabel(snapshot)}
      </span>
      {link.secure && (
        <span className="secure-badge" role="img" aria-label="Encrypted (HTTPS)" title={link.description}>
          <svg viewBox="0 0 24 24" width="14" height="14" aria-hidden="true">
            <path
              fill="currentColor"
              d="M12 2a5 5 0 0 1 5 5v3h.5A2.5 2.5 0 0 1 20 12.5v7a2.5 2.5 0 0 1-2.5 2.5h-11A2.5 2.5 0 0 1 4 19.5v-7A2.5 2.5 0 0 1 6.5 10H7V7a5 5 0 0 1 5-5zm0 2a3 3 0 0 0-3 3v3h6V7a3 3 0 0 0-3-3z"
            />
          </svg>
        </span>
      )}
      {showLatency && status.kind === 'ready' && latency && (
        <span className="latency" title={`Ping round trip phone → PC → phone, median / 95th percentile of the last ${latency.samples} pings`}>
          {Math.round(latency.medianMs)} / {Math.round(latency.p95Ms)} ms
        </span>
      )}
      {diagnosticEvents !== null && (
        <button type="button" className="diag-badge" onClick={onOpenSettings} title="Diagnostics on: delays recorded">
          DIAG {diagnosticEvents}
        </button>
      )}
      {!link.secure && (
        <span className="dev-badge" title={link.description}>
          {link.badge}
        </span>
      )}
      {onOpenScreen && (
        <button type="button" className="icon-button screen-button" aria-label="Screen Preview" onClick={onOpenScreen}>
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <path
              fill="currentColor"
              d="M4 4h16a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2h-6v1.5h3a1 1 0 1 1 0 2H7a1 1 0 1 1 0-2h3V18H4a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2zm0 2v10h16V6H4z"
            />
          </svg>
        </button>
      )}
      <button type="button" className="icon-button" aria-label="Settings" onClick={onOpenSettings}>
        <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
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
