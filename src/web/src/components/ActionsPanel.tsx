import { useMemo, useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import type { KeyboardController } from '../keyboardController'
import { MORE_PAGES, actionsUnavailable, availability, type ActionSet } from '../keyboardUi'
import { ActionLibrary, KeyboardNotice, type LibraryPage } from './ActionLibrary'
import { ButtonsGrid } from './ButtonsGrid'
import { NowPlaying } from './NowPlaying'
import { PcPage } from './PcPage'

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
  /** M2.5: opens the presentation remote over the app. */
  onPresent: () => void
}

/**
 * Actions (M1.3), from touchpad mode without opening the keyboard: the quick actions first, then (M2.5) the owner's own
 * buttons, Now Playing and the PC (the presentation remote and power), then the complete key library. Keys run through the
 * keyboard controller, so answers and refusals work as in keyboard mode, and they need the keyboard feature (HTTPS).
 * Moving text to or from this phone is Transfer's job (M1.4 keeps the two apart).
 */
export function ActionsPanel({ connection, keyboard, padArea, page, onPresent }: ActionsPanelProps) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const status = snapshot.status
  const ready = status.kind === 'ready'
  const features = ready ? status.features : []
  const problem = actionsUnavailable(availability(ready, ready && status.secure, features.includes('keyboard')))
  const buttons = features.includes('buttons')
  const media = features.includes('media')
  const pages = useMemo<readonly LibraryPage[]>(() => {
    const [shortcuts, keys, functionKeys, mediaKeys] = MORE_PAGES
    return [
      { id: page.id, label: page.label, columns: 3, items: page.items },
      ...(buttons ? [{ id: 'buttons', label: 'Buttons', content: () => <ButtonsGrid connection={connection} /> }] : []),
      media ? { id: 'media', label: 'Media', content: () => <NowPlaying connection={connection} keyboard={keyboard} keysDisabled={problem !== null} /> } : mediaKeys!,
      { id: 'pc', label: 'PC', content: () => <PcPage connection={connection} onPresent={onPresent} presentDisabled={problem !== null} /> },
      shortcuts!,
      keys!,
      functionKeys!,
    ]
  }, [page, buttons, media, connection, keyboard, problem, onPresent])
  return (
    <section className="actions-panel" aria-label="Actions" data-disabled={problem ? true : undefined}>
      {problem && <p className="actions-note">{problem}</p>}
      <ActionLibrary keyboard={keyboard} disabled={problem !== null} quick={page} pages={pages} />
      <KeyboardNotice keyboard={keyboard} padArea={padArea} />
    </section>
  )
}
