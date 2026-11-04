import type { ConnectionSnapshot, ConnectionStatus } from './connection'

/** The first few reconnect attempts read as a blip ("Reconnecting"); after that the PC is unavailable. */
export const BLIP_ATTEMPTS = 2

/** The connection dot's color: the status bar's, and the compose row's while the status bar is hidden. */
export function tone(status: ConnectionStatus): 'ok' | 'busy' | 'bad' {
  switch (status.kind) {
    case 'ready':
      return 'ok'
    case 'stopped':
      return 'bad'
    default:
      return 'busy'
  }
}

/** The connection in a few words, the same in the status bar as on the card over the touchpad. */
export function statusLabel(snapshot: ConnectionSnapshot): string {
  const status = snapshot.status
  switch (status.kind) {
    case 'connecting':
      return 'Connecting…'
    case 'awaiting_approval':
      return 'Approve on your PC'
    case 'ready':
      return `Connected · ${status.hostName}`
    case 'reconnecting':
      return status.attempt <= BLIP_ATTEMPTS ? 'Reconnecting…' : 'PC unavailable'
    case 'suspended':
      return 'Paused'
    case 'stopped':
      switch (status.reason) {
        case 'replaced':
          return 'Another device has control'
        case 'revoked':
          return 'Access revoked'
        case 'auth_failed':
          return 'Pairing required'
        default:
          return 'Not connected'
      }
  }
}
