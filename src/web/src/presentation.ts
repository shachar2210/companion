// The presentation remote's timer (M2.5): elapsed time, an optional length for the talk, and how close it is to the end.
// Pure logic, no React and no clock of its own: the page passes the time in. Nothing is sent to the PC for it.

import type { ActionDefinition } from './keys'

/** Lengths the owner can give a talk, in minutes (0: no length, the timer just counts up). */
export const TALK_LENGTHS = [0, 5, 10, 15, 20, 30, 45, 60] as const

export interface TalkTimer {
  /** When it was last started (ms), or null while paused. */
  startedAt: number | null
  /** Time counted before the last start. */
  elapsedBefore: number
  /** The talk's length in ms; 0 for none. */
  lengthMs: number
}

export const NEW_TIMER: TalkTimer = { startedAt: null, elapsedBefore: 0, lengthMs: 0 }

export function elapsed(timer: TalkTimer, now: number): number {
  return timer.elapsedBefore + (timer.startedAt === null ? 0 : Math.max(0, now - timer.startedAt))
}

export function start(timer: TalkTimer, now: number): TalkTimer {
  return timer.startedAt === null ? { ...timer, startedAt: now } : timer
}

export function pause(timer: TalkTimer, now: number): TalkTimer {
  return timer.startedAt === null ? timer : { ...timer, startedAt: null, elapsedBefore: elapsed(timer, now) }
}

export function reset(timer: TalkTimer): TalkTimer {
  return { ...NEW_TIMER, lengthMs: timer.lengthMs }
}

/**
 * Where the talk is: 'idle' (not started), 'running' (counting, plenty of time), 'soon' (the last stretch: 2 minutes, or a
 * fifth of a short talk, at least one minute), 'over' (past its length).
 */
export function phase(timer: TalkTimer, now: number): 'idle' | 'running' | 'soon' | 'over' {
  const spent = elapsed(timer, now)
  if (spent === 0 && timer.startedAt === null) return 'idle'
  if (timer.lengthMs <= 0) return 'running'
  const left = timer.lengthMs - spent
  if (left < 0) return 'over'
  const warning = Math.max(60_000, Math.min(120_000, timer.lengthMs / 5))
  return left <= warning ? 'soon' : 'running'
}

/** What the chip says: the time left of a talk with a length (+ when over), else the time spent. */
export function timerText(timer: TalkTimer, now: number): string {
  const spent = elapsed(timer, now)
  if (timer.lengthMs > 0) {
    const left = timer.lengthMs - spent
    return left < 0 ? `+${mmss(-left)}` : mmss(left)
  }
  return mmss(spent)
}

function mmss(ms: number): string {
  const total = Math.floor(ms / 1000)
  return `${String(Math.floor(total / 60)).padStart(2, '0')}:${String(total % 60).padStart(2, '0')}`
}

/**
 * The keys a presentation clicker sends: Page Down and Page Up for next and back (PowerPoint, Google Slides, PDF viewers
 * and most others), F5 to start from the beginning and Shift+F5 from the current slide (PowerPoint), B for a black screen,
 * Esc to end.
 */
export const PRESENT_KEYS: Readonly<Record<'next' | 'back' | 'start' | 'here' | 'black' | 'end', ActionDefinition>> = {
  next: { kind: 'keys', chords: [['PageDown']] },
  back: { kind: 'keys', chords: [['PageUp']] },
  start: { kind: 'keys', chords: [['F5']] },
  here: { kind: 'keys', chords: [['shift', 'F5']] },
  black: { kind: 'keys', chords: [['KeyB']] },
  end: { kind: 'keys', chords: [['Escape']] },
}
