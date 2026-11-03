import type { ReactNode } from 'react'
import type { ConnectionSnapshot, HostConnection, StopReason } from '../connection'

interface ConnectionPanelProps {
  snapshot: ConnectionSnapshot
  connection: HostConnection
}

/** Covers the touchpad (without moving it) whenever there is no usable session, and says why. */
export function ConnectionPanel({ snapshot, connection }: ConnectionPanelProps) {
  const { status } = snapshot
  switch (status.kind) {
    case 'ready':
    case 'suspended':
      return null
    case 'connecting':
      return (
        <Panel title="Connecting to your PC…">
          <p>This page is served by the Companion host, so it should only take a moment.</p>
        </Panel>
      )
    case 'awaiting_approval':
      return (
        <Panel title="Approve on your PC">
          <p className="pair-code" aria-label={`Code ${status.code.split('').join(' ')}`}>
            {status.code.slice(0, 3)} {status.code.slice(3)}
          </p>
          <p>Check that the Companion window on your PC shows the same code, then press Y there.</p>
        </Panel>
      )
    case 'reconnecting':
      return (
        <Panel title="Connection lost">
          <p>Reconnecting (attempt {status.attempt})… Make sure this phone is on the same Wi-Fi as the PC and the host is running.</p>
          <button type="button" className="panel-action" onClick={() => connection.retryNow()}>
            Retry now
          </button>
        </Panel>
      )
    case 'stopped':
      return <Stopped reason={status.reason} connection={connection} />
  }
}

function Stopped({ reason, connection }: { reason: StopReason; connection: HostConnection }) {
  const pairAgain = 'On the PC, press P in the Companion window to show a new QR code, then scan it with the camera.'
  switch (reason) {
    case 'not_paired':
      return (
        <Panel title="Pair this phone">
          <p>Scan the QR code shown in the Companion window on your PC with the iPhone camera.</p>
        </Panel>
      )
    case 'pairing_invalid':
      return (
        <Panel title="This QR code can't be used">
          <p>It was already used or has expired. {pairAgain}</p>
        </Panel>
      )
    case 'pairing_denied':
      return (
        <Panel title="Pairing was declined">
          <p>The request was denied (or cancelled) on the PC. {pairAgain}</p>
        </Panel>
      )
    case 'pairing_timeout':
      return (
        <Panel title="Pairing timed out">
          <p>It wasn't approved on the PC in time. {pairAgain}</p>
        </Panel>
      )
    case 'auth_failed':
      return (
        <Panel title="Pair again">
          <p>
            The PC no longer recognizes this phone: it was removed, it wasn't used for 90 days, or the PC runs the unencrypted
            development mode, where pairing ends when the host restarts. {pairAgain}
          </p>
        </Panel>
      )
    case 'revoked':
      return (
        <Panel title="Access revoked">
          <p>This phone was removed on the PC. {pairAgain}</p>
        </Panel>
      )
    case 'replaced':
      return (
        <Panel title="Another device took control">
          <p>Only one phone or tab can control the PC at a time.</p>
          <button type="button" className="panel-action" onClick={() => connection.start()}>
            Take control
          </button>
        </Panel>
      )
    case 'unsupported_version':
      return (
        <Panel title="Update needed">
          <p>The host on your PC was updated. Reload this page.</p>
          <button type="button" className="panel-action" onClick={() => window.location.reload()}>
            Reload
          </button>
        </Panel>
      )
    case 'feature_unavailable':
      return (
        <Panel title="Not available here">
          <p>The PC doesn't allow this feature on this connection. Keyboard and clipboard need HTTPS on an approved network.</p>
          <button type="button" className="panel-action" onClick={() => connection.start()}>
            Reconnect
          </button>
        </Panel>
      )
    case 'protocol_error':
      return (
        <Panel title="Something went wrong">
          <p>The PC rejected a message from this page.</p>
          <button type="button" className="panel-action" onClick={() => connection.start()}>
            Try again
          </button>
        </Panel>
      )
  }
}

function Panel({ title, children }: { title: string; children: ReactNode }) {
  return (
    <section className="overlay" aria-live="polite">
      <div className="overlay-card">
        <h1>{title}</h1>
        {children}
      </div>
    </section>
  )
}
