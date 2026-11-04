import type { ConnectionStatus } from './connection'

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
