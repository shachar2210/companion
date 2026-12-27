import { useEffect, useMemo, useState, useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import type { KeyboardController } from '../keyboardController'
import { noticeText } from '../keyboardUi'
import { screenWakeLock } from '../photos'
import { NEW_TIMER, PRESENT_KEYS, TALK_LENGTHS, elapsed, pause, phase, reset, start, timerText, type TalkTimer } from '../presentation'

/**
 * The presentation remote (M2.5): over the whole app, with a big Next and Back (Page Down and Page Up, like a clicker),
 * Start, From here, Black and End, and a timer for the talk. The iPhone's screen stays on while it is open. Keys go through
 * the keyboard, so a refusal (an app running as administrator) shows here.
 */
export function Presentation({ connection, keyboard, onClose }: { connection: HostConnection; keyboard: KeyboardController; onClose: () => void }) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const keys = useSyncExternalStore(keyboard.subscribe, keyboard.getSnapshot)
  const ready = snapshot.status.kind === 'ready' && snapshot.status.features.includes('keyboard')
  const [timer, setTimer] = useState<TalkTimer>(NEW_TIMER)
  const [timerOpen, setTimerOpen] = useState(false)
  const [flash, setFlash] = useState<{ what: 'next' | 'back'; id: number } | null>(null)
  const now = useNow(timer.startedAt !== null ? 250 : 0)
  const talk = phase(timer, now)
  const keepAwake = useMemo(() => screenWakeLock(), [])

  useEffect(() => {
    keepAwake(true)
    const again = () => {
      if (document.visibilityState === 'visible') keepAwake(true) // iOS lets go of it in the background.
    }
    document.addEventListener('visibilitychange', again)
    return () => {
      document.removeEventListener('visibilitychange', again)
      keepAwake(false)
    }
  }, [keepAwake])

  const send = (what: keyof typeof PRESENT_KEYS) => {
    if (!ready) return
    keyboard.runAction(PRESENT_KEYS[what])
    if (what === 'next' || what === 'back') setFlash({ what, id: (flash?.id ?? 0) + 1 })
    if (what === 'start' || what === 'here') setTimer((t) => start(t, Date.now()))
  }

  return (
    <div className="present" role="dialog" aria-modal="true" aria-label="Presentation remote" data-talk={talk}>
      <header className="present-header">
        <button type="button" className="icon-button present-close" aria-label="Close the presentation remote" onClick={onClose}>
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <path d="M6 6l12 12M18 6L6 18" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" />
          </svg>
        </button>
        <div className="present-heading">
          <h2>Presentation</h2>
          <p className="present-status">
            <span className="status-dot" data-tone={ready ? 'ok' : 'busy'} aria-hidden="true" />
            {ready ? (snapshot.status.kind === 'ready' ? snapshot.status.hostName : '') : 'Waiting for the PC…'}
          </p>
        </div>
        <button type="button" className="present-timer" data-talk={talk} aria-expanded={timerOpen} aria-label={`Timer, ${timerText(timer, now)}`} onClick={() => setTimerOpen(!timerOpen)}>
          <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true">
            <circle cx="12" cy="13" r="7.5" fill="none" stroke="currentColor" strokeWidth="2" />
            <path d="M12 9.5V13l2.2 1.6M10 3h4" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" />
          </svg>
          <span className="present-timer-text">{timerText(timer, now)}</span>
        </button>
      </header>

      {timerOpen && (
        <div className="present-timer-panel">
          <div className="present-timer-row">
            <button
              type="button"
              className="sheet-button primary"
              onClick={() => setTimer((t) => (t.startedAt === null ? start(t, Date.now()) : pause(t, Date.now())))}
            >
              {timer.startedAt === null ? (elapsed(timer, now) > 0 ? 'Resume' : 'Start timer') : 'Pause'}
            </button>
            <button type="button" className="sheet-button" disabled={elapsed(timer, now) === 0} onClick={() => setTimer(reset)}>
              Reset
            </button>
          </div>
          <p className="present-timer-label">Talk length</p>
          <div className="present-lengths" role="radiogroup" aria-label="Talk length">
            {TALK_LENGTHS.map((minutes) => (
              <button
                key={minutes}
                type="button"
                role="radio"
                aria-checked={timer.lengthMs === minutes * 60_000}
                className="present-length"
                onClick={() => setTimer((t) => ({ ...t, lengthMs: minutes * 60_000 }))}
              >
                {minutes === 0 ? 'None' : `${minutes} min`}
              </button>
            ))}
          </div>
        </div>
      )}

      <div className="present-pad">
        <button type="button" className="present-next" disabled={!ready} onClick={() => send('next')} aria-label="Next slide">
          <span className="present-big-label">Next</span>
          <svg viewBox="0 0 24 24" width="40" height="40" aria-hidden="true">
            <path d="M9 5l7 7-7 7" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
          {flash?.what === 'next' && <span key={flash.id} className="present-ripple" aria-hidden="true" />}
        </button>
        <button type="button" className="present-back" disabled={!ready} onClick={() => send('back')} aria-label="Previous slide">
          <svg viewBox="0 0 24 24" width="30" height="30" aria-hidden="true">
            <path d="M15 5l-7 7 7 7" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
          <span>Back</span>
          {flash?.what === 'back' && <span key={flash.id} className="present-ripple" aria-hidden="true" />}
        </button>
      </div>

      <div className="present-keys">
        <button type="button" disabled={!ready} onClick={() => send('start')}>
          <strong>Start</strong>
          <small>F5</small>
        </button>
        <button type="button" disabled={!ready} onClick={() => send('here')}>
          <strong>From here</strong>
          <small>Shift+F5</small>
        </button>
        <button type="button" disabled={!ready} onClick={() => send('black')}>
          <strong>Black</strong>
          <small>B</small>
        </button>
        <button type="button" disabled={!ready} onClick={() => send('end')}>
          <strong>End</strong>
          <small>Esc</small>
        </button>
      </div>

      {keys.notice && (
        <p key={keys.notice.id} className="present-notice" role="status">
          {noticeText(keys.notice.notice)}
        </p>
      )}
    </div>
  )
}

function useNow(ms: number): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (ms <= 0) return
    const timer = setInterval(() => setNow(Date.now()), ms)
    return () => clearInterval(timer)
  }, [ms])
  return now
}
