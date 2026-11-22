// Screen Preview's Save/Share (M2.1): the PC's picture as a real image file, through the iPhone's share sheet (Web
// Share with files; its Save Image puts it in Photos), or as a download where that isn't available. Only the picture as
// the PC sent it, whatever the zoom: never a screenshot of the phone's own screen. It stays in this page's memory and on
// the phone; nothing is sent to the PC or anywhere else.

export interface ShareablePicture {
  blob: Blob
  display: number
  /** When it arrived (Date.now()): the picture's time in its name. */
  receivedAt: number
}

/**
 * What happened, as far as the page can know. The share sheet says only that the owner finished it, not which action
 * they took (Save Image, AirDrop, Files…), so 'shared' never means "saved"; a download can't be confirmed either.
 */
export type ShareOutcome = 'shared' | 'cancelled' | 'needs_tap' | 'downloaded' | 'failed'

/** The parts of the browser sharing uses; tests substitute fakes. */
export interface ShareEnvironment {
  canShare?: (data: { files: File[] }) => boolean
  share?: (data: { files: File[] }) => Promise<void>
  /** Starts a download of `url` named `name` (an <a download> click in the browser). */
  download: (url: string, name: string) => void
  createUrl: (blob: Blob) => string
  revokeUrl: (url: string) => void
  setTimeout: (callback: () => void, ms: number) => unknown
}

/** A name like "Companion screen 2026-11-22 at 14.03.21.jpg" (display 2: "… (display 2).jpg"), in local time. */
export function screenshotName(at: Date, display: number, displays: number): string {
  const two = (n: number) => String(n).padStart(2, '0')
  const date = `${at.getFullYear()}-${two(at.getMonth() + 1)}-${two(at.getDate())}`
  const time = `${two(at.getHours())}.${two(at.getMinutes())}.${two(at.getSeconds())}`
  return `Companion screen ${date} at ${time}${displays > 1 ? ` (display ${display + 1})` : ''}.jpg`
}

export function screenshotFile(picture: ShareablePicture, displays: number): File {
  return new File([picture.blob], screenshotName(new Date(picture.receivedAt), picture.display, displays), {
    type: 'image/jpeg',
    lastModified: picture.receivedAt,
  })
}

/**
 * Shares the picture. Call it straight from a tap: iOS lets a page open the share sheet only during the tap's user
 * activation, so the picture must already be here (ScreenPreviewClient.prepareShare makes one ready first).
 */
export async function shareScreenshot(picture: ShareablePicture, displays: number, env: ShareEnvironment): Promise<ShareOutcome> {
  const file = screenshotFile(picture, displays)
  let canShare = false
  try {
    canShare = typeof env.share === 'function' && env.canShare?.({ files: [file] }) === true
  } catch {
    canShare = false
  }
  if (canShare) {
    try {
      // Files only: with a title or text as well, iOS may offer text actions instead of Save Image.
      await env.share!({ files: [file] })
      return 'shared'
    } catch (error) {
      const name = error instanceof Error ? error.name : ''
      if (name === 'AbortError') return 'cancelled'
      // The tap's activation was used up or expired: a new tap shares it.
      if (name === 'NotAllowedError') return 'needs_tap'
      // Anything else: the download below still gets the picture to the phone.
    }
  }
  try {
    const url = env.createUrl(file)
    env.download(url, file.name)
    // The download reads the URL after this tap; let go of it a little later.
    env.setTimeout(() => env.revokeUrl(url), 60_000)
    return 'downloaded'
  } catch {
    return 'failed'
  }
}

/** The browser's own sharing and downloads. */
export function browserShareEnvironment(): ShareEnvironment {
  const nav = globalThis.navigator as Navigator | undefined
  return {
    canShare: nav && typeof nav.canShare === 'function' ? (data) => nav.canShare(data) : undefined,
    share: nav && typeof nav.share === 'function' ? (data) => nav.share(data) : undefined,
    download: (url, name) => {
      const link = document.createElement('a')
      link.href = url
      link.download = name
      link.rel = 'noopener'
      document.body.append(link)
      link.click()
      link.remove()
    },
    createUrl: (blob) => URL.createObjectURL(blob),
    revokeUrl: (url) => URL.revokeObjectURL(url),
    setTimeout: (callback, ms) => setTimeout(callback, ms),
  }
}

/** What the preview says afterwards: honest about what the page can know. Null: nothing to say. */
export function shareWords(outcome: ShareOutcome): string | null {
  switch (outcome) {
    case 'shared':
      return 'Shared.'
    case 'cancelled':
      return null
    case 'needs_tap':
      return 'Tap Share again to open the share sheet.'
    case 'downloaded':
      return 'Sent to your iPhone as a download: it opens to save, or is in Files › Downloads.'
    default:
      return "The picture couldn't be shared."
  }
}
