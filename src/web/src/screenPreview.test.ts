import { describe, expect, it } from 'vitest'
import { SCREEN_AUTO_REFRESH_MS, SCREEN_CAPTURE_TIMEOUT_MS, type ClientMessage } from './protocol'
import { ScreenPreviewClient, type ScreenEnvironment } from './screenPreview'

const DISPLAYS = [
  { width: 2560, height: 1440, primary: true },
  { width: 1920, height: 1080, primary: false },
]

/** Manual timers and blob URLs, so every wait and every URL is accounted for. */
function setup(features = ['screen']) {
  let now = 0
  let nextHandle = 0
  const timers = new Map<number, { at: number; callback: () => void }>()
  const urls = { created: [] as string[], revoked: [] as string[], sizes: [] as number[] }
  const env: ScreenEnvironment = {
    setTimeout: (callback, ms) => {
      timers.set(++nextHandle, { at: now + ms, callback })
      return nextHandle
    },
    clearTimeout: (handle) => void timers.delete(handle as number),
    now: () => now,
    createUrl: (blob) => {
      urls.sizes.push(blob.size)
      urls.created.push(`blob:test/${urls.created.length + 1}`)
      return urls.created[urls.created.length - 1]!
    },
    revokeUrl: (url) => void urls.revoked.push(url),
  }
  const sent: ClientMessage[] = []
  const client = new ScreenPreviewClient((m) => sent.push(m), env)
  client.sessionStarted(features)

  const advance = (ms: number) => {
    const until = now + ms
    for (;;) {
      const due = [...timers.entries()].filter(([, t]) => t.at <= until).sort((a, b) => a[1].at - b[1].at)[0]
      if (!due) break
      timers.delete(due[0])
      now = due[1].at
      due[1].callback()
    }
    now = until
  }
  const captures = () => sent.filter((m): m is Extract<ClientMessage, { type: 'screen.capture' }> => m.type === 'screen.capture')
  const lastCapture = () => captures()[captures().length - 1]!

  /** The PC answers the last capture with a picture of `bytes` bytes. */
  const answer = (bytes = 40000, id = lastCapture().id, display = lastCapture().display) => {
    const parts = Math.ceil(bytes / 32768)
    client.handle({ type: 'screen.frame', id, display, width: 1920, height: 1080, format: 'jpeg', bytes, parts, displays: DISPLAYS })
    for (let part = 0; part < parts; part++) client.binary(new ArrayBuffer(Math.min(32768, bytes - part * 32768)))
  }

  const openEnabled = () => {
    client.open()
    client.handle({ type: 'screen.state', enabled: true, displays: DISPLAYS })
  }

  return { client, sent, urls, advance, captures, lastCapture, answer, openEnabled, timers, snapshot: () => client.getSnapshot() }
}

