import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react'
import { ButtonBar } from './components/ButtonBar'
import { ConnectionPanel } from './components/ConnectionPanel'
import { SettingsSheet } from './components/SettingsSheet'
import { StatusBar } from './components/StatusBar'
import { Touchpad, type TouchpadActions } from './components/Touchpad'
import type { HostConnection } from './connection'
import { startFrameMonitor, type Diagnostics } from './diagnostics'
import { loadSettings, saveSettings, type Settings } from './settings'

/**
 * Default layout: status bar, a large touchpad and explicit buttons. The touchpad never moves or
 * resizes when the connection state changes; status is shown in an overlay on top of it.
 */
export function App({ connection, diagnostics }: { connection: HostConnection; diagnostics: Diagnostics }) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const diagnosticsSnapshot = useSyncExternalStore(diagnostics.subscribe, diagnostics.getSnapshot)
  const [settings, setSettings] = useState<Settings>(loadSettings)
  const [settingsOpen, setSettingsOpen] = useState(false)
  const [dragLocked, setDragLocked] = useState(false)
  const dragLockedRef = useRef(dragLocked)
  const ready = snapshot.status.kind === 'ready'

  useEffect(() => {
    dragLockedRef.current = dragLocked
  })

  // When a session ends the host releases every button; mirror that in the UI so a reconnect
  // never resumes a drag the user did not start again.
  const [wasReady, setWasReady] = useState(ready)
  if (ready !== wasReady) {
    setWasReady(ready)
    if (!ready) setDragLocked(false)
  }

  useEffect(() => {
    connection.setDiagnostics(settings.diagnostics)
    return settings.diagnostics ? startFrameMonitor(diagnostics) : undefined
  }, [connection, diagnostics, settings.diagnostics])

  const changeDragLock = useCallback(
    (locked: boolean) => {
      if (!connection.isReady) return
      connection.button('left', locked ? 'down' : 'up')
      setDragLocked(locked)
    },
    [connection],
  )

  const touchpadActions = useMemo<TouchpadActions>(
    () => ({
      tap: (fingers, count) => {
        if (fingers === 2) connection.click('right')
        else if (dragLockedRef.current) changeDragLock(false)
        else for (let i = 0; i < count; i++) connection.click('left')
      },
      // A tap-drag that starts while drag lock holds the button takes over that hold.
      dragStart: (dx, dy) => {
        if (dragLockedRef.current) setDragLocked(false)
        else connection.dragStart(dx, dy)
      },
      // If drag lock was switched on mid-drag, it owns the button now.
      dragEnd: () => {
        if (!dragLockedRef.current) connection.button('left', 'up')
      },
    }),
    [connection, changeDragLock],
  )

  // Losing focus (incoming call, Control Center, app switch) ends any held button.
  useEffect(() => {
    const onBlur = () => {
      connection.releaseAll()
      setDragLocked(false)
    }
    window.addEventListener('blur', onBlur)
    return () => window.removeEventListener('blur', onBlur)
  }, [connection])

  const changeSettings = (next: Settings) => {
    setSettings(next)
    saveSettings(next)
  }

  return (
    <div className="app">
      <StatusBar
        snapshot={snapshot}
        showLatency={settings.showLatency}
        diagnosticEvents={settings.diagnostics ? diagnosticsSnapshot.total : null}
        onOpenSettings={() => setSettingsOpen(true)}
      />
      <main className="pad-area">
        <Touchpad connection={connection} diagnostics={diagnostics} settings={settings} actions={touchpadActions} />
        <ConnectionPanel snapshot={snapshot} connection={connection} />
      </main>
      <ButtonBar connection={connection} enabled={ready} dragLocked={dragLocked} onDragLockChange={changeDragLock} />
      {settingsOpen && (
        <SettingsSheet
          settings={settings}
          snapshot={snapshot}
          diagnostics={diagnostics}
          diagnosticsSnapshot={diagnosticsSnapshot}
          connection={connection}
          onChange={changeSettings}
          onClose={() => setSettingsOpen(false)}
        />
      )}
    </div>
  )
}
