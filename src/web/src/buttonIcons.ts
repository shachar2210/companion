// The buttons' icons (M2.5): line icons shared with the PC (src/shared/buttons/icons-v1.json), drawn in white on the button's
// color, the same here as in Companion's window on the PC. The PC names one by its id; this page draws only icons from this
// set, never an outline or markup the PC sends.

import iconSet from '../../shared/buttons/icons-v1.json'
import type { ButtonKind } from './protocol'

export interface ButtonIconDef {
  id: string
  /** Its name for people (the PC's editor shows it). */
  name: string
  /** An SVG path on a BUTTON_ICON_GRID grid. */
  path: string
}

export const BUTTON_ICONS: ReadonlyMap<string, ButtonIconDef> = new Map(iconSet.icons.map((icon) => [icon.id, icon]))
/** The icon a button of each kind shows when the owner chose none (and an app has no icon of its own). */
export const BUTTON_ICON_DEFAULTS = iconSet.defaults as Readonly<Record<ButtonKind, string>>
export const BUTTON_ICON_GRID = iconSet.grid
export const BUTTON_ICON_STROKE = iconSet.stroke

export function isButtonIcon(id: unknown): id is string {
  return typeof id === 'string' && BUTTON_ICONS.has(id)
}
