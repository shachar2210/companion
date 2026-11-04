import { Suspense, lazy, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { createPortal, flushSync } from 'react-dom'
import type { ConnectionSnapshot, HostConnection, StopReason } from '../connection'
import { formatPairingCode, parsePairingCode } from '../pairing'

// The camera view and its QR decoder load only when the user taps Scan QR code.
const QrScanner = lazy(() => import('./QrScanner'))

interface ConnectionPanelProps {
  snapshot: ConnectionSnapshot
  connection: HostConnection
}

/** The first few reconnect attempts read as a blip ("Reconnecting"); after that the PC is unavailable. */
const BLIP_ATTEMPTS = 2

/**
 * Covers the touchpad (without moving it) whenever there is no usable session, and says why. Every
 * state that needs pairing offers both ways to pair from inside the app (M1.3): scanning the PC's QR
 * code with the app's own camera view, or typing the code the PC shows.
 */
export function ConnectionPanel({ snapshot, connection }: ConnectionPanelProps) {
  const { status } = snapshot
  switch (status.kind) {
    case 'ready':
    case 'suspended':
      return null
    case 'connecting':
      return (
        <Panel title={snapshot.knownHost ? `Connecting to ${snapshot.knownHost}…` : 'Connecting…'} busy>
          <p>Companion talks to the host on your PC over your Wi-Fi.</p>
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
      return status.attempt <= BLIP_ATTEMPTS ? (
        <Panel title="Reconnecting…" busy>
          <p>The connection to {snapshot.knownHost ?? 'your PC'} dropped for a moment.</p>
        </Panel>
      ) : (
        <Panel title="PC unavailable" tone="warn" busy>
          <p>
            Companion keeps trying. Check that {snapshot.knownHost ?? 'the PC'} is on, the Companion host is running, and this
            iPhone is on the same Wi-Fi.
          </p>
          <div className="panel-actions">
            <button type="button" className="panel-action primary" onClick={() => connection.retryNow()}>
              Retry now
            </button>
          </div>
        </Panel>
      )
    case 'stopped':
      return <Stopped reason={status.reason} connection={connection} paired={snapshot.paired} />
  }
}

const PAIRING: Partial<Record<StopReason, { title: string; text: string; tone?: Tone }>> = {
  not_paired: { title: 'Connect to your PC', text: 'The Companion window on your PC shows a QR code and an 8-digit code. Use either one, once.' },
  auth_failed: {
    title: 'Pair again',
    text: 'Your PC no longer recognizes this app: it was removed there, wasn’t used for 90 days, or the PC ran the development mode. Pair once more.',
    tone: 'warn',
  },
  revoked: { title: 'Access revoked', text: 'This app was removed on your PC. Pair again to keep using it.', tone: 'warn' },
  pairing_invalid: { title: 'QR code expired', text: 'That QR code was already used or has expired. On the PC, press P for a new one.', tone: 'warn' },
  code_invalid: {
    title: 'That code didn’t work',
    text: 'Check the digits, or press P on the PC for a new code. After 5 wrong codes the PC needs a new one.',
    tone: 'warn',
  },
  pairing_denied: { title: 'Pairing was declined', text: 'It was denied or cancelled on the PC. Try again when you’re ready.', tone: 'warn' },
  pairing_timeout: { title: 'Not approved in time', text: 'Approve with Y in the Companion window within a minute. Try again when you’re ready.', tone: 'warn' },
}

function Stopped({ reason, connection, paired }: { reason: StopReason; connection: HostConnection; paired: boolean }) {
  const pairing = PAIRING[reason]
  if (pairing) {
    return (
      <Panel title={pairing.title} tone={pairing.tone}>
        <p>{pairing.text}</p>
        {/* A new reason starts fresh; after a wrong code, code entry is open again with an empty field. */}
        <PairActions key={reason} connection={connection} paired={paired} initial={reason === 'code_invalid' ? 'code' : 'choose'} />
      </Panel>
    )
  }
  switch (reason) {
    case 'replaced':
      return (
        <Panel title="Another device took control">
          <p>Only one phone or tab can control the PC at a time.</p>
          <div className="panel-actions">
            <button type="button" className="panel-action primary" onClick={() => connection.start()}>
              Take control
            </button>
          </div>
        </Panel>
      )
    case 'unsupported_version':
      return (
        <Panel title="Update needed">
          <p>The host on your PC was updated. Reload to get the matching app.</p>
          <div className="panel-actions">
            <button type="button" className="panel-action primary" onClick={() => window.location.reload()}>
              Reload
            </button>
          </div>
        </Panel>
      )
    case 'feature_unavailable':
      return (
        <Panel title="Not available here">
          <p>The PC doesn’t allow this feature on this connection. Keyboard and clipboard need HTTPS on an approved network.</p>
          <div className="panel-actions">
            <button type="button" className="panel-action primary" onClick={() => connection.start()}>
              Reconnect
            </button>
          </div>
        </Panel>
      )
    default:
      return (
        <Panel title="Something went wrong">
          <p>The PC rejected a message from this app.</p>
          <div className="panel-actions">
            <button type="button" className="panel-action primary" onClick={() => connection.start()}>
              Try again
            </button>
          </div>
        </Panel>
      )
  }
}

/** The camera works only in a secure context (HTTPS), where the browser offers it. */
const cameraAvailable = () => typeof window !== 'undefined' && window.isSecureContext && typeof navigator.mediaDevices?.getUserMedia === 'function'

function PairActions({ connection, paired, initial }: { connection: HostConnection; paired: boolean; initial: 'choose' | 'code' }) {
  const [mode, setMode] = useState<'choose' | 'code' | 'scan'>(initial)
  const [code, setCode] = useState('')
  const input = useRef<HTMLInputElement>(null)
  const digits = parsePairingCode(code)

  // Rendered synchronously, so the field can take the focus within the tap (iOS opens its keyboard then).
  const enterCode = () => {
    flushSync(() => setMode('code'))
    input.current?.focus()
  }
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (digits) connection.pairWithCode(digits)
  }

  if (mode === 'code') {
    return (
      <form className="pair-form" onSubmit={submit}>
        <label htmlFor="pair-code-input">Code shown on the PC</label>
        <input
          ref={input}
          id="pair-code-input"
          className="pair-code-input"
          inputMode="numeric"
          autoComplete="off"
          autoCorrect="off"
          spellCheck={false}
          enterKeyHint="go"
          placeholder="0000 0000"
          maxLength={9}
          value={code}
          onChange={(event) => setCode(formatPairingCode(event.target.value))}
        />
        <div className="panel-actions">
          <button type="submit" className="panel-action primary" disabled={!digits}>
            Pair
          </button>
          <button type="button" className="panel-action" onClick={() => setMode('choose')}>
            Back
          </button>
        </div>
      </form>
    )
  }

  return (
    <>
      <div className="panel-actions">
        {cameraAvailable() && (
          <button type="button" className="panel-action primary" onClick={() => setMode('scan')}>
            Scan QR code
          </button>
        )}
        <button type="button" className={cameraAvailable() ? 'panel-action' : 'panel-action primary'} onClick={enterCode}>
          Enter code
        </button>
      </div>
      {paired && (
        <button type="button" className="panel-link" onClick={() => connection.start()}>
          Reconnect with the current pairing
        </button>
      )}
      {mode === 'scan' &&
        createPortal(
          <Suspense fallback={<div className="scanner" aria-busy="true" />}>
            <QrScanner onToken={(token) => connection.pairWithToken(token)} onCancel={() => setMode('choose')} onUseCode={enterCode} />
          </Suspense>,
          document.body,
        )}
    </>
  )
}

type Tone = 'warn'

function Panel({ title, children, tone, busy }: { title: string; children: ReactNode; tone?: Tone; busy?: boolean }) {
  return (
    <section className="overlay" aria-live="polite" aria-busy={busy || undefined}>
      <div className="overlay-card" data-tone={tone}>
        {busy && <span className="overlay-spinner" aria-hidden="true" />}
        <h1>{title}</h1>
        {children}
      </div>
    </section>
  )
}
