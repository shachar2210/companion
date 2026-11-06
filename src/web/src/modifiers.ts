// Modifiers for the next key (keyboard mode's palette): tap Ctrl, Alt, Shift or Win to arm it, and the next
// key (pressed in the palette or typed on the iPhone keyboard) goes out with it as one atomic chord; then
// every armed modifier ends. Tap again to disarm. There is no lock and no long press: nothing is ever held
// down on the PC because of these (holding a modifier is input.key_hold, a separate, explicit act).
//
// Before, on the key strip, a quick double tap locked a modifier and a long press held it on the PC; real-iPhone use found
// both confusing (a long-pressed Win, released alone, opened Start by surprise), so they are gone.

import { MODIFIERS, orderModifiers, type Modifier } from './keys'

export type LatchState = 'off' | 'once'

export type Latches = Readonly<Record<Modifier, LatchState>>

export const NO_LATCHES: Latches = { ctrl: 'off', alt: 'off', shift: 'off', win: 'off' }

export class ModifierLatches {
  private latches: Latches = NO_LATCHES
  private readonly listeners = new Set<() => void>()

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): Latches => this.latches

  /** Off → armed for the next key; armed → off. */
  toggle(modifier: Modifier): void {
    this.set({ ...this.latches, [modifier]: this.latches[modifier] === 'off' ? 'once' : 'off' })
  }

  /** The modifiers armed for the next key, in press order. */
  get active(): Modifier[] {
    return orderModifiers(MODIFIERS.filter((m) => this.latches[m] !== 'off'))
  }

  /** A key went out with the armed modifiers (or a shortcut ran): they all end. */
  consume(): void {
    this.clear()
  }

  /** One modifier off (it is now held on the PC instead). */
  unlatch(modifier: Modifier): void {
    if (this.latches[modifier] === 'off') return
    this.set({ ...this.latches, [modifier]: 'off' })
  }

  /** Everything off: the palette closed, keyboard mode ended, or the session ended. */
  clear(): void {
    if (MODIFIERS.some((m) => this.latches[m] !== 'off')) this.set(NO_LATCHES)
  }

  private set(latches: Latches): void {
    this.latches = latches
    for (const listener of this.listeners) listener()
  }
}
