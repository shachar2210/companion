// What the card over the touchpad says and offers for each connection state (M1.4), kept apart from
// React so every state is tested. Short on purpose: a title that says what happened, at most one line
// that says what to do, and the controls to do it. The troubleshooting list is folded away.

import type { ConnectionSnapshot, StopReason } from './connection'
import type { PairingRefusal } from './protocol'
import { phase } from './statusTone'

/** Controls the card can offer, in the order given; the first one is the primary button. */
export type CardAction = 'use-browser' | 'retry' | 'pair-again' | 'keep-pairing' | 'cancel-pairing' | 'take-control' | 'reload' | 'reconnect'

export interface ConnectionCard {
  title: string
  text?: string
  tone?: 'warn'
  /** A quiet spinner: the state resolves by itself. */
  busy?: boolean
  /** The confirmation code to compare with the PC's. */
  code?: string
  /** Show the ways to pair (scan the QR code, enter the code). */
  pair?: {
    /** How the pairing view opens when it first appears. */
    start: 'choose' | 'code'
    /** A pairing is being checked: its button shows that and waits. */
    checking: 'qr' | 'code' | null
    /** The typed code can't work again (expired, used, withdrawn): empty the field. */
    clearCode: boolean
  }
  actions: readonly CardAction[]
  /** The folded "Can't connect?" list (PC on, same Wi-Fi, DNS). */
  help?: boolean
  /** Numbered steps (M1.9: adding the app to the Home Screen). */
  steps?: readonly string[]
}

export const ACTION_LABELS: Readonly<Record<CardAction, string>> = {
  'use-browser': 'Use in Safari instead',
  retry: 'Try again',
  'pair-again': 'Pair again',
  'keep-pairing': 'Use the current pairing',
  'cancel-pairing': 'Cancel',
  'take-control': 'Take control',
  reload: 'Reload',
  reconnect: 'Try again',
}

/**
 * Why a code was refused, when the PC said (M1.4): what happened and what to do on the PC.
 *
 * What to do on the PC is said in words that fit both of its front ends (M1.8): the Companion app has New code,
 * Approve and Deny buttons, and only the developer console has the P and Y keys these cards used to name.
 */
const REFUSALS: Readonly<Record<PairingRefusal, { title: string; text: string }>> = {
  expired: { title: 'This code has expired', text: 'Codes work for 5 minutes. Get a new code in the Companion window on the PC.' },
  used: { title: 'This code was already used', text: 'Each code works once. Get a new code in the Companion window on the PC.' },
  replaced: { title: 'That’s an older QR code', text: 'Scan the QR code the PC shows now, or get a new code there.' },
  wrong_code: { title: 'That code doesn’t match', text: 'Check the 8 digits in the Companion window and try again.' },
  withdrawn: { title: 'Too many wrong codes', text: 'This code no longer works. Get a new code in the Companion window on the PC.' },
  no_code: { title: 'No code is showing on the PC', text: 'Get a new code in the Companion window on the PC.' },
}

type PairingStop = Exclude<StopReason, 'replaced' | 'unsupported_version' | 'protocol_error' | 'feature_unavailable' | 'add_to_home_screen'>

/**
 * M1.9: the steps to add Companion to the Home Screen, in Safari's words. Since iOS 26 Share sits behind ⋯ in the
 * compact layout; earlier versions show it directly.
 */
export const HOME_SCREEN_STEPS: readonly string[] = [
  'Tap Share. If you don’t see it, tap ⋯ first.',
  'Tap Add to Home Screen, then Add.',
  'Open Companion from your Home Screen and pair there.',
]

