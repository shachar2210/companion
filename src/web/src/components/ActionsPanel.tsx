import { useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import type { KeyboardController } from '../keyboardController'
import { actionsUnavailable, availability, type ActionSet } from '../keyboardUi'
import { ActionLibrary, KeyboardNotice } from './ActionLibrary'

interface ActionsPanelProps {
  connection: HostConnection
  keyboard: KeyboardController
  /** The touchpad's area: notices appear over it. */
  padArea: HTMLElement | null
  /**
   * The first page: the active profile's app actions (all of them, M1.5), or the general quick actions.
   * The row above the dock holds the user's pick of these; it is hidden while this panel is open.
   */
  page: ActionSet
}

/**
 * Actions (M1.3), from touchpad mode without opening the keyboard: the quick actions first, then the
 * complete library. They run through the keyboard controller, so answers and refusals work as in
 * keyboard mode, and they need the keyboard feature (HTTPS). Every one of them presses keys on the PC;
 * moving text to or from this phone is Transfer's job (M1.4 keeps the two apart: the quick actions
 * show their shortcut, e.g. Copy · Ctrl+C).
 */
export function ActionsPanel({ connection, keyboard, padArea, page }: ActionsPanelProps) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const status = snapshot.status
  const ready = status.kind === 'ready'
  const problem = actionsUnavailable(availability(ready, ready && status.secure, ready && status.features.includes('keyboard')))
  return (
    <section className="actions-panel" aria-label="Actions" data-disabled={problem ? true : undefined}>
      {problem && <p className="actions-note">{problem}</p>}
      <ActionLibrary keyboard={keyboard} disabled={problem !== null} quick={page} />
      <KeyboardNotice keyboard={keyboard} padArea={padArea} />
    </section>
  )
}
