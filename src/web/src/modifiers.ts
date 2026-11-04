// The key strip's modifier latches (M1.2, Safari-independent): tap a modifier once to apply it to the
// next key only (one-shot), tap it twice quickly to lock it until it is tapped again. The latches
// live on the phone: modifiers go out with each key as one atomic chord, so nothing stays held on
// the PC because of them. (Holding a modifier on the PC is input.key_hold, a separate, explicit act.)

import { MODIFIERS, orderModifiers, type Modifier } from './keys'

export type LatchState = 'off' | 'once' | 'locked'

export type Latches = Readonly<Record<Modifier, LatchState>>

export const NO_LATCHES: Latches = { ctrl: 'off', alt: 'off', shift: 'off', win: 'off' }

/** A second tap within this time locks the modifier, like double-tapping Shift on iOS. */
export const DOUBLE_TAP_MS = 400

export class ModifierLatches {
  private latches: Latches = NO_LATCHES
  private lastTap: { modifier: Modifier; at: number } | null = null
  private readonly listeners = new Set<() => void>()
  private readonly doubleTapMs: number

  constructor(doubleTapMs = DOUBLE_TAP_MS) {
    this.doubleTapMs = doubleTapMs
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): Latches => this.latches

  /** Off → one-shot; one-shot → locked on a quick second tap, otherwise off; locked → off. */
  tap(modifier: Modifier, now: number): void {
    const current = this.latches[modifier]
    const quick = this.lastTap !== null && this.lastTap.modifier === modifier && now - this.lastTap.at <= this.doubleTapMs
    const next: LatchState = current === 'off' ? 'once' : current === 'once' && quick ? 'locked' : 'off'
    this.lastTap = next === 'once' ? { modifier, at: now } : null
    this.set({ ...this.latches, [modifier]: next })
  }

  /** The modifiers that apply to the next key, in press order. */
  get active(): Modifier[] {
    return orderModifiers(MODIFIERS.filter((m) => this.latches[m] !== 'off'))
  }

  /** A key went out with the active modifiers: one-shot ones end, locked ones stay. */
  consume(): void {
    if (!MODIFIERS.some((m) => this.latches[m] === 'once')) return
    const next = { ...this.latches }
    for (const m of MODIFIERS) if (next[m] === 'once') next[m] = 'off'
    this.lastTap = null
    this.set(next)
  }

  /** One modifier off (it is now held on the PC instead). */
  unlatch(modifier: Modifier): void {
    if (this.latches[modifier] === 'off') return
    if (this.lastTap?.modifier === modifier) this.lastTap = null
    this.set({ ...this.latches, [modifier]: 'off' })
  }

  /** Everything off: the session ended, or the keyboard closed. */
  clear(): void {
    this.lastTap = null
    if (MODIFIERS.some((m) => this.latches[m] !== 'off')) this.set(NO_LATCHES)
  }

  private set(latches: Latches): void {
    this.latches = latches
    for (const listener of this.listeners) listener()
  }
}
