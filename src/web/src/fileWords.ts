// M2.4: the owner's words for what the PC sends (components/FromPcFiles) and for notifications
// (components/NotificationsSection). Codes in, sentences out.

import type { IncomingItem, InboxSnapshot } from './files'
import type { PushSnapshot } from './push'

/** "2.4 MB", "820 KB", "1.3 GB". */
export function sizeWords(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${Math.max(1, Math.round(bytes / 1024))} KB`
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MB`
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(1)} GB`
}

/** The line over the list: what is arriving, or what is here. */
export function inboxHeadline(inbox: InboxSnapshot): string | null {
  const receiving = inbox.items.filter((i) => i.status === 'receiving')
  if (receiving.length > 0) {
    const item = receiving[receiving.length - 1]!
    const percent = Math.round((item.received / Math.max(1, item.bytes)) * 100)
    return inbox.available ? `Receiving from your PC… ${percent}%` : 'Waiting for the connection to your PC to finish receiving…'
  }
  const received = inbox.items.filter((i) => i.status === 'received')
  if (received.length === 0) return null
  const unsaved = received.filter((i) => !i.saved).length
  if (unsaved === 0) return received.length === 1 ? 'Saved. Clear it when you no longer need it here.' : 'All saved. Clear them when you no longer need them here.'
  const what = whatWords(received.filter((i) => !i.saved))
  return `${what} from your PC: tap Save to keep ${unsaved === 1 ? 'it' : 'them'} on this iPhone.`
}

/** "A photo", "2 videos", "3 files", "2 photos and a file". */
export function whatWords(items: readonly Pick<IncomingItem, 'kind'>[]): string {
  const photos = items.filter((i) => i.kind === 'photo').length
  const videos = items.filter((i) => i.kind === 'video').length
  const files = items.length - photos - videos
  const parts = [count(photos, 'a photo', 'photos'), count(videos, 'a video', 'videos'), count(files, 'a file', 'files')].filter((p): p is string => p !== null)
  const text = parts.length <= 1 ? (parts[0] ?? 'nothing') : `${parts.slice(0, -1).join(', ')} and ${parts[parts.length - 1]}`
  return text.charAt(0).toUpperCase() + text.slice(1)
}

function count(n: number, one: string, many: string): string | null {
  return n === 0 ? null : n === 1 ? one : `${n} ${many}`
}

/** Why an item didn't arrive. */
export function incomingErrorWords(error: string | undefined): string {
  switch (error) {
    case 'changed':
      return 'It changed on the PC while it was on its way. Send it again from the PC.'
    case 'unreadable':
      return 'Your PC couldn’t read it any more (moved, deleted or open in another app).'
    case 'cancelled':
      return 'Cancelled on the PC.'
    case 'no_room':
      return 'Too much is held here already: save and clear what came before, then send it again from the PC.'
    case 'too_large':
      return 'Too large for this iPhone (up to 256 MB).'
    default:
      return 'It didn’t arrive whole. Send it again from the PC.'
  }
}

/** What a tile says to VoiceOver. */
export function incomingTileWords(item: IncomingItem): string {
  switch (item.status) {
    case 'receiving':
      return `receiving, ${Math.round((item.received / Math.max(1, item.bytes)) * 100)}%`
    case 'received':
      return item.saved ? 'saved' : 'received, not saved yet'
    default:
      return incomingErrorWords(item.error)
  }
}

/** The Notifications section's line, and its tone. */
export function pushWords(push: PushSnapshot): [string, 'ok' | 'warn' | 'bad' | 'plain'] {
  if (push.support === 'needs_home_screen') {
    return ['Notifications work in the Home Screen app: add Companion to your Home Screen, open it from there, and turn them on here.', 'plain']
  }
  if (push.support === 'unsupported') return ['This browser can’t show Companion’s notifications.', 'plain']
  if (!push.connected) return ['Connect to your PC to change notifications.', 'plain']
  if (!push.available) return ['Your PC doesn’t send notifications on this connection. Update Companion on the PC (it needs HTTPS).', 'warn']
  if (push.permission === 'denied' || push.error === 'denied') {
    return ['Notifications are blocked for Companion. Allow them in the iPhone’s Settings › Notifications › Companion, then turn them on here.', 'bad']
  }
  if (push.error === 'unsupported_service') return ['Your PC doesn’t send to this browser’s push service.', 'bad']
  if (push.error === 'not_ready') return ['Companion is still getting ready. Try again in a moment.', 'warn']
  if (push.error === 'failed') return ['Notifications couldn’t be turned on. Try again.', 'bad']
  if (push.on) return ['On: your PC tells you here when it sends you something, even while Companion is closed.', 'ok']
  return ['Off. Turn them on to hear when your PC sends you something while Companion is closed.', 'plain']
}
