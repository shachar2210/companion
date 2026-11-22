import { describe, expect, it } from 'vitest'
import { screenshotName, shareScreenshot, shareWords, type ShareEnvironment } from './screenShare'

const PICTURE = { blob: new Blob([new Uint8Array(1234)], { type: 'image/jpeg' }), display: 0, receivedAt: new Date(2026, 10, 22, 14, 3, 21).getTime() }

function environment(overrides: Partial<ShareEnvironment> = {}) {
  const shared: File[] = []
  const downloads: { url: string; name: string }[] = []
  const revoked: string[] = []
  const timers: (() => void)[] = []
  const env: ShareEnvironment = {
    canShare: () => true,
    share: async ({ files }) => {
      shared.push(...files)
    },
    download: (url, name) => downloads.push({ url, name }),
    createUrl: () => 'blob:test/1',
    revokeUrl: (url) => revoked.push(url),
    setTimeout: (callback) => timers.push(callback),
    ...overrides,
  }
  return { env, shared, downloads, revoked, timers }
}

const error = (name: string) => Object.assign(new Error(name), { name })

describe('Screen Preview Save/Share (M2.1)', () => {
  it("names the file after the picture's time, and the display when there are several", () => {
    const at = new Date(2026, 10, 22, 14, 3, 21)
    expect(screenshotName(at, 0, 1)).toBe('Companion screen 2026-11-22 at 14.03.21.jpg')
    expect(screenshotName(at, 1, 2)).toBe('Companion screen 2026-11-22 at 14.03.21 (display 2).jpg')
  })

  it('shares a real JPEG file with the original bytes, and files only', async () => {
    const t = environment()
    let data: unknown
    t.env.share = async (d) => {
      data = d
      t.shared.push(...d.files)
    }
    expect(await shareScreenshot(PICTURE, 1, t.env)).toBe('shared')
    const file = t.shared[0]!
    expect(file.name).toBe('Companion screen 2026-11-22 at 14.03.21.jpg')
    expect(file.type).toBe('image/jpeg')
    expect(file.size).toBe(1234)
    expect(file.lastModified).toBe(PICTURE.receivedAt)
    expect(Object.keys(data as object)).toEqual(['files'])
    expect(t.downloads).toEqual([])
  })

  it('a cancelled share sheet is just cancelled: nothing else happens and nothing is claimed', async () => {
    const t = environment({ share: () => Promise.reject(error('AbortError')) })
    expect(await shareScreenshot(PICTURE, 1, t.env)).toBe('cancelled')
    expect(t.downloads).toEqual([])
    expect(shareWords('cancelled')).toBeNull()
  })

  it('a share the browser refuses for want of a tap asks for another tap', async () => {
    const t = environment({ share: () => Promise.reject(error('NotAllowedError')) })
    expect(await shareScreenshot(PICTURE, 1, t.env)).toBe('needs_tap')
    expect(shareWords('needs_tap')).toMatch(/Tap Share again/)
  })

  it('without file sharing it downloads the picture under the same name, and lets go of the URL later', async () => {
    const throws = () => {
      throw new Error('no')
    }
    for (const overrides of [{ canShare: undefined }, { canShare: () => false }, { share: undefined }, { canShare: throws }]) {
      const t = environment(overrides)
      expect(await shareScreenshot(PICTURE, 2, t.env)).toBe('downloaded')
      expect(t.downloads).toEqual([{ url: 'blob:test/1', name: 'Companion screen 2026-11-22 at 14.03.21 (display 1).jpg' }])
      expect(t.revoked).toEqual([])
      t.timers.forEach((timer) => timer())
      expect(t.revoked).toEqual(['blob:test/1'])
    }
  })

  it('an unexpected share error falls back to the download; a failing download says so', async () => {
    const t = environment({ share: () => Promise.reject(error('DataError')) })
    expect(await shareScreenshot(PICTURE, 1, t.env)).toBe('downloaded')
    const broken = environment({
      canShare: () => false,
      download: () => {
        throw new Error('blocked')
      },
    })
    expect(await shareScreenshot(PICTURE, 1, broken.env)).toBe('failed')
  })

  it('never claims the picture was saved', () => {
    for (const outcome of ['shared', 'cancelled', 'needs_tap', 'downloaded', 'failed'] as const) {
      expect(shareWords(outcome) ?? '').not.toMatch(/saved/i)
    }
  })
})
