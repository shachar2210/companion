import { useEffect, useState, useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import { asks, confirmText, POWER_LABELS, powerResultText } from '../power'
import type { PowerAction } from '../protocol'

/**
 * Actions › PC (M2.5): the presentation remote, then the PC's power: lock, screen off, sleep or hibernate (whichever this PC
 * offers), restart and shut down. Sleep, hibernate, restart and shut down ask first; restart and shut down then count down on
 * the PC, and can be stopped here.
 */
export function PcPage({ connection, onPresent, presentDisabled }: { connection: HostConnection; onPresent: () => void; presentDisabled: boolean }) {
  const power = useSyncExternalStore(connection.power.subscribe, connection.power.getSnapshot)
  const [asking, setAsking] = useState<PowerAction | null>(null)
  const remaining = useCountdown(power.pending?.until ?? null)
  const result = powerResultText(power.last)

  const press = (action: PowerAction) => {
    if (asks(action)) setAsking(action)
    else connection.power.run(action)
  }

  return (
    <div className="pc-page">
      <button type="button" className="present-tile" disabled={presentDisabled} onClick={onPresent}>
        <span className="present-mark" aria-hidden="true">
          <svg viewBox="0 0 24 24" width="24" height="24">
            <path fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" d="M3.5 4.5h17M5 4.5v9.5a1.5 1.5 0 0 0 1.5 1.5h11A1.5 1.5 0 0 0 19 14V4.5M12 15.5v3m-3.5 2.5L12 18.5l3.5 2.5M9.5 9.5l2 1.8 3.5-3.6" />
          </svg>
        </span>
        <span className="present-text">
          <span className="present-title">Presentation remote</span>
          <span className="present-sub">Next and Back for your slides, with a timer</span>
        </span>
        <svg className="present-go" viewBox="0 0 24 24" width="18" height="18" aria-hidden="true">
          <path d="M9 6l6 6-6 6" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" />
        </svg>
      </button>

      {power.available && (
        <section className="power" aria-label="Power">
          {power.pending ? (
            <div className="power-pending" role="status">
              <span className="power-pending-ring" aria-hidden="true" />
              <span className="power-pending-text">
                {power.pending.action === 'restart' ? 'Restarting' : 'Shutting down'} in {remaining}s
              </span>
              <button type="button" className="power-cancel" disabled={power.busy === 'cancel'} onClick={() => connection.power.cancel()}>
                Cancel
              </button>
            </div>
          ) : null}
          {power.enabled ? (
            <div className="power-grid" data-count={power.actions.length}>
              {power.actions.map((action) => (
                <button
                  key={action}
                  type="button"
                  className="power-button"
                  data-action={action}
                  data-busy={power.busy === action || undefined}
                  disabled={power.busy !== null}
                  onClick={() => press(action)}
                >
                  <PowerIcon action={action} />
                  <span>{POWER_LABELS[action]}</span>
                </button>
              ))}
            </div>
          ) : (
            <p className="power-note">Power from the iPhone is off on the PC: Companion › Settings › Power.</p>
          )}
          {result && <p className="power-note" role="status">{result}</p>}
        </section>
      )}

      {asking && (
        <div className="sheet-backdrop" onClick={() => setAsking(null)}>
          <section className="sheet power-sheet" role="alertdialog" aria-modal="true" aria-labelledby="power-sheet-title" onClick={(e) => e.stopPropagation()}>
            <div className="power-sheet-mark" data-action={asking} aria-hidden="true">
              <PowerIcon action={asking} />
            </div>
            <h2 id="power-sheet-title">{confirmText(asking).title}</h2>
            <p className="power-sheet-body">{confirmText(asking).body}</p>
            <div className="sheet-buttons">
              <button type="button" className="sheet-button" onClick={() => setAsking(null)}>
                Cancel
              </button>
              <button
                type="button"
                className="sheet-button danger"
                onClick={() => {
                  connection.power.run(asking)
                  setAsking(null)
                }}
              >
                {confirmText(asking).confirm}
              </button>
            </div>
          </section>
        </div>
      )}
    </div>
  )
}

export function PowerIcon({ action }: { action: PowerAction }) {
  const common = { fill: 'none', stroke: 'currentColor', strokeWidth: 2, strokeLinecap: 'round' as const, strokeLinejoin: 'round' as const }
  switch (action) {
    case 'lock':
      return (
        <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true">
          <rect x="5" y="10.5" width="14" height="10" rx="2.5" {...common} />
          <path d="M8 10.5V8a4 4 0 0 1 8 0v2.5" {...common} />
        </svg>
      )
    case 'screen_off':
      return (
        <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true">
          <rect x="3" y="4" width="18" height="12" rx="2" {...common} />
          <path d="M9 20h6M12 16v4M14.5 7.5a3.5 3.5 0 1 0 2 3" {...common} />
        </svg>
      )
    case 'sleep':
    case 'hibernate':
      return (
        <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true">
          <path d="M20 14.5A8 8 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5z" {...common} />
        </svg>
      )
    case 'restart':
      return (
        <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true">
          <path d="M4.5 12a7.5 7.5 0 1 0 2.2-5.3M4.5 4.5v4h4" {...common} />
        </svg>
      )
    default:
      return (
        <svg viewBox="0 0 24 24" width="24" height="24" aria-hidden="true">
          <path d="M12 3.5v8M7 6.3a7.5 7.5 0 1 0 10 0" {...common} />
        </svg>
      )
  }
}

/** Seconds left until `until` (Date.now()), ticking every quarter second while there is one. */
function useCountdown(until: number | null): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (until === null) return
    const timer = setInterval(() => setNow(Date.now()), 250)
    return () => clearInterval(timer)
  }, [until])
  return until === null ? 0 : Math.max(0, Math.ceil((until - now) / 1000))
}
