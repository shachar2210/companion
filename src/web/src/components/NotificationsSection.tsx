import { useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import { pushWords } from '../fileWords'

/**
 * M2.4: Settings › Notifications. Turning them on happens straight from the tap (iOS asks for permission only then); the
 * PC keeps this device's subscription and notifies it when something waits for it. A test notification comes after a few
 * seconds, so the owner can lock the phone first.
 */
export function NotificationsSection({ connection }: { connection: HostConnection }) {
  const push = useSyncExternalStore(connection.push.subscribe, connection.push.getSnapshot)
  const [line, tone] = pushWords(push)
  const canChange = push.support === 'supported' && push.available && push.permission !== 'denied'

  return (
    <>
      <h3 className="sheet-section">Notifications</h3>
      <p className="sheet-note" data-tone={tone === 'bad' || tone === 'warn' ? 'warn' : undefined}>
        {line}
      </p>
      {canChange && (
        <div className="sheet-buttons">
          {push.on ? (
            <>
              <button type="button" className="sheet-button" disabled={push.busy || !connection.push.canTest} onClick={() => connection.push.test()}>
                Send a test
              </button>
              <button type="button" className="sheet-button" disabled={push.busy} onClick={() => void connection.push.turnOff()}>
                Turn off
              </button>
            </>
          ) : (
            <button type="button" className="sheet-button primary" disabled={push.busy} onClick={() => void connection.push.turnOn()}>
              {push.busy ? 'Turning on…' : 'Turn on notifications'}
            </button>
          )}
        </div>
      )}
      {push.on && push.testAt !== null && <p className="sheet-note">A test notification comes a few seconds after you ask: lock the iPhone to see it arrive.</p>}
    </>
  )
}
