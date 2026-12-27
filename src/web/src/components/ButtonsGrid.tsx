import { useSyncExternalStore } from 'react'
import { BUTTON_ICON_GRID, BUTTON_ICON_STROKE, BUTTON_ICONS } from '../buttonIcons'
import { buttonErrorText, type ButtonTile } from '../buttons'
import type { HostConnection } from '../connection'

/**
 * Actions › Buttons (M2.5): the owner's own buttons, made in Companion on the PC: cards with their icon on a chip of their
 * color (or the app's own icon) and their name. A tap presses one on the PC by its id (a tap, not a touch-down: scrolling
 * the grid never presses anything); the card shows that it is on its way, then a tick or why not.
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
          <Glyph icon="grid" size={26} />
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
      <span className="deck-chip" data-image={button.image ? '' : undefined} aria-hidden="true">
        {button.image ? <img src={`data:image/png;base64,${button.image}`} alt="" draggable={false} /> : <Glyph icon={button.icon} size={22} />}
      </span>
      <span className="deck-label">{button.label}</span>
      {button.hint && <small className="deck-hint">{button.hint}</small>}
      {press && <span className="deck-badge" data-state={press} aria-hidden="true" />}
    </button>
  )
}

/** One of the shared icons (buttonIcons.ts), in the current color; nothing for an id this page doesn't have. */
function Glyph({ icon, size }: { icon?: string; size: number }) {
  const def = icon === undefined ? undefined : BUTTON_ICONS.get(icon)
  if (!def) return null
  return (
    <svg viewBox={`0 0 ${BUTTON_ICON_GRID} ${BUTTON_ICON_GRID}`} width={size} height={size}>
      <path d={def.path} fill="none" stroke="currentColor" strokeWidth={BUTTON_ICON_STROKE} strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  )
}
