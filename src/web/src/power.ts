// Power (M2.5): lock, turn off the screen, sleep or hibernate, restart and shut down the PC. Pure logic, no React. The PC says
// what it offers; the page asks the owner before anything that ends the session's work (sleep, hibernate, restart, shut
// down). Restart and shutdown count down on the PC and can be stopped from here or there. See docs/buttons.md (Power) and the
// `power` section of the protocol fixtures.

import { POWER_ACTIONS, type ClientMessage, type HostMessage, type PowerAction } from './protocol'

export interface PowerSnapshot {
  /** A session is ready and the PC offers power. */
  available: boolean
  /** The owner allows it on the PC. */
  enabled: boolean
  /** What this PC offers now, in the PC's order. */
  actions: readonly PowerAction[]
  /** A restart or shutdown counting down: until when (now()). */
  pending: { action: 'restart' | 'shutdown'; until: number } | null
  /** A request on its way. */
  busy: PowerAction | 'cancel' | null
  /** The last answer, for a short line under the buttons. */
  last: { action: string; ok: boolean; error?: string } | null
}

export interface PowerPort {
  send(message: ClientMessage): void
}

type PowerHostMessage = Extract<HostMessage, { type: 'power.state' | 'power.result' }>

/** Actions that need the owner's yes on this phone first. */
export function asks(action: PowerAction): boolean {
  return action === 'sleep' || action === 'hibernate' || action === 'restart' || action === 'shutdown'
}

export class PowerClient {
  private readonly port: PowerPort
  private readonly now: () => number
  private readonly listeners = new Set<() => void>()
  private snapshot: PowerSnapshot = { available: false, enabled: false, actions: [], pending: null, busy: null, last: null }

  constructor(port: PowerPort, now: () => number = () => Date.now()) {
    this.port = port
    this.now = now
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): PowerSnapshot => this.snapshot

  sessionStarted(features: readonly string[]): void {
    this.update({ available: features.includes('power'), busy: null, last: null })
  }

  sessionEnded(): void {
    this.update({ available: false, busy: null })
  }

  handle(message: PowerHostMessage): void {
    if (message.type === 'power.state') {
      const actions = POWER_ACTIONS.filter((a) => message.actions.includes(a)) // Only what this page knows, in its order.
      this.update({
        enabled: message.enabled,
        actions,
        pending: message.pending ? { action: message.pending.action, until: this.now() + message.pending.remainingMs } : null,
      })
      return
    }
    this.update({ busy: null, last: { action: message.action, ok: message.ok, ...(message.error !== undefined && { error: message.error }) } })
  }

  run(action: PowerAction): boolean {
    if (!this.snapshot.available || !this.snapshot.enabled || !this.snapshot.actions.includes(action) || this.snapshot.busy) return false
    this.port.send({ type: 'power.run', action })
    this.update({ busy: action, last: null })
    return true
  }

  cancel(): boolean {
    if (!this.snapshot.available || this.snapshot.busy === 'cancel') return false
    this.port.send({ type: 'power.cancel' })
    this.update({ busy: 'cancel', last: null })
    return true
  }

  /** Seconds left of the countdown (never below 0). */
  remaining(at = this.now()): number {
    return this.snapshot.pending ? Math.max(0, Math.ceil((this.snapshot.pending.until - at) / 1000)) : 0
  }

  private update(partial: Partial<PowerSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}

export const POWER_LABELS: Readonly<Record<PowerAction, string>> = {
  lock: 'Lock',
  screen_off: 'Screen off',
  sleep: 'Sleep',
  hibernate: 'Hibernate',
  restart: 'Restart',
  shutdown: 'Shut down',
}

/** The owner's yes-or-no question before an action that ends the PC's session. */
export function confirmText(action: PowerAction): { title: string; body: string; confirm: string } {
  switch (action) {
    case 'sleep':
      return { title: 'Put the PC to sleep?', body: 'Companion disconnects until you wake the PC on the PC itself.', confirm: 'Sleep' }
    case 'hibernate':
      return { title: 'Hibernate the PC?', body: 'The PC saves what’s open and turns off. Companion disconnects until you turn it on again.', confirm: 'Hibernate' }
    case 'restart':
      return { title: 'Restart the PC?', body: 'Windows restarts it in 30 seconds. Apps with unsaved work may ask first, and you can still cancel.', confirm: 'Restart' }
    default:
      return { title: 'Shut down the PC?', body: 'Windows shuts it down in 30 seconds. Apps with unsaved work may ask first, and you can still cancel.', confirm: 'Shut down' }
  }
}

/** The line under the power buttons after an answer. */
export function powerResultText(last: PowerSnapshot['last']): string | null {
  if (!last) return null
  if (last.action === 'cancel') return last.ok ? 'Cancelled: the PC stays on.' : last.error === 'not_pending' ? 'Nothing to cancel any more.' : 'Couldn’t cancel it.'
  if (last.ok) {
    switch (last.action) {
      case 'lock':
        return 'The PC is locked.'
      case 'screen_off':
        return 'The PC’s screen is off.'
      case 'sleep':
      case 'hibernate':
        return 'The PC is going to sleep.'
      default:
        return null // The countdown says it.
    }
  }
  switch (last.error) {
    case 'disabled':
      return 'Turned off on the PC: Companion › Settings › Power.'
    case 'unsupported':
      return 'This PC can’t do that on request.'
    default:
      return 'Windows didn’t do it.'
  }
}
