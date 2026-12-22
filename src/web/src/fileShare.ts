// M2.4: saving what the PC sent: the iPhone's share sheet with the files (Save Image, Save Video, Save to Files…), or a
// download where that isn't available. Only from the owner's tap, with the files already here. Nothing is opened in this
// page, and nothing goes anywhere but where the owner sends it from the share sheet.

import type { ShareEnvironment, ShareOutcome } from './screenShare'

/**
 * Shares (or downloads) the files. Call it straight from a tap: iOS opens the share sheet only during the tap's user
 * activation. Downloads give each file a type a browser saves rather than shows, except photos, videos and PDFs, which
 * Safari's download preview may show.
 */
export async function shareFiles(files: File[], env: ShareEnvironment): Promise<ShareOutcome> {
  if (files.length === 0) return 'failed'
  let canShare = false
  try {
    canShare = typeof env.share === 'function' && env.canShare?.({ files }) === true
  } catch {
    canShare = false
  }
  if (canShare) {
    try {
      // Files only: with a title or text as well, iOS may offer text actions instead of Save Image.
      await env.share!({ files })
      return 'shared'
    } catch (error) {
      const name = error instanceof Error ? error.name : ''
      if (name === 'AbortError') return 'cancelled'
      if (name === 'NotAllowedError') return 'needs_tap'
      // Anything else: downloads still get them to the phone.
    }
  }
  try {
    for (const file of files) {
      const url = env.createUrl(downloadable(file))
      env.download(url, file.name)
      env.setTimeout(() => env.revokeUrl(url), 60_000)
    }
    return 'downloaded'
  } catch {
    return 'failed'
  }
}

/** Types a download may keep; anything else goes as a plain file, so no browser ever shows it as a page. */
const KEEP_TYPES = /^(image\/(jpeg|png|gif|webp|heic|heif)|video\/(quicktime|mp4|x-m4v)|application\/pdf)$/

export function downloadable(file: File): Blob {
  return KEEP_TYPES.test(file.type) ? file : new Blob([file], { type: 'application/octet-stream' })
}

/** What the panel says afterwards: honest about what the page can know. Null: nothing to say. */
export function savedWords(outcome: ShareOutcome, count: number): string | null {
  switch (outcome) {
    case 'shared':
      return null
    case 'cancelled':
      return null
    case 'needs_tap':
      return 'Tap Save again to open the share sheet.'
    case 'downloaded':
      return count === 1 ? 'Sent as a download: find it in Files › Downloads.' : 'Sent as downloads: find them in Files › Downloads.'
    default:
      return count === 1 ? "It couldn't be saved." : "They couldn't be saved."
  }
}
