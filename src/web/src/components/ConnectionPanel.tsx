import { Suspense, lazy, useRef, useState, type FormEvent } from 'react'
import { createPortal, flushSync } from 'react-dom'
import type { ConnectionSnapshot, HostConnection } from '../connection'
import { ACTION_LABELS, connectionCard, type CardAction, type ConnectionCard } from '../connectionView'
import { formatPairingCode, parsePairingCode } from '../pairing'
import { ConnectionHelp } from './ConnectionHelp'

// The camera view and its QR decoder load only when the user taps Scan QR code.
const QrScanner = lazy(() => import('./QrScanner'))

interface ConnectionPanelProps {
  snapshot: ConnectionSnapshot
  connection: HostConnection
}

/**
 * Covers the touchpad (without moving it) whenever there is no usable session, and says why
 * (connectionView.ts has the words for every state). Every state that needs pairing offers both ways
 * to pair from inside the app: the app's own QR scanner, or the code the PC shows (M1.3). The pairing
 * controls stay in place while a code is checked, and every answer re-announces itself, even the same
 * one twice (M1.4: a stale code used to look like nothing happened).
 */
export function ConnectionPanel({ snapshot, connection }: ConnectionPanelProps) {
  const card = connectionCard(snapshot)
  if (!card) return null
  return (
    <section className="overlay" aria-live="polite" aria-busy={card.busy || undefined}>
      <div className="overlay-card" data-tone={card.tone}>
        {card.busy ? <span className="overlay-spinner" aria-hidden="true" /> : card.tone === 'warn' && <span className="overlay-mark" aria-hidden="true" />}
        {/* Keyed by the stop count, so the same outcome twice still visibly arrives again. */}
        <div className="overlay-message" key={snapshot.stops}>
          <h1>{card.title}</h1>
          {card.code && (
            <p className="pair-code" aria-label={`Code ${card.code.split('').join(' ')}`}>
              {card.code.slice(0, 3)} {card.code.slice(3)}
            </p>
          )}
          {card.text && <p className="overlay-text">{card.text}</p>}
          {card.steps && (
            <ol className="overlay-steps">
              {card.steps.map((step) => (
                <li key={step}>{step}</li>
              ))}
            </ol>
          )}
        </div>
        {card.pair && <PairActions connection={connection} pair={card.pair} stops={snapshot.stops} />}
        {/* Steps are the main thing to do (M1.9): the actions beside them are quiet alternatives. */}
        <CardActions actions={card.actions} secondaryOnly={card.pair !== undefined || card.steps !== undefined} connection={connection} />
        {card.help && <ConnectionHelp />}
      </div>
    </section>
  )
}

function CardActions({ actions, secondaryOnly, connection }: { actions: readonly CardAction[]; secondaryOnly: boolean; connection: HostConnection }) {
  if (actions.length === 0) return null
  const run = (action: CardAction) => {
    switch (action) {
      case 'retry':
        connection.retryNow()
        break
      case 'pair-again':
        connection.requestPairing()
        break
      case 'cancel-pairing':
        connection.cancelPairing()
        break
      case 'keep-pairing':
      case 'take-control':
      case 'reconnect':
        connection.start()
        break
      case 'reload':
        window.location.reload()
        break
      case 'use-browser':
        connection.useInBrowser()
        break
    }
  }
  const [first, ...rest] = actions
  const links = secondaryOnly ? actions : rest
  return (
    <>
      {!secondaryOnly && first && (
        <div className="panel-actions">
          <button type="button" className="panel-action primary" onClick={() => run(first)}>
            {ACTION_LABELS[first]}
          </button>
        </div>
      )}
      {links.map((action) => (
        <button key={action} type="button" className="panel-link" onClick={() => run(action)}>
          {ACTION_LABELS[action]}
        </button>
      ))}
    </>
  )
}

/** The camera works only in a secure context (HTTPS), where the browser offers it. */
const cameraAvailable = () => typeof window !== 'undefined' && window.isSecureContext && typeof navigator.mediaDevices?.getUserMedia === 'function'

function PairActions({ connection, pair, stops }: { connection: HostConnection; pair: NonNullable<ConnectionCard['pair']>; stops: number }) {
  const [mode, setMode] = useState<'choose' | 'code' | 'scan'>(pair.start)
  const [code, setCode] = useState('')
  const [seenStops, setSeenStops] = useState(stops)
  const input = useRef<HTMLInputElement>(null)
  const digits = parsePairingCode(code)
  const checking = pair.checking

  // A new answer: a code that can't work again is cleared, so the next one starts from an empty field.
  if (seenStops !== stops) {
    setSeenStops(stops)
    if (pair.clearCode) setCode('')
  }

  // Rendered synchronously, so the field can take the focus within the tap (iOS opens its keyboard then).
  const enterCode = () => {
    flushSync(() => setMode('code'))
    input.current?.focus()
  }
  const submit = (event: FormEvent) => {
    event.preventDefault()
    if (digits && !checking) connection.pairWithCode(digits)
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
          readOnly={checking !== null}
          onChange={(event) => setCode(formatPairingCode(event.target.value))}
        />
        <div className="panel-actions">
          <button type="submit" className="panel-action primary" disabled={!digits || checking !== null} aria-busy={checking === 'code' || undefined}>
            {checking === 'code' ? 'Checking…' : 'Pair'}
          </button>
          {checking === null && (
            <button type="button" className="panel-action" onClick={() => setMode('choose')}>
              Back
            </button>
          )}
        </div>
      </form>
    )
  }

  return (
    <>
      <div className="panel-actions">
        {cameraAvailable() && (
          <button type="button" className="panel-action primary" disabled={checking !== null} onClick={() => setMode('scan')}>
            {checking === 'qr' ? 'Checking…' : 'Scan QR code'}
          </button>
        )}
        <button type="button" className={cameraAvailable() ? 'panel-action' : 'panel-action primary'} disabled={checking !== null} onClick={enterCode}>
          Enter code
        </button>
      </div>
      {mode === 'scan' &&
        createPortal(
          <Suspense fallback={<div className="scanner" aria-busy="true" />}>
            <QrScanner
              onToken={(token) => {
                // The camera is off already; close the view so the card shows the check and its answer.
                setMode('choose')
                connection.pairWithToken(token)
              }}
              onCancel={() => setMode('choose')}
              onUseCode={enterCode}
            />
          </Suspense>,
          document.body,
        )}
    </>
  )
}