describe('Screen Preview on the phone (M2.1)', () => {
  it('opens, waits for the PC to say it is allowed, then asks for one picture', () => {
    const t = setup()
    t.client.open()
    expect(t.sent).toEqual([{ type: 'screen.open' }])
    expect(t.snapshot()).toMatchObject({ open: true, enabled: null, loading: false })

    t.client.handle({ type: 'screen.state', enabled: true, displays: DISPLAYS })
    expect(t.sent.slice(1)).toEqual([{ type: 'screen.capture', id: 1, display: 0, quality: 'full' }])
    expect(t.snapshot()).toMatchObject({ enabled: true, displays: DISPLAYS, loading: true })

    t.answer(70000)
    expect(t.snapshot()).toMatchObject({ loading: false, problem: null, image: { url: 'blob:test/1', width: 1920, height: 1080, display: 0 } })
    expect(t.urls.sizes).toEqual([70000])
  })

  it('never stacks requests: Refresh while a picture is on its way does nothing', () => {
    const t = setup()
    t.openEnabled()
    t.client.refresh()
    t.client.refresh()
    expect(t.captures()).toHaveLength(1)
    t.answer()
    t.client.refresh()
    expect(t.captures()).toHaveLength(2)
  })

  it('replaces the picture and lets go of the old one; closing lets go of the last one and tells the PC', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    t.client.refresh()
    t.answer()
    expect(t.urls.revoked).toEqual(['blob:test/1'])
    t.client.close()
    expect(t.urls.revoked).toEqual(['blob:test/1', 'blob:test/2'])
    expect(t.sent[t.sent.length - 1]).toEqual({ type: 'screen.close' })
    expect(t.snapshot()).toMatchObject({ open: false, image: null, auto: false })
  })

  it('Auto Refresh asks about once a second, only after the previous picture arrived, and skips rather than stacks', () => {
    const t = setup()
    t.openEnabled()
    t.client.setAuto(true)
    t.advance(300)
    t.answer() // Arrived 300 ms after it was asked for: the next one starts 1 s after the first started.
    t.advance(699)
    expect(t.captures()).toHaveLength(1)
    t.advance(1)
    expect(t.captures()).toHaveLength(2)

    // A slow picture (3 s): nothing more is asked meanwhile; the next one follows right after it.
    t.advance(3000)
    expect(t.captures()).toHaveLength(2)
    t.answer()
    t.advance(0)
    expect(t.captures()).toHaveLength(3)
    expect(t.snapshot().auto).toBe(true)
  })

  it('stops Auto Refresh at once when the app goes to the background, and says why', () => {
    const t = setup()
    t.openEnabled()
    t.client.setAuto(true)
    t.answer()
    t.client.pageHidden()
    t.advance(10_000)
    expect(t.captures()).toHaveLength(1)
    expect(t.snapshot()).toMatchObject({ auto: false, autoPaused: true })
  })

  it('gives up on a picture that takes too long and drops its parts should they come later', () => {
    const t = setup()
    t.openEnabled()
    const first = t.lastCapture().id
    t.advance(SCREEN_CAPTURE_TIMEOUT_MS)
    expect(t.snapshot()).toMatchObject({ loading: false, problem: 'timeout', image: null })

    t.answer(40000, first) // Late: ignored.
    expect(t.urls.created).toEqual([])
    t.client.refresh()
    t.answer()
    expect(t.snapshot()).toMatchObject({ problem: null, image: { url: 'blob:test/1' } })
  })

  it('retries a busy answer once, a little later', () => {
    const t = setup()
    t.openEnabled()
    t.client.handle({ type: 'screen.refused', id: 1, error: 'busy' })
    expect(t.snapshot().loading).toBe(true)
    t.advance(499)
    expect(t.captures()).toHaveLength(1)
    t.advance(1)
    expect(t.lastCapture().id).toBe(2)
    t.client.handle({ type: 'screen.refused', id: 2, error: 'busy' }) // Twice: say so instead of retrying forever.
    expect(t.snapshot()).toMatchObject({ loading: false, problem: 'failed' })
  })

  it('shows the PC turning Screen Preview off and asks nothing until it is on again', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    t.client.setAuto(true)
    t.client.handle({ type: 'screen.state', enabled: false, displays: [] })
    expect(t.snapshot()).toMatchObject({ enabled: false, auto: false, problem: 'disabled', displays: [] })
    t.advance(10_000)
    t.client.refresh()
    expect(t.captures()).toHaveLength(1)

    t.client.handle({ type: 'screen.state', enabled: true, displays: DISPLAYS })
    expect(t.captures()).toHaveLength(2) // A fresh picture, without a tap.
    expect(t.snapshot().problem).toBeNull()
  })

  it('reports the PC refusals in its own words, and unknown codes as a failure', () => {
    const t = setup()
    t.openEnabled()
    t.client.handle({ type: 'screen.refused', id: 1, error: 'locked' })
    expect(t.snapshot()).toMatchObject({ problem: 'locked', loading: false })
    t.client.refresh()
    t.client.handle({ type: 'screen.refused', id: 2, error: 'something_new' })
    expect(t.snapshot().problem).toBe('failed')
  })

  it('a refused display falls back, and another display asked for while a picture is on its way follows it', () => {
    const t = setup()
    t.openEnabled()
    t.client.selectDisplay(1)
    expect(t.captures()).toHaveLength(1)
    t.answer()
    expect(t.lastCapture()).toMatchObject({ id: 2, display: 1 })
    t.client.selectDisplay(7) // Not a display: ignored.
    expect(t.snapshot().display).toBe(1)

    // The PC now has one display only: the choice falls back to it.
    t.client.handle({ type: 'screen.state', enabled: true, displays: [DISPLAYS[0]!] })
    expect(t.snapshot().display).toBe(0)
  })

  it('a part that is too large or a picture that does not add up is a failure, never an image', () => {
    const t = setup()
    t.openEnabled()
    t.client.handle({ type: 'screen.frame', id: 1, display: 0, width: 10, height: 10, format: 'jpeg', bytes: 40000, parts: 2, displays: DISPLAYS })
    t.client.binary(new ArrayBuffer(40000))
    expect(t.snapshot()).toMatchObject({ problem: 'failed', image: null })

    t.client.refresh()
    t.client.handle({ type: 'screen.frame', id: 2, display: 0, width: 10, height: 10, format: 'jpeg', bytes: 40000, parts: 2, displays: DISPLAYS })
    t.client.binary(new ArrayBuffer(32768))
    t.client.binary(new ArrayBuffer(10)) // 32778 bytes, not 40000.
    expect(t.snapshot()).toMatchObject({ problem: 'failed', image: null })
    expect(t.urls.created).toEqual([])
  })

  it('closing while a picture arrives drops the rest of it, and a refusal for it changes nothing', () => {
    const t = setup()
    t.openEnabled()
    t.client.handle({ type: 'screen.frame', id: 1, display: 0, width: 10, height: 10, format: 'jpeg', bytes: 70000, parts: 3, displays: DISPLAYS })
    t.client.binary(new ArrayBuffer(32768))
    t.client.close()
    t.client.binary(new ArrayBuffer(32768))
    t.client.handle({ type: 'screen.refused', id: 1, error: 'stopped' })
    expect(t.urls.created).toEqual([])
    expect(t.snapshot()).toMatchObject({ open: false, image: null, problem: null })
  })

  it('a disconnection keeps the last picture, stops Auto Refresh, and reopens on the next session', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    t.client.setAuto(true)
    t.client.sessionEnded()
    expect(t.snapshot()).toMatchObject({ open: true, auto: false, loading: false, problem: 'disconnected', image: { url: 'blob:test/1' } })
    t.advance(SCREEN_AUTO_REFRESH_MS * 5)
    expect(t.captures()).toHaveLength(1)
    expect(t.timers.size).toBe(0)

    t.client.sessionStarted(['screen'])
    expect(t.sent[t.sent.length - 1]).toEqual({ type: 'screen.open' })
  })

  it('without the screen feature the preview opens to say so, and asks nothing', () => {
    const t = setup(['keyboard'])
    expect(t.client.isAvailable).toBe(false)
    t.client.open()
    t.client.refresh()
    t.client.setAuto(true)
    expect(t.sent).toEqual([])
    expect(t.snapshot()).toMatchObject({ open: true, auto: false, problem: 'disconnected' })
  })
})

