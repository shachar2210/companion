import { useEffect, useState, useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import type { KeyboardController } from '../keyboardController'
import { activeProfile, rowItems, versionFor, type ActiveProfile, type RowItem, type WorkspacePrefs } from '../profiles'
import { appName } from '../apps'
import { shortcutHint } from '../keyboardUi'
import { KeyboardNotice } from './ActionLibrary'

interface ContextRowProps {
  connection: HostConnection
  keyboard: KeyboardController
  prefs: WorkspacePrefs
  /** The touchpad's area: notices appear over it. */
  padArea: HTMLElement | null
  /** Opens the row's sheet (profile, buttons), optionally at an action that needs keys. */
  onEdit: (actionId?: string) => void
}

interface RowView {
  active: ActiveProfile
  items: RowItem[]
}

/** A finger stays on the row at most this long before it may change again (a lost pointerup). */
const HOLD_LIMIT_MS = 4000

/**
 * The action row above the dock (M1.5): a few actions for the app in front on the PC, or for the
 * profile the user locked, with the profile's name on the left. Buttons act on a tap (click), so a
 * sideways scroll through a long row never runs one, and the row never changes while a finger is on
 * it: an Alt+Tab on the PC can't swap the button under the finger. An app action carries its app, and
 * the PC presses it only while that app is in front.
 */
export function ContextRow({ connection, keyboard, prefs, padArea, onEdit }: ContextRowProps) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const active = activeProfile(prefs, snapshot.foreground)
  const live: RowView = { active, items: rowItems(prefs, active.profile.id, versionFor(active.profile.app, prefs, snapshot.foreground)) }
  const [held, setHeld] = useState<RowView | null>(null)
  const view = held ?? live
  const keys = snapshot.status.kind === 'ready' && connection.keyboardEnabled
  const appActions = keys && connection.contextEnabled

  // Released after the click that ends the touch, so the tap still hits the button it started on.
  useEffect(() => {
    if (held === null) return
    let timer: ReturnType<typeof setTimeout> | null = null
    const release = () => {
      timer ??= setTimeout(() => setHeld(null), 0)
    }
    const limit = setTimeout(() => setHeld(null), HOLD_LIMIT_MS)
    window.addEventListener('pointerup', release)
    window.addEventListener('pointercancel', release)
    return () => {
      window.removeEventListener('pointerup', release)
      window.removeEventListener('pointercancel', release)
      if (timer !== null) clearTimeout(timer)
      clearTimeout(limit)
    }
  }, [held])

  const { profile, locked, away } = view.active
  const chipName = profile.id === 'ableton' ? 'Live' : profile.name
  const mode = locked ? 'Locked' : 'Auto'
  const run = (item: RowItem) => {
    if (item.action === null) {
      onEdit(item.id) // Needs the user's keys first.
      return
    }
    keyboard.runAction(item.action, item.app)
  }

  return (
    <nav className="context-row" aria-label="Actions for the app in front" data-away={away || undefined}>
      <button
        type="button"
        className="profile-chip"
        data-locked={locked || undefined}
        aria-label={`Profile ${profile.name}, ${locked ? 'locked' : 'automatic'}. Change or edit`}
        onClick={() => onEdit()}
      >
        <span className="profile-chip-name">{chipName}</span>
        <span className="profile-chip-mode">
          {locked && (
            <svg viewBox="0 0 24 24" width="10" height="10" aria-hidden="true">
              <path fill="currentColor" d="M12 2a5 5 0 0 1 5 5v3h.5A2.5 2.5 0 0 1 20 12.5v7a2.5 2.5 0 0 1-2.5 2.5h-11A2.5 2.5 0 0 1 4 19.5v-7A2.5 2.5 0 0 1 6.5 10H7V7a5 5 0 0 1 5-5zm0 2a3 3 0 0 0-3 3v3h6V7a3 3 0 0 0-3-3z" />
            </svg>
          )}
          {mode}
        </span>
      </button>
      <div className="context-row-items" onPointerDown={() => setHeld(view)}>
        {view.items.map((item) => {
          const needsKeys = item.action === null
          const hint = item.action ? shortcutHint(item.action) : null
          const name = `${item.entry.label}${hint ? `, ${hint}` : ''}${needsKeys ? ', needs a key: set it up' : ''}${item.app && away ? `, only while ${appName(item.app)} is in front` : ''}`
          return (
            <button
              key={item.id}
              type="button"
              className="row-action"
              data-app={item.app}
              data-needs-keys={needsKeys || undefined}
              aria-label={name}
              disabled={!needsKeys && (!keys || (item.app !== undefined && !appActions))}
              onClick={() => run(item)}
            >
              {item.label}
            </button>
          )
        })}
        {view.items.length === 0 && (
          <button type="button" className="row-action row-empty" onClick={() => onEdit()}>
            Add actions
          </button>
        )}
      </div>
      <KeyboardNotice keyboard={keyboard} padArea={padArea} />
    </nav>
  )
}
