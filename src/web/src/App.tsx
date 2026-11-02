import { useCallback, useEffect, useState, useSyncExternalStore } from 'react'
import { ButtonBar } from './components/ButtonBar'
import { ConnectionPanel } from './components/ConnectionPanel'
import { SettingsSheet } from './components/SettingsSheet'
import { StatusBar } from './components/StatusBar'
import { Touchpad } from './components/Touchpad'
import type { HostConnection } from './connection'
import { loadSettings, saveSettings, type Settings } from './settings'

/**
 * Default layout: status bar, a large touchpad and explicit buttons. The touchpad never moves or
 * resizes when the connection state changes; status is shown in an overlay on top of it.
 */
export function App({ connection }: { connection: HostConnection }) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const [settings, setSettings] = useState<Settings>(loadSettings)
  const [settingsOpen, setSettingsOpen] = useState(false)
  const [dragLocked, setDragLocked] = useState(false)
  const ready = snapshot.status.kind === 'ready'

  // When a session ends the host releases every button; mirror that in the UI so a reconnect
  // never resumes a drag the user did not start again.
  const [wasReady, setWasReady] = useState(ready)
  if (ready !== wasReady) {
    setWasReady(ready)
    if (!ready) setDragLocked(false)
  }

  const changeDragLock = useCallback(
    (locked: boolean) => {
      if (!connection.isReady) return
      connection.button('left', locked ? 'down' : 'up')
      setDragLocked(locked)
    },
    [connection],
  )

  const onTap = useCallback(
    (fingers: 1 | 2) => {
      if (fingers === 2) connection.click('right')
      else if (dragLocked) changeDragLock(false)
      else connection.click('left')
    },
    [connection, dragLocked, changeDragLock],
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
      <StatusBar snapshot={snapshot} showLatency={settings.showLatency} onOpenSettings={() => setSettingsOpen(true)} />
      <main className="pad-area">
        <Touchpad connection={connection} settings={settings} onTap={onTap} />
        <ConnectionPanel snapshot={snapshot} connection={connection} />
      </main>
      <ButtonBar connection={connection} enabled={ready} dragLocked={dragLocked} onDragLockChange={changeDragLock} />
      {settingsOpen && (
        <SettingsSheet
          settings={settings}
          snapshot={snapshot}
          connection={connection}
          onChange={changeSettings}
          onClose={() => setSettingsOpen(false)}
        />
      )}
    </div>
  )
}
