import { useSyncExternalStore } from 'react'
import { buttonErrorText, type ButtonTile } from '../buttons'
import type { HostConnection } from '../connection'

/**
 * Actions › Buttons (M2.5): the owner's own buttons, made in Companion on the PC, as big colored tiles. A tap presses one on
 * the PC by its id (a tap, not a touch-down: scrolling the grid never presses anything); the tile shows that it is on its
 * way, then a tick or why not.
 */
export function ButtonsGrid({ connection }: { connection: HostConnection }) {
  const state = useSyncExternalStore(connection.buttons.subscribe, connection.buttons.getSnapshot)
  if (state.buttons === null) {
    return (
      <div className="deck-grid" aria-busy="true" aria-label="Loading your buttons">
        {[0, 1, 2].map((i) => (
          <div key={i} className="deck-tile deck-skeleton" />
        ))}
      </div>
    )
  }
  if (state.buttons.length === 0) {
    return (
      <div className="deck-empty">
        <div className="deck-empty-mark" aria-hidden="true">
          <svg viewBox="0 0 24 24" width="26" height="26">
            <path fill="currentColor" d="M5 3h5a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2zm9 0h5a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2zM5 12h5a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2zm11.5 0a1 1 0 0 1 1 1v2.5H20a1 1 0 1 1 0 2h-2.5V20a1 1 0 1 1-2 0v-2.5H13a1 1 0 1 1 0-2h2.5V13a1 1 0 0 1 1-1z" />
          </svg>
        </div>
        <p className="deck-empty-title">Make your own buttons</p>
        <p className="deck-empty-text">
          On your PC, open Companion › Buttons: open apps, folders and websites, type text you use often, or press shortcuts. They show up here.
        </p>
      </div>
    )
  }
  const failed = Object.entries(state.presses).find(([, press]) => press.state === 'failed')
  const failedButton = failed ? state.buttons.find((b) => b.id === failed[0]) : undefined
  return (
    <>
      <div className="deck-grid" role="group" aria-label="Your buttons">
        {state.buttons.map((button) => (
          <Tile key={button.id} button={button} press={state.presses[button.id]?.state} onPress={() => connection.buttons.press(button.id)} disabled={!state.available} />
        ))}
      </div>
      <p className="deck-note" role="status">
        {failed && failedButton ? `${failedButton.label}: ${buttonErrorText(failed[1].error)}` : ''}
      </p>
    </>
  )
}

function Tile({ button, press, onPress, disabled }: { button: ButtonTile; press?: 'pending' | 'done' | 'failed'; onPress: () => void; disabled: boolean }) {
  const name = button.hint ? `${button.label}, ${button.hint}` : button.label
  return (
    <button type="button" className="deck-tile" data-color={button.color} data-state={press} aria-label={name} aria-busy={press === 'pending' || undefined} disabled={disabled} onClick={onPress}>
      <span className="deck-icon" aria-hidden="true">
        {button.image ? <img src={`data:image/png;base64,${button.image}`} alt="" draggable={false} /> : <span className="deck-emoji">{button.emoji ?? '•'}</span>}
      </span>
      <span className="deck-label">{button.label}</span>
      {button.hint && <small className="deck-hint">{button.hint}</small>}
      {press && <span className="deck-badge" data-state={press} aria-hidden="true" />}
    </button>
  )
}
