// The owner's buttons (M2.5): made and kept on the PC, pressed from here by their id. Pure logic, no React: the list the PC
// sends, each press and its answer. A press never carries what the button does (an app, a folder, a site, a text, keys):
// the PC keeps that. See docs/buttons.md and the `buttons` section of the protocol fixtures.

import { BUTTON_ICON_DEFAULTS } from './buttonIcons'
import { BUTTON_COLORS, BUTTON_KINDS, type ButtonColor, type ButtonInfo, type ButtonKind, type ClientMessage, type HostMessage } from './protocol'

/** How long a press may take before the phone says it got no answer (opening a big app can take a moment). */
export const BUTTON_ANSWER_TIMEOUT_MS = 15000
/** How long a tile shows that its press worked (or why it didn't) before it looks as usual again. */
export const BUTTON_RESULT_MS = 1800

export interface ButtonPress {
  req: number
  state: 'pending' | 'done' | 'failed'
  /** Why it didn't work: a code from the PC, or 'no_answer' / 'disconnected'. */
  error?: string
}

/** A button as the page shows it: the PC's words, with a kind and color this page knows, and an icon or the app's own. */
export interface ButtonTile extends ButtonInfo {
  kind: ButtonKind
  color: ButtonColor
}

export interface ButtonsSnapshot {
  /** A session is ready and the PC offers buttons. */
  available: boolean
  /** The owner's buttons; null until the PC said (or without the feature). */
  buttons: readonly ButtonTile[] | null
  /** The latest press of each button, by id. */
  presses: Readonly<Record<string, ButtonPress>>
}

export interface ButtonsPort {
  send(message: ClientMessage): void
}

export interface ButtonsTimers {
  setTimeout(callback: () => void, ms: number): unknown
  clearTimeout(handle: unknown): void
}

const BROWSER_TIMERS: ButtonsTimers = {
  setTimeout: (callback, ms) => setTimeout(callback, ms),
  clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
}

type ButtonsHostMessage = Extract<HostMessage, { type: 'buttons.state' | 'buttons.result' }>

/** A kind or color from a newer PC that this page doesn't know reads as the plainest one; no icon at all, as the kind's. */
export function tile(button: ButtonInfo): ButtonTile {
  const kind: ButtonKind = (BUTTON_KINDS as readonly string[]).includes(button.kind) ? (button.kind as ButtonKind) : 'app'
  return {
    ...button,
    kind,
    color: (BUTTON_COLORS as readonly string[]).includes(button.color) ? (button.color as ButtonColor) : 'gray',
    ...(button.icon === undefined && button.image === undefined && { icon: BUTTON_ICON_DEFAULTS[kind] }),
  }
}

export class ButtonsClient {
  private readonly port: ButtonsPort
  private readonly timers: ButtonsTimers
  private readonly listeners = new Set<() => void>()
  private readonly timeouts = new Map<string, unknown>()
  private snapshot: ButtonsSnapshot = { available: false, buttons: null, presses: {} }
  private req = 0

  constructor(port: ButtonsPort, timers: ButtonsTimers = BROWSER_TIMERS) {
    this.port = port
    this.timers = timers
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): ButtonsSnapshot => this.snapshot

  sessionStarted(features: readonly string[]): void {
    this.clearTimers()
    this.update({ available: features.includes('buttons'), buttons: null, presses: {} })
  }

  sessionEnded(): void {
    // A press still on its way may or may not have happened: say so, never guess.
    const presses = Object.fromEntries(
      Object.entries(this.snapshot.presses).map(([id, press]) => [id, press.state === 'pending' ? { ...press, state: 'failed' as const, error: 'disconnected' } : press]),
    )
    this.clearTimers()
    this.update({ available: false, presses })
  }

  handle(message: ButtonsHostMessage): void {
    if (message.type === 'buttons.state') {
      const ids = new Set(message.buttons.map((b) => b.id))
      // Presses of buttons the owner removed are forgotten with them.
      const presses = Object.fromEntries(Object.entries(this.snapshot.presses).filter(([id]) => ids.has(id)))
      this.update({ buttons: message.buttons.map(tile), presses })
      return
    }
    const press = this.snapshot.presses[message.id]
    if (!press || press.req !== message.req) return // An answer to an older press: the tile already moved on.
    this.finish(message.id, message.ok ? { req: press.req, state: 'done' } : { req: press.req, state: 'failed', error: message.error ?? 'failed' })
  }

  /** Presses button `id` on the PC; false when it can't be pressed now (not connected, no such button, already pressing). */
  press(id: string): boolean {
    if (!this.snapshot.available || !this.snapshot.buttons?.some((b) => b.id === id)) return false
    if (this.snapshot.presses[id]?.state === 'pending') return false
    const req = ++this.req
    this.port.send({ type: 'buttons.run', id, req })
    this.update({ presses: { ...this.snapshot.presses, [id]: { req, state: 'pending' } } })
    this.restartTimer(id, BUTTON_ANSWER_TIMEOUT_MS, () => {
      const current = this.snapshot.presses[id]
      if (current?.req === req && current.state === 'pending') this.finish(id, { req, state: 'failed', error: 'no_answer' })
    })
    return true
  }

  private finish(id: string, press: ButtonPress): void {
    this.update({ presses: { ...this.snapshot.presses, [id]: press } })
    // The tile shows what happened for a moment, then looks as usual again.
    this.restartTimer(id, BUTTON_RESULT_MS, () => {
      if (this.snapshot.presses[id]?.req !== press.req) return
      const presses = { ...this.snapshot.presses }
      delete presses[id]
      this.update({ presses })
    })
  }

  private restartTimer(id: string, ms: number, callback: () => void): void {
    const old = this.timeouts.get(id)
    if (old !== undefined) this.timers.clearTimeout(old)
    this.timeouts.set(
      id,
      this.timers.setTimeout(() => {
        this.timeouts.delete(id)
        callback()
      }, ms),
    )
  }

  private clearTimers(): void {
    for (const handle of this.timeouts.values()) this.timers.clearTimeout(handle)
    this.timeouts.clear()
  }

  private update(partial: Partial<ButtonsSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}

/** Why a press didn't work, in this phone's words (never the PC's). */
export function buttonErrorText(error: string | undefined): string {
  switch (error) {
    case 'missing':
      return 'It isn’t on the PC any more. Edit the button in Companion on your PC.'
    case 'unknown':
      return 'That button was changed on the PC.'
    case 'busy':
      return 'Still typing the last one.'
    case 'elevated_target':
      return 'The app in front runs as administrator, so Windows blocked it.'
    case 'modifier_held':
      return 'A key is held down on the PC.'
    case 'no_target':
      return 'Nothing on the PC is ready for typing.'
    case 'no_answer':
      return 'The PC didn’t answer.'
    case 'disconnected':
      return 'The connection ended before the PC answered.'
    default:
      return 'Windows couldn’t do it.'
  }
}
