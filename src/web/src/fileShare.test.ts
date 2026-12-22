import { describe, expect, it } from 'vitest'
import { downloadable, savedWords, shareFiles } from './fileShare'
import type { ShareEnvironment } from './screenShare'

function environment(share?: (data: { files: File[] }) => Promise<void>) {
  const downloads: { url: string; name: string }[] = []
  const blobs: Blob[] = []
  const env: ShareEnvironment = {
    canShare: share ? () => true : undefined,
    share,
    download: (url, name) => downloads.push({ url, name }),
    createUrl: (blob) => {
      blobs.push(blob)
      return `blob:${blobs.length}`
    },
    revokeUrl: () => {},
    setTimeout: () => 0,
  }
  return { env, downloads, blobs }
}

describe('saving what the PC sent', () => {
  it('opens the share sheet with the files', async () => {
    const shared: File[][] = []
    const { env } = environment((data) => {
      shared.push(data.files)
      return Promise.resolve()
    })
    const files = [new File(['a'], 'a.jpg', { type: 'image/jpeg' }), new File(['b'], 'b.mov', { type: 'video/quicktime' })]

    expect(await shareFiles(files, env)).toBe('shared')
    expect(shared).toEqual([files])
  })

  it('downloads where there is no share sheet, never as a type a browser would show as a page', async () => {
    const { env, downloads, blobs } = environment()
    const files = [new File(['<script>'], 'page.html', { type: 'text/html' }), new File(['x'], 'a.jpg', { type: 'image/jpeg' })]

    expect(await shareFiles(files, env)).toBe('downloaded')
    expect(downloads.map((d) => d.name)).toEqual(['page.html', 'a.jpg'])
    expect(blobs.map((b) => b.type)).toEqual(['application/octet-stream', 'image/jpeg'])
    expect(downloadable(new File(['x'], 'a.svg', { type: 'image/svg+xml' })).type).toBe('application/octet-stream')
    expect(savedWords('downloaded', 2)).toContain('Files › Downloads')
  })

  it('a closed share sheet is no failure; a tap that expired asks for another', async () => {
    const abort = environment(() => Promise.reject(Object.assign(new Error('closed'), { name: 'AbortError' })))
    expect(await shareFiles([new File(['a'], 'a.jpg')], abort.env)).toBe('cancelled')
    const expired = environment(() => Promise.reject(Object.assign(new Error('expired'), { name: 'NotAllowedError' })))
    expect(await shareFiles([new File(['a'], 'a.jpg')], expired.env)).toBe('needs_tap')
    expect(savedWords('needs_tap', 1)).toContain('again')
  })
})
