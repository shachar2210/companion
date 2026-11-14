import type { ConnectionSnapshot, ConnectionStatus } from './connection'

/** The first few reconnect attempts read as a blip ("Reconnecting"); after that the PC can't be reached. */
export const BLIP_ATTEMPTS = 2

/**
 * What the connection means to the user (M1.4), shared by the status bar, the card over the touchpad
 * and Settings, so they never disagree:
 * - connecting: the first try since the app opened (or Try again), including a quick failure or two;
 * - reconnecting: a working session dropped, for a moment;
 * - unreachable: tries keep failing, or one got no answer at all. The PC may be off, the host not
 *   running, the phone on another network, or DNS not finding the PC: the browser can't tell which,
 *   so the card lists them instead of guessing;
 * - approval, ready, paused, stopped: as the status says.
 */
export type ConnectionPhase = 'connecting' | 'reconnecting' | 'unreachable' | 'approval' | 'ready' | 'paused' | 'stopped'

export function phase(status: ConnectionStatus): ConnectionPhase {
  switch (status.kind) {
    case 'connecting':
      return 'connecting'
    case 'reconnecting':
      if (status.timedOut || status.attempt > BLIP_ATTEMPTS) return 'unreachable'
      return status.lost ? 'reconnecting' : 'connecting'
    case 'awaiting_approval':
      return 'approval'
    case 'ready':
      return 'ready'
    case 'suspended':
      return 'paused'
    case 'stopped':
      return 'stopped'
  }
}

/**
 * The connection dot's color: the status bar's, and the compose row's while the status bar is hidden.
 * Gray (idle) while nothing is wrong but nothing is connected either: not paired yet, or pairing again
 * by choice; red only for what went wrong.
 */
export function tone(status: ConnectionStatus): 'ok' | 'busy' | 'bad' | 'idle' {
  switch (phase(status)) {
    case 'ready':
      return 'ok'
    case 'stopped':
      return status.kind === 'stopped' && (status.reason === 'not_paired' || status.reason === 'pairing_requested' || status.reason === 'add_to_home_screen') ? 'idle' : 'bad'
    case 'unreachable':
      return 'bad'
    default:
      return 'busy'
  }
}

/** The connection in a few words for the status bar; the card over the touchpad says more. */
export function statusLabel(snapshot: ConnectionSnapshot): string {
  const status = snapshot.status
  switch (phase(status)) {
    case 'connecting':
      return snapshot.pairing ? 'Pairing…' : 'Connecting…'
    case 'reconnecting':
      return 'Reconnecting…'
    case 'unreachable':
      return 'Can’t reach PC'
    case 'approval':
      return 'Approve on your PC'
    case 'ready':
      return status.kind === 'ready' ? `Connected · ${status.hostName}` : 'Connected'
    case 'paused':
      return 'Paused'
    case 'stopped':
      return status.kind === 'stopped' ? STOPPED[status.reason] : 'Not connected'
  }
}

const STOPPED: Record<Extract<ConnectionStatus, { kind: 'stopped' }>['reason'], string> = {
  not_paired: 'Not paired',
  add_to_home_screen: 'Not paired',
  pairing_requested: 'Pairing',
  pairing_invalid: 'Pairing failed',
  code_invalid: 'Pairing failed',
  pairing_denied: 'Pairing declined',
  pairing_timeout: 'Pairing timed out',
  pairing_unreachable: 'Can’t reach PC',
  pairing_interrupted: 'Pairing interrupted',
  auth_failed: 'Pairing required',
  revoked: 'Access revoked',
  replaced: 'Another device has control',
  unsupported_version: 'Update needed',
  protocol_error: 'Not connected',
  feature_unavailable: 'Not connected',
}