const PAIRING_STOPS: Readonly<Record<PairingStop, { title: string; text: string; tone?: 'warn'; help?: boolean }>> = {
  not_paired: { title: 'Connect to your PC', text: 'Scan the QR code in the Companion window on your PC, or enter its 8-digit code.' },
  pairing_requested: { title: 'Pair again', text: 'Scan the QR code on the PC, or enter its code. This app stays paired until the PC approves.' },
  // Older hosts don't say why; these cover every case then.
  pairing_invalid: { title: 'This QR code didn’t work', text: 'It may have expired or been used. Get a new code in the Companion window on the PC.', tone: 'warn' },
  code_invalid: { title: 'That code didn’t work', text: 'Check the digits, or get a new code in the Companion window on the PC.', tone: 'warn' },
  pairing_denied: { title: 'Pairing was declined', text: 'It was denied or cancelled on the PC. Get a new code there when you’re ready.', tone: 'warn' },
  pairing_timeout: { title: 'Not approved in time', text: 'Approve the request in the Companion window within a minute. Get a new code there, then try again.', tone: 'warn' },
  pairing_unreachable: { title: 'Can’t reach your PC', text: 'Your code wasn’t used. Check that this iPhone is on the same Wi-Fi as the PC, then try again.', tone: 'warn', help: true },
  pairing_interrupted: { title: 'Pairing was interrupted', text: 'The connection dropped before the PC approved. Get a new code in the Companion window on the PC and try again.', tone: 'warn' },
  auth_failed: { title: 'Pair again', text: 'Your PC no longer recognizes this app: it was removed there, or unused for 90 days.', tone: 'warn' },
  revoked: { title: 'Access revoked', text: 'This app was removed on your PC. Pair again to keep using it.', tone: 'warn' },
}

/** The card for this snapshot, or null when the touchpad is usable (or the page is hidden). */
export function connectionCard(snapshot: ConnectionSnapshot): ConnectionCard | null {
  const { status, knownHost } = snapshot
  const keep: readonly CardAction[] = snapshot.paired ? ['keep-pairing'] : []
  switch (phase(status)) {
    case 'ready':
    case 'paused':
      return null
    case 'connecting':
      if (snapshot.pairing) {
        return {
          title: snapshot.pairing === 'code' ? 'Checking the code…' : 'Checking the QR code…',
          busy: true,
          pair: { start: snapshot.pairing === 'code' ? 'code' : 'choose', checking: snapshot.pairing, clearCode: false },
          actions: ['cancel-pairing'],
        }
      }
      return { title: knownHost ? `Connecting to ${knownHost}…` : 'Connecting…', busy: true, actions: [] }
    case 'reconnecting':
      return { title: 'Reconnecting…', busy: true, actions: [] }
    case 'unreachable':
      return { title: `Can’t reach ${knownHost ?? 'your PC'}`, text: 'Companion keeps trying.', tone: 'warn', actions: ['retry', 'pair-again'], help: true }
    case 'approval':
      return {
        title: 'Approve on your PC',
        code: status.kind === 'awaiting_approval' ? status.code : undefined,
        text: 'Check that the Companion window shows the same code, then approve the request there.',
        actions: ['cancel-pairing'],
      }
    case 'stopped':
      break
  }
  if (status.kind !== 'stopped') return null

  switch (status.reason) {
    case 'replaced':
      return { title: 'Another device took control', text: 'Only one phone or tab controls the PC at a time.', actions: ['take-control'] }
    case 'unsupported_version':
      return { title: 'Update needed', text: 'The host on your PC was updated. Reload to get the matching app.', actions: ['reload'] }
    case 'feature_unavailable':
      return { title: 'Not available here', text: 'Keyboard and clipboard need HTTPS on an approved network.', actions: ['reconnect'] }
    case 'protocol_error':
      return { title: 'Something went wrong', text: 'The PC rejected a message from this app.', actions: ['reconnect'] }
    case 'add_to_home_screen':
      // The Home Screen app keeps its own pairing and settings; pairing in Safari first would mean pairing twice.
      return {
        title: 'Add Companion to your Home Screen',
        text: snapshot.heldPairing
          ? 'Pair from the Home Screen app: it keeps its own pairing and settings. The code you scanned hasn’t been used.'
          : 'Pair from the Home Screen app: it keeps its own pairing and settings.',
        steps: HOME_SCREEN_STEPS,
        actions: ['use-browser'],
      }
  }

  const refusal = status.refusal ? REFUSALS[status.refusal] : undefined
  const base = PAIRING_STOPS[status.reason]
  return {
    title: refusal?.title ?? base.title,
    text: refusal?.text ?? base.text,
    tone: base.tone,
    pair: {
      start: status.reason === 'code_invalid' ? 'code' : 'choose',
      checking: null,
      // A mistyped code can be corrected; any other refusal needs a new code from the PC.
      clearCode: status.refusal !== undefined && status.refusal !== 'wrong_code',
    },
    actions: keep,
    help: base.help,
  }
}
