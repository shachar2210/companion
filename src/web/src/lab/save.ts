// Shared by the lab pages (S2 keyboard lab, S2b layout test): the device context saved with a
// recording, and the outcome of Save on PC. Recordings go to the PC only on that tap, as a `lab`
// transfer over HTTPS (docs/s2-keyboard-lab.md).

import type { TransferSnapshot } from '../transfer'
import type { LabRecording } from './recording'

export function deviceInfo(): LabRecording['device'] {
  const legacy = navigator as Navigator & { standalone?: boolean }
  return {
    userAgent: navigator.userAgent,
    width: window.screen.width,
    height: window.screen.height,
    dpr: window.devicePixelRatio,
    standalone: window.matchMedia('(display-mode: standalone)').matches || legacy.standalone === true,
    secure: window.location.protocol === 'https:',
  }
}

export const SAVE_ERRORS: Record<string, string> = {
  not_available: 'The PC is not accepting lab recordings: it needs the HTTPS connection and a host started with --keyboard-lab.',
  invalid: 'The PC did not recognize the recording.',
  write_failed: 'The PC could not write the file.',
  too_large: 'The recording is too large to save.',
  disconnected: 'The connection dropped; tap Save on PC again once connected.',
  timeout: 'The PC did not answer in time; tap Save on PC again.',
  busy: 'Another transfer is in progress; try again in a moment.',
  cancelled: 'Cancelled.',
}

/** The outcome of the last Save on PC, or null when there is nothing to show. */
export function saveStatus(transfers: TransferSnapshot): { tone: 'ok' | 'bad' | 'busy'; text: string } | null {
  const outgoing = transfers.outgoing
  if (outgoing.kind === 'idle' || outgoing.deliver !== 'lab') return null
  switch (outgoing.kind) {
    case 'sending':
    case 'delivering':
      return { tone: 'busy', text: 'Saving on the PC…' }
    case 'done':
      return { tone: 'ok', text: 'Saved on the PC.' }
    case 'failed':
      return {
        tone: 'bad',
        text: SAVE_ERRORS[outgoing.error] ?? `Not saved (${outgoing.error}).`,
      }
  }
}
