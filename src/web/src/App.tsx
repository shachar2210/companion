import { Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react'
import { flushSync } from 'react-dom'
import { ButtonBar } from './components/ButtonBar'
import { ConnectionPanel } from './components/ConnectionPanel'
import { KeyboardPanel } from './components/KeyboardPanel'
import { SettingsSheet } from './components/SettingsSheet'
import { StatusBar } from './components/StatusBar'
import { Touchpad, type TouchpadActions } from './components/Touchpad'
import { TransferSheet, type TransferTab } from './components/TransferSheet'
import type { HostConnection } from './connection'
import { startFrameMonitor, type Diagnostics } from './diagnostics'
import { KeyboardController, type KeyboardTimers } from './keyboardController'
import { loadSettings, saveSettings, type Settings } from './settings'

// The labs (development only: ?lab for S2, ?lab=layout for S2b) load on demand, so the normal page
// never carries them.
const LabPanel = lazy(() => import('./lab/LabPanel'))
const LayoutLab = lazy(() => import('./lab/LayoutLab'))

const KEYBOARD_TIMERS: KeyboardTimers = {
  now: () => performance.now(),
  setTimeout: (callback, ms) => window.setTimeout(callback, ms),
  clearTimeout: (handle) => window.clearTimeout(handle as number),
}

/**
 * Default layout: status bar, a large touchpad and explicit buttons. The touchpad never moves or
 * resizes when the connection state changes; status is shown in an overlay on top of it. The
 * Transfer panel or keyboard mode takes the buttons' place while open, so the pad stays usable above
 * it; with ?lab, the keyboard lab does, and with ?lab=layout the layout test. While the keyboard's
 * text field has the focus, the whole app is pinned above the iPhone keyboard (useTypingLayout).
 */
export function App({ connection, diagnostics, lab }: { connection: HostConnection; diagnostics: Diagnostics; lab?: 'keyboard' | 'layout' }) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const diagnosticsSnapshot = useSyncExternalStore(diagnostics.subscribe, diagnostics.getSnapshot)
  const [settings, setSettings] = useState<Settings>(loadSettings)
  const [settingsOpen, setSettingsOpen] = useState(false)
  const [transferOpen, setTransferOpen] = useState(false)
  const [transferTab, setTransferTab] = useState<TransferTab>('from-pc')
  // Text for the PC survives closing the panel, but lives only in memory: never stored.
  const [draft, setDraft] = useState('')
  const [dragLocked, setDragLocked] = useState(false)
  const dragLockedRef = useRef(dragLocked)
  const ready = snapshot.status.kind === 'ready'
  const [keyboardOpen, setKeyboardOpen] = useState(false)
  const keyboardOpenRef = useRef(keyboardOpen)
  const composeField = useRef<HTMLTextAreaElement | null>(null)
  const [padArea, setPadArea] = useState<HTMLElement | null>(null)
  const keyboard = useMemo(() => new KeyboardController(connection, KEYBOARD_TIMERS), [connection])

  useEffect(() => {
    dragLockedRef.current = dragLocked
    keyboardOpenRef.current = keyboardOpen
  })

  useEffect(() => () => keyboard.dispose(), [keyboard])

  // Without the keyboard (disconnected, a new session), nothing stays pending, held or latched.
  useEffect(() => {
    keyboard.connectionChanged()
  }, [keyboard, snapshot.status])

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
        // A click can move the PC's caret: the keyboard's line starts over.
        if (keyboardOpenRef.current) keyboard.padClick()
        if (fingers === 2) connection.click('right')
        else if (dragLockedRef.current) changeDragLock(false)
        else for (let i = 0; i < count; i++) connection.click('left')
      },
      // A tap-drag that starts while drag lock holds the button takes over that hold.
      dragStart: (dx, dy) => {
        if (keyboardOpenRef.current) keyboard.padClick()
        if (dragLockedRef.current) setDragLocked(false)
        else connection.dragStart(dx, dy)
      },
      // If drag lock was switched on mid-drag, it owns the button now.
      dragEnd: () => {
        if (!dragLockedRef.current) connection.button('left', 'up')
      },
    }),
    [connection, changeDragLock, keyboard],
  )

  // Losing focus (incoming call, Control Center, app switch) ends any held button.
  useEffect(() => {
    const onBlur = () => {
      connection.releaseAll()
      keyboard.released()
      setDragLocked(false)
    }
    window.addEventListener('blur', onBlur)
    return () => window.removeEventListener('blur', onBlur)
  }, [connection, keyboard])

  const closeKeyboard = () => {
    keyboard.close()
    composeField.current?.blur()
    setKeyboardOpen(false)
  }

  // Keyboard mode replaces the mouse buttons, so it ends a drag lock first, like Transfer. The panel
  // renders synchronously, so the text field can take the focus within this tap: iOS opens its
  // keyboard only for a focus that comes from the user's own tap.
  const openKeyboard = () => {
    if (dragLockedRef.current) changeDragLock(false)
    flushSync(() => {
      setTransferOpen(false)
      setKeyboardOpen(true)
    })
    composeField.current?.focus()
  }

  // The panel replaces the mouse buttons, so it ends a drag lock first rather than leave Left held.
  const toggleTransfer = () => {
    if (!transferOpen && dragLockedRef.current) changeDragLock(false)
    if (!transferOpen && keyboardOpen) closeKeyboard()
    setTransferOpen(!transferOpen)
  }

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
        transferOpen={transferOpen}
        onToggleTransfer={lab ? undefined : toggleTransfer}
        keyboardOpen={keyboardOpen}
        onToggleKeyboard={lab ? undefined : () => (keyboardOpen ? closeKeyboard() : openKeyboard())}
        onOpenSettings={() => setSettingsOpen(true)}
      />
      <main className="pad-area" ref={setPadArea}>
        <Touchpad connection={connection} diagnostics={diagnostics} settings={settings} actions={touchpadActions} />
        <ConnectionPanel snapshot={snapshot} connection={connection} />
      </main>
      {lab ? (
        <Suspense fallback={null}>{lab === 'layout' ? <LayoutLab connection={connection} /> : <LabPanel connection={connection} />}</Suspense>
      ) : keyboardOpen ? (
        <KeyboardPanel connection={connection} keyboard={keyboard} padArea={padArea} fieldRef={composeField} onDone={closeKeyboard} />
      ) : transferOpen ? (
        <TransferSheet
          connection={connection}
          tab={transferTab}
          onTabChange={setTransferTab}
          draft={draft}
          onDraftChange={setDraft}
          onClose={() => setTransferOpen(false)}
        />
      ) : (
        <ButtonBar connection={connection} enabled={ready} dragLocked={dragLocked} onDragLockChange={changeDragLock} />
      )}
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
