import { Suspense, lazy, useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react'
import { flushSync } from 'react-dom'
import { ActionsPanel } from './components/ActionsPanel'
import { ButtonBar } from './components/ButtonBar'
import { ConnectionPanel } from './components/ConnectionPanel'
import { ContextRow } from './components/ContextRow'
import { Dock, type PanelKind } from './components/Dock'
import { DropOverlay } from './components/DropOverlay'
import { KeyboardPanel } from './components/KeyboardPanel'
import { RowSheet } from './components/RowSheet'
import { ScreenPreview } from './components/ScreenPreview'
import { Presentation } from './components/Presentation'
import { SettingsSheet } from './components/SettingsSheet'
import { StatusBar } from './components/StatusBar'
import { Touchpad, type TouchpadActions } from './components/Touchpad'
import { TransferSheet, type TransferTab } from './components/TransferSheet'
import type { HostConnection } from './connection'
import { startFrameMonitor, type Diagnostics } from './diagnostics'
import { filesOfDrop, isFileDrag } from './drop'
import { KeyboardController, type KeyboardTimers } from './keyboardController'
import { quickActions } from './keyboardUi'
import { activeProfile, loadPrefs, profilePage, rememberVersion, savePrefs, versionFor, type WorkspacePrefs } from './profiles'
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
 * Touchpad first (M1.3): a calm status bar, the large touchpad, and the dock (Keyboard, Transfer,
 * Actions, and the mouse buttons as a compact group). The touchpad never moves or resizes when the
 * connection state changes; status is shown in an overlay on top of it. One panel at a time takes the
 * space between the touchpad and the dock, so the pad stays usable above it and every mode stays one
 * tap away. With ?lab, the keyboard lab takes that space instead, and with ?lab=layout the layout
 * test. While the keyboard is open the whole app is pinned above it (useTypingLayout).
 */
export function App({ connection, diagnostics, lab }: { connection: HostConnection; diagnostics: Diagnostics; lab?: 'keyboard' | 'layout' }) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const diagnosticsSnapshot = useSyncExternalStore(diagnostics.subscribe, diagnostics.getSnapshot)
  const [settings, setSettings] = useState<Settings>(loadSettings)
  const [settingsOpen, setSettingsOpen] = useState(false)
  // The action row's profiles and the user's changes (M1.5): kept on this phone, restored on the next launch.
  const [workspace, setWorkspace] = useState<WorkspacePrefs>(loadPrefs)
  const [rowSheet, setRowSheet] = useState<{ focus?: string } | null>(null)
  const [panel, setPanel] = useState<PanelKind | null>(null)
  const [transferTab, setTransferTab] = useState<TransferTab>('from-pc')
  // Text for the PC survives closing the panel, but lives only in memory: never stored.
  const [draft, setDraft] = useState('')
  const [dragLocked, setDragLocked] = useState(false)
  const dragLockedRef = useRef(dragLocked)
  const ready = snapshot.status.kind === 'ready'
  const keyboardOpen = panel === 'keyboard'
  const keyboardOpenRef = useRef(keyboardOpen)
  const composeField = useRef<HTMLTextAreaElement | null>(null)
  const [padArea, setPadArea] = useState<HTMLElement | null>(null)
  // Keyboard mode's palette takes the top of the pad area while it is open; the touchpad keeps the rest.
  const [paletteOpen, setPaletteOpen] = useState(false)
  // Screen Preview (M2.1): over the whole app while open; the touchpad and panels stay as they were underneath.
  const [screenOpen, setScreenOpen] = useState(false)
  // M2.5: the presentation remote, over the whole app like Screen Preview.
  const [presenting, setPresenting] = useState(false)
  // M2.3: photos dragged over the app (from the Photos app): the drop area shows until they land or leave.
  const [dropping, setDropping] = useState(false)
  // M2.4: something new from the PC opens Transfer › From PC, unless the owner is busy elsewhere (Screen Preview, the
  // keyboard or another panel, a sheet, a held button): then the dock's Transfer button shows it.
  const inbox = useSyncExternalStore(connection.inbox.subscribe, connection.inbox.getSnapshot)
  const [seenOffers, setSeenOffers] = useState(inbox.offers)
  if (inbox.offers !== seenOffers) {
    setSeenOffers(inbox.offers)
    if (!lab && panel === null && !screenOpen && !presenting && !settingsOpen && rowSheet === null && !dragLocked) {
      setTransferTab('from-pc')
      setPanel('transfer')
    }
  }
  const screenOffered = snapshot.status.kind === 'ready' && snapshot.status.features.includes('screen')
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

  const changeWorkspace = useCallback((next: WorkspacePrefs) => {
    setWorkspace(next)
    savePrefs(next)
  }, [])

  // Ableton Live's version decides some of its keys; remember it for a locked row while Live is in the background.
  const workspaceRef = useRef(workspace)
  useEffect(() => {
    workspaceRef.current = workspace
  })
  useEffect(
    () =>
      connection.subscribe(() => {
        const next = rememberVersion(workspaceRef.current, connection.getSnapshot().foreground)
        if (next !== workspaceRef.current) changeWorkspace(next)
      }),
    [connection, changeWorkspace],
  )

  const active = activeProfile(workspace, snapshot.foreground)
  const appPage = profilePage(workspace, active.profile, versionFor(active.profile.app, workspace, snapshot.foreground))
  const actionsPage = useMemo(() => appPage ?? quickActions(), [appPage])
  // The row needs the keyboard, which only HTTPS has: over the development transport it never shows.
  const showRow = !lab && panel === null && workspace.row && location.protocol === 'https:'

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

  // Screen Preview never asks for pictures while the app is in the background: Auto Refresh stops at once. And the PC
  // hears the app is away, so what the owner sends from it waits and notifies the phone rather than arriving unseen.
  useEffect(() => {
    const onHidden = () => {
      const hidden = document.visibilityState === 'hidden'
      if (hidden) connection.screen.pageHidden()
      connection.inbox.setAway(hidden)
    }
    const onPageHide = () => connection.screen.pageHidden()
    connection.inbox.setAway(document.visibilityState === 'hidden')
    document.addEventListener('visibilitychange', onHidden)
    window.addEventListener('pagehide', onPageHide)
    return () => {
      document.removeEventListener('visibilitychange', onHidden)
      window.removeEventListener('pagehide', onPageHide)
    }
  }, [connection])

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

  // Leaving keyboard mode releases what it held and latched, and hides the iPhone keyboard.
  const leaveKeyboard = () => {
    keyboard.close()
    composeField.current?.blur()
  }

  const closePanel = () => {
    if (panel === 'keyboard') leaveKeyboard()
    setPanel(null)
  }

  /**
   * Opens a panel, or closes it when it is the one open. A panel may take the large mouse buttons'
   * place, so it ends a drag lock first rather than leave Left held. Keyboard mode renders
   * synchronously, so the text field takes the focus within this tap: iOS opens its keyboard only for
   * a focus that comes from the user's own tap.
   */
  const togglePanel = (next: PanelKind) => {
    if (panel === next) {
      closePanel()
      return
    }
    if (dragLockedRef.current) changeDragLock(false)
    if (panel === 'keyboard') leaveKeyboard()
    if (next !== 'keyboard') {
      setPanel(next)
      return
    }
    flushSync(() => setPanel('keyboard'))
    composeField.current?.focus()
  }

  /** Opens Screen Preview. Like a panel, it ends a drag lock and leaves keyboard mode first: nothing stays held under it. */
  const openScreen = () => {
    if (dragLockedRef.current) changeDragLock(false)
    if (panel === 'keyboard') {
      leaveKeyboard()
      setPanel(null)
    }
    connection.screen.open()
    setScreenOpen(true)
  }

  const closeScreen = () => {
    connection.screen.close()
    setScreenOpen(false)
  }

  /** M2.5: the presentation remote. Like Screen Preview, nothing stays held under it. */
  const openPresentation = useCallback(() => {
    if (dragLockedRef.current) changeDragLock(false)
    if (keyboardOpenRef.current) {
      keyboard.close()
      composeField.current?.blur()
    }
    setPanel(null)
    setPresenting(true)
  }, [changeDragLock, keyboard])

  // M2.3: photos dropped on the app are sent like chosen ones, and the Transfer panel's Photos tab shows them going.
  // Kept in a ref so the window's listeners stay registered once, whatever the panels do.
  const showPhotosRef = useRef<() => void>(() => undefined)
  useEffect(() => {
    showPhotosRef.current = () => {
      if (dragLockedRef.current) changeDragLock(false)
      if (screenOpen) {
        connection.screen.close()
        setScreenOpen(false)
      }
      if (panel === 'keyboard') leaveKeyboard()
      // Whatever sheet was open, the photos on their way are what the owner wants to see now.
      setSettingsOpen(false)
      setRowSheet(null)
      setTransferTab('photos')
      setPanel('transfer')
    }
  })

  useEffect(() => {
    if (lab) return
    let depth = 0
    let watchdog: number | undefined
    const reset = () => {
      depth = 0
      window.clearTimeout(watchdog)
      setDropping(false)
    }
    // A drag that leaves without a dragleave (it happens on iOS) still lets go of the drop area.
    const keepAlive = () => {
      window.clearTimeout(watchdog)
      watchdog = window.setTimeout(reset, 1500)
    }
    const enter = (event: DragEvent) => {
      if (!isFileDrag(event.dataTransfer)) return
      event.preventDefault()
      depth += 1
      keepAlive()
      setDropping(true)
    }
    const over = (event: DragEvent) => {
      if (!isFileDrag(event.dataTransfer)) return
      event.preventDefault() // Without this the browser refuses the drop.
      if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy'
      keepAlive()
      setDropping(true)
    }
    const leave = (event: DragEvent) => {
      if (!isFileDrag(event.dataTransfer)) return
      depth = Math.max(0, depth - 1)
      if (depth === 0) reset()
    }
    const drop = (event: DragEvent) => {
      reset()
      // Text dropped into a text field stays the browser's to handle; files are photos for the PC.
      if (!isFileDrag(event.dataTransfer)) return
      // Never let the browser open a dropped photo (or any file) in place of the app.
      event.preventDefault()
      const files = filesOfDrop(event.dataTransfer)
      if (files.length === 0) return
      connection.photos.choose(files)
      showPhotosRef.current()
    }
    window.addEventListener('dragenter', enter)
    window.addEventListener('dragover', over)
    window.addEventListener('dragleave', leave)
    window.addEventListener('drop', drop)
    window.addEventListener('dragend', reset)
    return () => {
      window.clearTimeout(watchdog)
      window.removeEventListener('dragenter', enter)
      window.removeEventListener('dragover', over)
      window.removeEventListener('dragleave', leave)
      window.removeEventListener('drop', drop)
      window.removeEventListener('dragend', reset)
    }
  }, [connection, lab])

  const changeSettings = (next: Settings) => {
    setSettings(next)
    saveSettings(next)
  }

  return (
    <div className="app" data-panel={panel ?? undefined}>
      <StatusBar
        snapshot={snapshot}
        showLatency={settings.latencyInStatusBar}
        diagnosticEvents={settings.diagnostics ? diagnosticsSnapshot.total : null}
        onOpenSettings={() => setSettingsOpen(true)}
        onOpenScreen={screenOffered && !lab ? openScreen : null}
      />
      <main className="pad-area" ref={setPadArea} data-palette={paletteOpen ? 'open' : undefined}>
        <Touchpad connection={connection} diagnostics={diagnostics} settings={settings} actions={touchpadActions} />
        <ConnectionPanel snapshot={snapshot} connection={connection} />
      </main>
      {lab ? (
        <Suspense fallback={null}>{lab === 'layout' ? <LayoutLab connection={connection} /> : <LabPanel connection={connection} />}</Suspense>
      ) : panel === 'keyboard' ? (
        <KeyboardPanel connection={connection} keyboard={keyboard} padArea={padArea} fieldRef={composeField} onDone={closePanel} appPage={appPage} onPaletteChange={setPaletteOpen} />
      ) : panel === 'transfer' ? (
        <TransferSheet
          connection={connection}
          tab={transferTab}
          onTabChange={setTransferTab}
          draft={draft}
          onDraftChange={setDraft}
          onClose={closePanel}
        />
      ) : panel === 'actions' ? (
        <ActionsPanel connection={connection} keyboard={keyboard} padArea={padArea} page={actionsPage} onPresent={openPresentation} />
      ) : settings.mouseButtons === 'large' ? (
        <ButtonBar connection={connection} enabled={ready} dragLocked={dragLocked} onDragLockChange={changeDragLock} />
      ) : null}
      {showRow && <ContextRow connection={connection} keyboard={keyboard} prefs={workspace} padArea={padArea} onEdit={(focus) => setRowSheet(focus ? { focus } : {})} />}
      {!lab && (
        <Dock
          panel={panel}
          onToggle={togglePanel}
          connection={connection}
          ready={ready}
          mouseButtons={settings.mouseButtons}
          dragLocked={dragLocked}
          onDragLockChange={changeDragLock}
        />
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
          workspace={workspace}
          onWorkspaceChange={changeWorkspace}
          onEditRow={() => {
            setSettingsOpen(false)
            setRowSheet({})
          }}
        />
      )}
      {screenOpen && (
        <ScreenPreview
          connection={connection}
          snapshot={snapshot}
          onClose={closeScreen}
          settings={settings}
          onSettingsChange={changeSettings}
          diagnostics={diagnostics}
          touchpadActions={touchpadActions}
        />
      )}
      {presenting && <Presentation connection={connection} keyboard={keyboard} onClose={() => setPresenting(false)} />}
      {rowSheet && <RowSheet prefs={workspace} foreground={snapshot.foreground} focus={rowSheet.focus} onChange={changeWorkspace} onClose={() => setRowSheet(null)} />}
      {dropping && <DropOverlay />}
    </div>
  )
}
