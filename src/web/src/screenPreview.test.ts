import { describe, expect, it } from 'vitest'
import { SCREEN_AUTO_REFRESH_MS, SCREEN_CAPTURE_TIMEOUT_MS, SCREEN_CLICK_MAX_AGE_MS, SCREEN_POINT_MAX_AGE_MS, type ClientMessage } from './protocol'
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

  /**
   * The PC answers the last capture with a picture of `bytes` bytes, and (unless `shown` is false) the page shows it
   * right away, as the preview's image reports when it loaded.
   */
  const answer = (bytes = 40000, id = lastCapture().id, display = lastCapture().display, shown = true) => {
    const parts = Math.ceil(bytes / 32768)
    client.handle({ type: 'screen.frame', id, display, width: 1920, height: 1080, format: 'jpeg', bytes, parts, displays: DISPLAYS })
    for (let part = 0; part < parts; part++) client.binary(new ArrayBuffer(Math.min(32768, bytes - part * 32768)))
    const url = client.getSnapshot().image?.url
    if (shown && url) client.pictureShown(url)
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

  it('in the background nobody views it, though the session goes on; in front a fresh picture follows (M2.6)', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    t.client.setAuto(true)
    t.advance(SCREEN_AUTO_REFRESH_MS)
    const asked = t.lastCapture() // On its way when Companion leaves.
    t.sent.length = 0
    t.client.background(true)
    t.client.background(true)
    expect(t.sent).toEqual([{ type: 'screen.close' }])
    expect(t.snapshot()).toMatchObject({ open: true, auto: false, loading: false })
    const shown = t.snapshot().image
    t.answer(40000, asked.id, 0, false) // It arrives all the same, and is dropped.
    expect(t.snapshot().image).toBe(shown)
    t.client.refresh()
    t.client.prepareShare()
    t.client.liveChanged(true)
    t.client.liveChanged(false) // Live stops as Companion leaves: no picture is asked for in its place.
    expect(t.client.pointAtLive(1, 0, 0.5, 0.5)).toBe('unavailable')
    t.advance(60_000)
    expect(t.sent).toHaveLength(1)

    t.client.background(false)
    expect(t.sent.slice(1)).toEqual([{ type: 'screen.open' }])
    t.client.handle({ type: 'screen.state', enabled: true, displays: DISPLAYS })
    expect(t.lastCapture().id).toBeGreaterThan(asked.id)
    t.answer()
    expect(t.snapshot().image).not.toBe(shown)
  })

  it('leaving ends a tap still waiting for its answer, and a picture being made to share (M2.6)', () => {
    const t = setup()
    t.openEnabled()
    t.answer()
    expect(t.client.pointAt(t.snapshot().image!, 0.5, 0.5)).toBe('ok')
    t.client.setAuto(true)
    t.advance(SCREEN_AUTO_REFRESH_MS)
    t.answer() // A light picture: sharing wants a full one.
    t.client.prepareShare()
    expect(t.snapshot()).toMatchObject({ preparing: true, pointing: { state: 'pending' } })
    t.client.background(true)
    expect(t.snapshot()).toMatchObject({ preparing: false, pointing: null })
  })

  it('a session that starts in the background doesn\'t view the screen until Companion is in front (M2.6)', () => {
    const t = setup()
    t.openEnabled()
    t.client.background(true)
    t.client.sessionEnded()
    t.sent.length = 0
    t.client.sessionStarted(['screen'])
    expect(t.sent).toEqual([])
    t.client.background(false)
    expect(t.sent).toEqual([{ type: 'screen.open' }])

    const closed = setup()
    closed.client.background(true)
    closed.client.background(false)
    expect(closed.sent).toEqual([])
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

    // A slow picture (3 s): nothing more is asked meanwhile; then the connection stays idle about as long as pictures
    // took lately (300 and 3000 ms, smoothed: 1650 ms), so the touchpad's messages find it free.
    t.advance(3000)
    expect(t.captures()).toHaveLength(2)
    t.answer()
    t.advance(1649)
    expect(t.captures()).toHaveLength(2)
    t.advance(1)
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

describe('Screen Preview Auto Refresh rates (M2.1)', () => {
  /** Auto Refresh at `rate`, the first (full) picture answered; returns the helpers. */
  const auto = (rate: number) => {
    const t = setup()
    t.client.setAutoRate(rate)
    t.openEnabled()
    t.client.setAuto(true)
    t.advance(50)
    t.answer()
    return t
  }

  /** Answers each capture `ms` after it was asked for, for `total` ms; returns the times captures were asked for. */
  const run = (t: ReturnType<typeof setup>, ms: number, total: number, startAt = 0) => {
    const asked: number[] = []
    let clock = startAt
    let answered = t.captures().length
    const until = startAt + total
    while (clock < until) {
      // Step to the next capture, then answer it after `ms`.
      for (let i = 0; i < 10_000 && t.captures().length === answered && clock < until; i++) {
        t.advance(1)
        clock += 1
      }
      if (t.captures().length === answered) break
      asked.push(clock)
      t.advance(ms)
      clock += ms
      t.answer()
      answered = t.captures().length
    }
    return asked
  }

  it('starts at once a second (the default) and offers 1, 2 and 4; anything else is ignored', () => {
    const t = setup()
    expect(t.snapshot().rate).toBe(1)
    for (const wrong of [0, 3, 5, 8, Number.NaN, '4' as unknown as number]) t.client.setAutoRate(wrong)
    expect(t.snapshot().rate).toBe(1)
    t.client.setAutoRate(4)
    expect(t.snapshot().rate).toBe(4)
    // The choice survives closing and opening the preview.
    t.openEnabled()
    t.client.close()
    t.client.open()
    expect(t.snapshot().rate).toBe(4)
  })

  it('at 4 a second asks every 250 ms when pictures come quickly, always light pictures, one at a time', () => {
    const t = auto(4)
    const before = t.captures().length
    const asked = run(t, 60, 3000, 50)
    const gaps = asked.slice(1).map((at, i) => at - asked[i]!)
    expect(gaps.every((gap) => gap === 250)).toBe(true)
    expect(asked.length).toBeGreaterThanOrEqual(11)
    expect(t.captures().slice(before).every((c) => c.quality === 'preview')).toBe(true)
    expect(t.snapshot().achievedRate).toBeCloseTo(4, 1)
  })

  it('2 a second asks every 500 ms', () => {
    const t = auto(2)
    const asked = run(t, 60, 3000, 50)
    expect(asked.slice(1).map((at, i) => at - asked[i]!).every((gap) => gap === 500)).toBe(true)
  })

  it('never overlaps: while a picture is on its way nothing more is asked, however long it takes', () => {
    const t = auto(4)
    t.advance(250)
    const count = t.captures().length
    t.advance(10_000)
    expect(t.captures()).toHaveLength(count)
  })

  it('slows down by itself when pictures take long, saying so, and speeds up again when they are quick', () => {
    const t = auto(4)
    // 400 ms a picture (a slow connection): the connection stays idle as long again, so about 1.25 a second.
    const slow = run(t, 400, 6000, 50)
    const slowGaps = slow.slice(-4).map((at, i, all) => (i === 0 ? 0 : at - all[i - 1]!)).slice(1)
    expect(slowGaps.every((gap) => gap >= 790 && gap <= 810)).toBe(true)
    expect(t.snapshot().achievedRate!).toBeLessThan(4 * 0.8)
    // Quick again (60 ms): back to every 250 ms within a few pictures.
    const quick = run(t, 60, 3000, 6050)
    const lastGaps = quick.slice(-4).map((at, i, all) => (i === 0 ? 0 : at - all[i - 1]!)).slice(1)
    expect(lastGaps.every((gap) => gap === 250)).toBe(true)
  })

  it('waits for the picture to show before asking for the next, so a phone that cannot keep up slows it down', () => {
    const t = auto(4)
    t.advance(250)
    expect(t.lastCapture().quality).toBe('preview')
    const count = t.captures().length
    t.advance(50)
    t.answer(40000, t.lastCapture().id, 0, false) // Arrived, not shown yet.
    t.advance(500)
    expect(t.captures()).toHaveLength(count)
    t.client.pictureShown('blob:test/elsewhere') // Another picture's URL changes nothing.
    t.advance(10)
    expect(t.captures()).toHaveLength(count)
    t.client.pictureShown(t.snapshot().image!.url)
    expect(t.snapshot().shownMs).toBe(510)
    // Shown 610 ms after it was asked for: the connection rests about as long (smoothed with the first picture's 50 ms:
    // 330 ms), rather than the 250 ms pace.
    t.advance(329)
    expect(t.captures()).toHaveLength(count)
    t.advance(1)
    expect(t.captures()).toHaveLength(count + 1)
  })

  it('a picture that never shows (a hidden page) counts as shown after a second, and as slow', () => {
    const t = auto(4)
    t.advance(250)
    const count = t.captures().length
    t.advance(50)
    t.answer(40000, t.lastCapture().id, 0, false)
    t.advance(999)
    expect(t.captures()).toHaveLength(count)
    t.advance(1)
    // Shown (by the wait) 1050 ms after it was asked for: the next waits about as long again.
    expect(t.captures()).toHaveLength(count)
    t.advance(600)
    expect(t.captures()).toHaveLength(count + 1)
  })

  it('changing the rate while Auto Refresh runs applies to the next picture', () => {
    const t = auto(1)
    // Next one due 1 s after the first started; switching to 4 a second brings it forward.
    t.client.setAutoRate(4)
    t.advance(200)
    expect(t.captures()).toHaveLength(2)
    t.advance(60)
    t.answer()
    t.client.setAutoRate(1)
    t.advance(900)
    expect(t.captures()).toHaveLength(2)
    t.advance(100)
    expect(t.captures()).toHaveLength(3)
  })

  it('at 4 a second the app going to the background, closing or a disconnection stops it at once and leaves no timer', () => {
    for (const stop of ['hidden', 'close', 'disconnect'] as const) {
      const t = auto(4)
      run(t, 60, 1000, 50)
      t.advance(10)
      if (stop === 'hidden') t.client.pageHidden()
      if (stop === 'close') t.client.close()
      if (stop === 'disconnect') t.client.sessionEnded()
      const count = t.captures().length
      t.advance(10_000)
      expect(t.captures()).toHaveLength(count)
      expect(t.snapshot().auto).toBe(false)
      if (stop !== 'disconnect') expect(t.timers.size).toBe(0)
    }
  })

  it('a refusal (locked PC) at 4 a second keeps asking only at the chosen pace, never faster', () => {
    const t = auto(4)
    t.advance(250)
    t.client.handle({ type: 'screen.refused', id: t.lastCapture().id, error: 'locked' })
    // Refused 50 ms after it was asked for: the next one starts 250 ms after the refused one did, not sooner.
    const count = t.captures().length
    t.advance(199)
    expect(t.captures()).toHaveLength(count)
    t.advance(1)
    expect(t.captures()).toHaveLength(count + 1)
  })
})

describe('Screen Preview Interact mode: pointing from the picture (M2.1)', () => {
  /** Open, the first picture arrived; returns the helpers and that picture. */
  const ready = () => {
    const t = setup()
    t.openEnabled()
    t.advance(100)
    t.answer()
    return { ...t, image: t.snapshot().image! }
  }
  const points = (t: ReturnType<typeof setup>) => t.sent.filter((m): m is Extract<ClientMessage, { type: 'screen.point' }> => m.type === 'screen.point')

  it('sends the tapped picture, the spot as fractions and the action (a tap clicks, a long press only moves); the PC answers', () => {
    const t = ready()
    expect(t.client.pointAt(t.image, 0.25, 0.5)).toBe('ok')
    expect(points(t)).toEqual([{ type: 'screen.point', id: 1, frame: t.image.id, x: 0.25, y: 0.5, action: 'click' }])
    t.client.handle({ type: 'screen.pointed', id: 1 })
    expect(t.client.pointAt(t.snapshot().image!, 0.25, 0.5, 'move')).toBe('ok')
    expect(points(t)[1]).toMatchObject({ id: 2, action: 'move' })
    // The click is the PC's to do (one checked batch there): the phone sends no button of its own.
    expect(t.sent.some((m) => m.type.startsWith('input.'))).toBe(false)
    expect(t.snapshot().pointing).toMatchObject({ id: 2, state: 'pending', x: 0.25, y: 0.5, live: false })
    t.client.handle({ type: 'screen.pointed', id: 1 }) // An older answer changes nothing.
    expect(t.snapshot().pointing).toMatchObject({ id: 2, state: 'pending' })
    t.client.handle({ type: 'screen.pointed', id: 2 })

    t.client.handle({ type: 'screen.pointed', id: 1 })
    expect(t.snapshot().pointing).toMatchObject({ state: 'moved', error: null })
  })

  it('after the pointer moved, one fresh picture follows (without Auto Refresh), so the owner can check it', () => {
    const t = ready()
    const before = t.captures().length
    t.client.pointAt(t.image, 0.5, 0.5)
    t.client.handle({ type: 'screen.pointed', id: 1 })
    expect(t.captures()).toHaveLength(before + 1)
    expect(t.lastCapture().quality).toBe('full')
    // A new picture never triggers anything else: no pointing, no click.
    t.answer()
    expect(points(t)).toHaveLength(1)
    expect(t.sent.some((m) => m.type.startsWith('input.'))).toBe(false)
  })

  it('a double tap is one screen.point with action double, on a still picture or a live frame', () => {
    const t = ready()
    expect(t.client.pointAt(t.image, 0.25, 0.5, 'double')).toBe('ok')
    expect(points(t)).toEqual([{ type: 'screen.point', id: 1, frame: t.image.id, x: 0.25, y: 0.5, action: 'double' }])
    t.client.handle({ type: 'screen.pointed', id: 1 })
    expect(t.client.pointAtLive(7, t.image.display, 0.5, 0.5, 'double')).toBe('ok')
    expect(points(t).at(-1)).toEqual({ type: 'screen.point', id: 2, live: 7, x: 0.5, y: 0.5, action: 'double' })
  })

  it('one pointing at a time: a tap while one is unanswered is ignored', () => {
    const t = ready()
    t.client.pointAt(t.image, 0.5, 0.5)
    expect(t.client.pointAt(t.image, 0.6, 0.6)).toBe('busy')
    expect(points(t)).toHaveLength(1)
    t.client.handle({ type: 'screen.point_refused', id: 1, error: 'locked' })
    expect(t.client.pointAt(t.image, 0.6, 0.6)).toBe('ok')
  })

  it('a picture older than the limit is never used: 3 s for a click, 5 s for a hover; a fresh one is fetched instead', () => {
    const t = ready() // Arrived 100 ms after it was asked for: at most 100 ms old on arrival.
    t.advance(SCREEN_CLICK_MAX_AGE_MS - 100)
    expect(t.client.pointCheck()).toBe('ok')
    t.advance(1)
    expect(t.client.pointCheck(t.image, 'click')).toBe('stale')
    expect(t.client.pointCheck(t.image, 'double')).toBe('stale') // A double click is a click.
    expect(t.client.pointCheck(t.image, 'move')).toBe('ok')
    t.advance(SCREEN_POINT_MAX_AGE_MS - SCREEN_CLICK_MAX_AGE_MS)
    const before = t.captures().length
    expect(t.client.pointAt(t.image, 0.5, 0.5, 'move')).toBe('stale')
    expect(points(t)).toHaveLength(0)
    expect(t.captures()).toHaveLength(before + 1) // The fresh picture, for the owner to tap again.
    t.answer()
    expect(t.client.pointAt(t.snapshot().image!, 0.5, 0.5)).toBe('ok')
  })

  it('a picture whose request took long counts as older (its capture could have happened early)', () => {
    const t = setup()
    t.openEnabled()
    t.advance(4000) // A slow answer: captured anywhere in these 4 s.
    t.answer()
    t.advance(1001)
    expect(t.client.pointCheck()).toBe('stale')
  })

  it('no pointing before a picture, from another display\'s picture, or while something is wrong', () => {
    const t = setup()
    t.client.open()
    expect(t.client.pointCheck()).toBe('unavailable') // The PC hasn't said it is allowed.
    t.client.handle({ type: 'screen.state', enabled: true, displays: DISPLAYS })
    expect(t.client.pointCheck()).toBe('no_picture')
    t.answer()
    const first = t.snapshot().image!
    t.client.selectDisplay(1) // Display 2 asked for: display 1's picture no longer counts.
    expect(t.client.pointAt(first, 0.5, 0.5)).toBe('no_picture')
    t.answer()
    expect(t.client.pointCheck()).toBe('ok')
    t.client.refresh()
    t.client.handle({ type: 'screen.refused', id: t.lastCapture().id, error: 'locked' })
    expect(t.client.pointCheck()).toBe('unavailable') // Locked: the picture shown is an older one.
    expect(points(t)).toHaveLength(0)
  })

  it('a point outside the picture is never sent', () => {
    const t = ready()
    for (const [x, y] of [[1, 0.5], [-0.01, 0.5], [0.5, 1], [Number.NaN, 0.5]] as const) expect(t.client.pointAt(t.image, x, y)).toBe('no_picture')
    expect(points(t)).toHaveLength(0)
  })

  it('the PC refusing a stale picture or a changed display brings a fresh one; other refusals do not', () => {
    for (const [error, fresh] of [['stale', true], ['display_changed', true], ['locked', false], ['button_held', false], ['failed', false]] as const) {
      const t = ready()
      const before = t.captures().length
      t.client.pointAt(t.image, 0.5, 0.5)
      t.client.handle({ type: 'screen.point_refused', id: 1, error })
      expect(t.snapshot().pointing).toMatchObject({ state: 'refused', error })
      expect(t.captures()).toHaveLength(before + (fresh ? 1 : 0))
    }
  })

  it('an answer that never comes ends as a timeout; a late one changes nothing', () => {
    const t = ready()
    t.client.pointAt(t.image, 0.5, 0.5)
    t.advance(5000)
    expect(t.snapshot().pointing).toMatchObject({ state: 'refused', error: 'timeout' })
    t.client.handle({ type: 'screen.pointed', id: 1 })
    expect(t.snapshot().pointing).toMatchObject({ state: 'refused', error: 'timeout' })
  })

  it('closing, a disconnection or the PC turning Screen Preview off forgets the pointing; answers after that are ignored', () => {
    for (const stop of ['close', 'disconnect', 'off'] as const) {
      const t = ready()
      t.client.pointAt(t.image, 0.5, 0.5)
      if (stop === 'close') t.client.close()
      if (stop === 'disconnect') t.client.sessionEnded()
      if (stop === 'off') t.client.handle({ type: 'screen.state', enabled: false, displays: [] })
      expect(t.snapshot().pointing).toBeNull()
      t.client.handle({ type: 'screen.pointed', id: 1 })
      expect(t.snapshot().pointing).toBeNull()
      expect(t.client.pointCheck(t.image)).not.toBe('ok')
      if (stop !== 'disconnect') expect(t.timers.size).toBe(0)
    }
  })

  it('works alongside Auto Refresh at 4 a second: pointing never waits for pictures and adds no requests of its own', () => {
    const t = ready()
    t.client.setAutoRate(4)
    t.client.setAuto(true)
    t.advance(250)
    const inFlight = t.lastCapture().id
    // A picture is on its way; the owner taps the one on screen.
    expect(t.client.pointAt(t.snapshot().image!, 0.3, 0.3)).toBe('ok')
    t.client.handle({ type: 'screen.pointed', id: 1 })
    expect(t.lastCapture().id).toBe(inFlight) // Auto Refresh brings the next picture; nothing extra is asked for.
    t.answer()
    expect(t.snapshot().image!.id).toBe(inFlight)
  })
})

describe('Screen Preview clicks and Live (M2.2)', () => {
  const ready = () => {
    const t = setup()
    t.openEnabled()
    t.advance(100)
    t.answer()
    return { ...t, image: t.snapshot().image! }
  }
  const points = (t: ReturnType<typeof setup>) => t.sent.filter((m): m is Extract<ClientMessage, { type: 'screen.point' }> => m.type === 'screen.point')

  it('a tap on a live frame names the frame (live), not a picture, and clicks', () => {
    const t = ready()
    t.client.liveChanged(true)
    expect(t.client.pointAtLive(42, 1, 0.5, 0.25)).toBe('ok')
    expect(points(t)).toEqual([{ type: 'screen.point', id: 1, live: 42, x: 0.5, y: 0.25, action: 'click' }])
    expect(t.snapshot().pointing).toMatchObject({ frame: 42, live: true, display: 1, action: 'click' })
    expect(t.client.pointAtLive(43, 1, 0.5, 0.25)).toBe('busy') // One at a time.
  })

  it('Live stops Auto Refresh, needs a picture made for Save/Share, and asks no picture after a click (Live shows it)', () => {
    const t = ready()
    t.client.setAuto(true)
    t.client.liveChanged(true)
    expect(t.snapshot()).toMatchObject({ auto: false, shareable: null })
    const before = t.captures().length
    t.client.pointAtLive(7, 0, 0.5, 0.5)
    t.client.handle({ type: 'screen.pointed', id: 1 })
    expect(t.captures()).toHaveLength(before)
    // Share during Live gets a full picture ready first, even though the last still picture was full.
    t.client.prepareShare()
    expect(t.lastCapture().quality).toBe('full')
    t.answer()
    expect(t.snapshot().shareable).not.toBeNull()
  })

  it('during Live a full picture fetched for another reason (another display) is not offered for Save/Share', () => {
    const t = ready()
    t.client.liveChanged(true)
    t.client.selectDisplay(1)
    t.answer()
    expect(t.lastCapture().quality).toBe('full')
    expect(t.snapshot().shareable).toBeNull()
  })

  it('leaving Live brings a fresh picture rather than the one from before it', () => {
    const t = ready()
    t.client.liveChanged(true)
    const before = t.captures().length
    t.client.liveChanged(false)
    expect(t.captures()).toHaveLength(before + 1)
    expect(t.lastCapture().quality).toBe('full')
  })

  it('a click refused because the window changed brings a fresh picture to look at', () => {
    const t = ready()
    t.client.pointAt(t.image, 0.5, 0.5)
    const before = t.captures().length
    t.client.handle({ type: 'screen.point_refused', id: 1, error: 'changed' })
    expect(t.snapshot().pointing).toMatchObject({ state: 'refused', error: 'changed' })
    expect(t.captures()).toHaveLength(before + 1)
  })

  it('pointing on Live needs the preview open and allowed', () => {
    const t = setup()
    expect(t.client.pointAtLive(1, 0, 0.5, 0.5)).toBe('unavailable')
    t.client.open()
    expect(t.client.pointAtLive(1, 0, 0.5, 0.5)).toBe('unavailable') // The PC hasn't said it is allowed.
    expect(points(t)).toHaveLength(0)
  })
})