describe('Screen Preview quality and Save/Share (M2.1)', () => {
  it('asks for full quality when the owner asks (first picture, Refresh, another display) and light pictures for Auto Refresh', () => {
    const t = setup()
    t.openEnabled()
    expect(t.lastCapture().quality).toBe('full')
    t.answer()
    t.client.refresh()
    expect(t.lastCapture().quality).toBe('full')
    t.answer()
    t.client.setAuto(true)
    t.advance(1000)
    expect(t.lastCapture().quality).toBe('preview')
    t.answer()
    t.client.selectDisplay(1)
    t.advance(1000)
    expect(t.captures().filter((c) => c.display === 1).map((c) => c.quality)[0]).toBe('full')
  })

  it('shares the full-quality picture on screen at once, with its original bytes', () => {
    const t = setup()
    t.openEnabled()
    t.answer(250000)
    const { image, shareable } = t.snapshot()
    expect(shareable).toBe(image)
    expect(shareable!.blob.size).toBe(250000)
    expect(shareable!.quality).toBe('full')
  })

  it('with Auto Refresh, an older full picture is never exported: Share prepares a fresh one, which stays until shared', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    t.client.setAuto(true)
    t.advance(1000)
    t.answer() // A light picture now shows: the older full one is stale.
    expect(t.snapshot()).toMatchObject({ shareable: null, preparing: false })

    t.advance(1000) // A light picture is on its way when Share is tapped: the full one comes next, never stacked.
    t.client.prepareShare()
    expect(t.snapshot().preparing).toBe(true)
    expect(t.captures().filter((c) => c.quality === 'full')).toHaveLength(1)
    t.answer()
    expect(t.lastCapture().quality).toBe('full')
    expect(t.captures().filter((c) => !c.id || c.id > 0)).toHaveLength(4)
    t.answer(300000)
    const prepared = t.snapshot().shareable!
    expect(prepared).toMatchObject({ quality: 'full' })
    expect(t.snapshot().preparing).toBe(false)

    // Auto Refresh goes on with light pictures; the prepared one stays shareable until it is shared.
    t.advance(1000)
    t.answer()
    expect(t.snapshot().shareable).toBe(prepared)
    expect(t.snapshot().image).not.toBe(prepared)
    t.client.shared()
    expect(t.snapshot().shareable).toBeNull()
  })

  it('a failed or refused full picture ends the preparing state', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    t.client.setAuto(true)
    t.advance(1000)
    t.answer()
    t.advance(1000)
    t.answer()
    t.client.prepareShare()
    t.client.handle({ type: 'screen.refused', id: t.lastCapture().id, error: 'locked' })
    expect(t.snapshot()).toMatchObject({ preparing: false, shareable: null, problem: 'locked' })
  })

  it('turning Screen Preview off on the PC lets go of every picture this phone has', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    const url = t.snapshot().image!.url
    t.client.handle({ type: 'screen.state', enabled: false, displays: [] })
    expect(t.snapshot()).toMatchObject({ image: null, shareable: null, preparing: false, problem: 'disabled' })
    expect(t.urls.revoked).toContain(url)
  })

  it('a disconnection keeps the picture (and Save/Share) but asks for nothing', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    t.client.sessionEnded()
    expect(t.snapshot().shareable).toBe(t.snapshot().image)
    t.client.prepareShare()
    expect(t.snapshot().preparing).toBe(false)
  })
})
