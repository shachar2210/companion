// M2.3: the owner's words for photos on their way to the PC (components/PhotosPanel). Codes in, sentences out.

import { PHOTO_MAX_BATCH } from './protocol'
import type { PhotoItem, PhotoSnapshot } from './photos'

/** Why photos can't go now, when that is so (null: they can, or they will once connected). */
export function photosBlocked(photos: PhotoSnapshot): string | null {
  if (!photos.connected) return null
  if (!photos.secure) return 'Photos need the secure HTTPS connection. This development connection is unencrypted, so the PC refuses them.'
  if (!photos.available) return 'Your PC doesn’t take photos on this connection. Update Companion on the PC.'
  if (photos.enabled === false) return 'Photos are turned off on your PC. Turn them on in Companion on the PC: Settings › Photos.'
  return null
}

/** The line once a send is over, and its tone. */
export function doneWords(saved: number, shown: string | null, cancelled: boolean): [string, 'ok' | 'warn' | 'bad'] {
  if (saved === 0) return [cancelled ? 'Cancelled. Nothing was saved on your PC.' : 'Nothing was saved on your PC.', cancelled ? 'warn' : 'bad']
  const what = saved === 1 ? 'The photo is' : `${saved} photos are`
  const prefix = cancelled ? 'Cancelled. ' : ''
  switch (shown) {
    case 'opened':
      return [`${prefix}${what} on your PC, and open there now.`, 'ok']
    case 'folder':
      return [`${prefix}${what} on your PC, shown in their folder.`, 'ok']
    default:
      return [`${prefix}${what} saved on your PC.`, 'ok']
  }
}

/** The first problem in words, and how many more there are. */
export function problemWords(item: PhotoItem, items: readonly PhotoItem[]): string {
  const others = items.filter((i) => i !== item && (i.status === 'failed' || i.status === 'skipped')).length
  const more = others > 0 ? ` (${others} more not sent)` : ''
  return `${errorWords(item.error)}${more}`
}

export function errorWords(error: string | undefined): string {
  switch (error) {
    case 'not_photo':
      return 'Only photos can be sent: videos and other files stay on this iPhone.'
    case 'empty':
      return 'An empty file was skipped.'
    case 'too_large':
      return 'Too large: a photo can be up to 64 MB.'
    case 'limit':
      return `Up to ${PHOTO_MAX_BATCH} photos at a time: send the rest in another go.`
    case 'not_image':
      return 'Your PC takes JPEG, PNG, HEIC, GIF and WebP photos; that one is none of them.'
    case 'disabled':
      return 'Photos are turned off on your PC (Settings › Photos).'
    case 'not_available':
      return 'Photos can’t be sent on this connection.'
    case 'no_space':
      return 'Your PC’s drive is too full for it.'
    case 'write_failed':
      return 'Your PC couldn’t save it in its photos folder. Check the folder in Settings › Photos on the PC.'
    case 'unreadable':
      return 'This iPhone couldn’t read the photo. If it’s in iCloud, open it in Photos first.'
    case 'disconnected':
      return 'The connection to your PC dropped before it was sent.'
    case 'unconfirmed':
      return 'The connection dropped just as it arrived: it may be on your PC already.'
    case 'timeout':
      return 'Your PC stopped answering. Try again.'
    case 'busy':
      return 'Your PC was still busy with another photo. Try again.'
    case 'cancelled':
      return 'Cancelled.'
    default:
      return 'It wasn’t sent. Try again.'
  }
}

/** What a tile says to VoiceOver. */
export function tileWords(item: PhotoItem): string {
  switch (item.status) {
    case 'waiting':
      return 'waiting'
    case 'sending':
      return `sending, ${Math.round((item.sent / Math.max(1, item.bytes)) * 100)}%`
    case 'saving':
      return 'saving on the PC'
    case 'saved':
      return 'saved on the PC'
    case 'cancelled':
      return 'cancelled'
    default:
      return errorWords(item.error)
  }
}
