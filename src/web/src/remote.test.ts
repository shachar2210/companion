import { describe, expect, it } from 'vitest'
import { BUTTON_ANSWER_TIMEOUT_MS, BUTTON_RESULT_MS, ButtonsClient, buttonErrorText, tile } from './buttons'
import { MEDIA_POLL_MS, MEDIA_SETTLE_MS, MediaClient, VOLUME_SEND_MS, clock, type MediaEnvironment } from './nowPlaying'
import { PowerClient, asks, confirmText, powerResultText } from './power'
import { NEW_TIMER, PRESENT_KEYS, elapsed, pause, phase, reset, start, timerText } from './presentation'
import type { ClientMessage } from './protocol'

/** Timers driven by hand: `advance(ms)` runs what is due, in order. */
function fakeTime() {
  let now = 1_000_000
  let next = 1
  const timers = new Map<number, { at: number; every?: number; callback: () => void }>()
  return {
    now: () => now,
    setTimeout: (callback: () => void, ms: number) => {
      timers.set(next, { at: now + ms, callback })
      return next++
    },
    setInterval: (callback: () => void, ms: number) => {
      timers.set(next, { at: now + ms, every: ms, callback })
      return next++
    },
    clearTimeout: (handle: unknown) => void timers.delete(handle as number),
    clearInterval: (handle: unknown) => void timers.delete(handle as number),
    advance(ms: number) {
      const end = now + ms
      for (;;) {
        const due = [...timers.entries()].filter(([, t]) => t.at <= end).sort((a, b) => a[1].at - b[1].at)[0]
        if (!due) break
        const [id, timer] = due
        now = timer.at
        if (timer.every) timer.at += timer.every
        else timers.delete(id)
        timer.callback()
      }
      now = end
    },
    pending: () => timers.size,
  }
}

const BUTTONS = [
  { id: 'b1Xk2pQ7', label: 'Music', kind: 'app', color: 'green', image: 'iVBORw0KGgo=' },
  { id: 'Lm4-Rt_8', label: 'Downloads', kind: 'folder', color: 'yellow', icon: 'download' },
  { id: '4Pz8Wm1R', label: 'Mute mic', kind: 'keys', color: 'purple', icon: 'mic-off', hint: 'Win+Alt+K' },
]

describe('the owner\'s buttons (M2.5)', () => {
  const setup = () => {
    const sent: ClientMessage[] = []
    const time = fakeTime()
    const client = new ButtonsClient({ send: (m) => sent.push(m) }, time)
    client.sessionStarted(['buttons'])
    client.handle({ type: 'buttons.state', buttons: BUTTONS })
    return { sent, time, client }
  }

  it('presses a button by its id only, and shows the answer for a moment', () => {
    const { sent, time, client } = setup()
    expect(client.press('4Pz8Wm1R')).toBe(true)
    expect(sent).toEqual([{ type: 'buttons.run', id: '4Pz8Wm1R', req: 1 }])
    expect(client.getSnapshot().presses['4Pz8Wm1R']).toEqual({ req: 1, state: 'pending' })
    expect(client.press('4Pz8Wm1R')).toBe(false) // One press of a button at a time.

    client.handle({ type: 'buttons.result', req: 1, id: '4Pz8Wm1R', ok: true })
    expect(client.getSnapshot().presses['4Pz8Wm1R']?.state).toBe('done')
    time.advance(BUTTON_RESULT_MS)
    expect(client.getSnapshot().presses['4Pz8Wm1R']).toBeUndefined()
  })

  it('says why a press failed, gives up on a PC that never answers, and ignores answers to older presses', () => {
    const { time, client } = setup()
    client.press('Lm4-Rt_8')
    client.handle({ type: 'buttons.result', req: 1, id: 'Lm4-Rt_8', ok: false, error: 'missing' })
    expect(client.getSnapshot().presses['Lm4-Rt_8']).toEqual({ req: 1, state: 'failed', error: 'missing' })
    expect(buttonErrorText('missing')).toContain('isn’t on the PC')

    time.advance(BUTTON_RESULT_MS)
    client.press('Lm4-Rt_8')
    client.handle({ type: 'buttons.result', req: 1, id: 'Lm4-Rt_8', ok: true }) // An old answer: nothing changes.
    expect(client.getSnapshot().presses['Lm4-Rt_8']?.state).toBe('pending')
    time.advance(BUTTON_ANSWER_TIMEOUT_MS)
    expect(client.getSnapshot().presses['Lm4-Rt_8']).toEqual({ req: 2, state: 'failed', error: 'no_answer' })
  })

  it('never presses without the feature or a button the PC listed, and says a press cut off by the connection may not have happened', () => {
    const { sent, client } = setup()
    expect(client.press('NotThere')).toBe(false)
    client.press('b1Xk2pQ7')
    client.sessionEnded()
    expect(client.getSnapshot().presses['b1Xk2pQ7']).toEqual({ req: 1, state: 'failed', error: 'disconnected' })
    expect(client.press('b1Xk2pQ7')).toBe(false)
    client.sessionStarted([])
    expect(client.getSnapshot().buttons).toBeNull()
    expect(sent).toHaveLength(1)
  })

  it('shows a kind or color from a newer PC as the plainest one', () => {
    expect(tile({ id: 'b1Xk2pQ7', label: 'New', kind: 'macro', color: 'gold' })).toMatchObject({ kind: 'app', color: 'gray' })
  })

  it('forgets presses of buttons the owner removed', () => {
    const { client } = setup()
    client.press('b1Xk2pQ7')
    client.handle({ type: 'buttons.state', buttons: BUTTONS.slice(1) })
    expect(client.getSnapshot().presses).toEqual({})
  })
})

describe('Now Playing (M2.5)', () => {
  const setup = () => {
    const sent: ClientMessage[] = []
    const time = fakeTime()
    const urls: string[] = []
    const env: MediaEnvironment = { ...time, createUrl: (b64) => `blob:${b64}`, revokeUrl: (url) => void urls.push(url) }
    const client = new MediaClient({ send: (m) => sent.push(m) }, env)
    client.sessionStarted(['media'])
    return { sent, time, client, urls }
  }
  const playing = { title: 'Night Drive', artist: 'The Example Band', status: 'playing', positionMs: 60_000, durationMs: 200_000, canPlay: false, canPause: true, canNext: true, canPrevious: true, canSeek: true, art: 'a1' }

  it('asks only while the page is open, about once a second', () => {
    const { sent, time, client } = setup()
    expect(sent).toEqual([])
    const stop = client.watch()
    expect(sent).toEqual([{ type: 'media.get' }])
    time.advance(MEDIA_POLL_MS * 3)
    expect(sent.filter((m) => m.type === 'media.get')).toHaveLength(4)
    stop()
    time.advance(MEDIA_POLL_MS * 5)
    expect(sent.filter((m) => m.type === 'media.get')).toHaveLength(4)
    expect(time.pending()).toBe(0)
  })

  it('asks for the Lock Screen controls at their own pace, and in the background for them alone (M2.6)', () => {
    const { sent, time, client } = setup()
    const gets = () => sent.filter((m) => m.type === 'media.get').length
    const controls = client.follow(2500)
    expect(gets()).toBe(1)
    time.advance(5000)
    expect(gets()).toBe(3)
    expect(client.getSnapshot().pageOpen).toBe(false)

    const close = client.watch() // The page wants to know sooner: an answer now, then every second.
    expect(client.getSnapshot().pageOpen).toBe(true)
    expect(gets()).toBe(4)
    time.advance(3000)
    expect(gets()).toBe(7)
    client.pageHidden(true)
    expect(client.getSnapshot().pageOpen).toBe(true)
    expect(gets()).toBe(7) // Slower from here on: no extra question.
    time.advance(5000)
    expect(gets()).toBe(9)
    controls.pace(5000)
    time.advance(5000)
    expect(gets()).toBe(10)
    controls.stop()
    controls.stop()
    time.advance(10_000)
    expect(gets()).toBe(10) // The open page asks nothing in the background.
    expect(time.pending()).toBe(0)
    client.pageHidden(false)
    expect(gets()).toBe(11)
    close()
    expect(time.pending()).toBe(0)
  })

  it('shows the artwork the PC sent once, plays the position forward, and lets the artwork go when the session ends', () => {
    const { time, client, urls } = setup()
    client.watch()
    client.handle({ type: 'media.art', id: 'a1', mime: 'image/jpeg', data: 'AAAA' })
    client.handle({ type: 'media.state', session: playing, volume: { level: 40, muted: false } })
    expect(client.getSnapshot().art).toBe('blob:AAAA')
    time.advance(2500)
    expect(client.position()).toBe(62_500)
    client.handle({ type: 'media.state', session: { ...playing, status: 'paused', positionMs: 62_500 }, volume: { level: 40, muted: false } })
    time.advance(5000)
    expect(client.position()).toBe(62_500)
    client.sessionEnded()
    expect(urls).toEqual(['blob:AAAA'])
    expect(client.getSnapshot().session).toBeNull()
  })

  it('follows a tap at once, and the PC\'s older answers don\'t undo it', () => {
    const { sent, time, client } = setup()
    client.watch()
    client.handle({ type: 'media.state', session: playing, volume: { level: 40, muted: false } })
    client.control('toggle')
    expect(sent.at(-1)).toEqual({ type: 'media.control', action: 'toggle' })
    expect(client.getSnapshot().session?.status).toBe('paused')
    client.handle({ type: 'media.state', session: playing, volume: { level: 40, muted: false } }) // Before the app caught up.
    expect(client.getSnapshot().session?.status).toBe('paused')
    time.advance(MEDIA_SETTLE_MS)
    client.handle({ type: 'media.state', session: playing, volume: { level: 40, muted: false } })
    expect(client.getSnapshot().session?.status).toBe('playing')
    client.control('seek', 30_400.6)
    expect(sent.at(-1)).toEqual({ type: 'media.control', action: 'seek', positionMs: 30_401 })
  })

  it('sends a volume slider at most every 100 ms, and always its last value', () => {
    const { sent, time, client } = setup()
    client.watch()
    client.handle({ type: 'media.state', session: null, volume: { level: 40, muted: false } })
    for (const level of [41, 45, 50, 57, 63]) {
      client.setVolume(level)
      time.advance(20)
    }
    time.advance(VOLUME_SEND_MS)
    const volumes = sent.filter((m) => m.type === 'media.volume')
    expect(volumes.length).toBeLessThanOrEqual(2)
    expect(volumes.at(-1)).toMatchObject({ type: 'media.volume', level: 63 })
    expect(client.getSnapshot().volume).toEqual({ level: 63, muted: false })
  })

  it('writes positions as a clock does', () => {
    expect(clock(0)).toBe('0:00')
    expect(clock(61_900)).toBe('1:01')
    expect(clock(3_725_000)).toBe('1:02:05')
  })
})

describe('power (M2.5)', () => {
  it('offers only what the PC says, asks first for what ends the PC\'s session, and counts down a shutdown', () => {
    const sent: ClientMessage[] = []
    let now = 5000
    const client = new PowerClient({ send: (m) => sent.push(m) }, () => now)
    client.sessionStarted(['power'])
    client.handle({ type: 'power.state', enabled: true, actions: ['shutdown', 'lock', 'teleport', 'hibernate'] })
    expect(client.getSnapshot().actions).toEqual(['lock', 'hibernate', 'shutdown']) // This page's order; unknown ones dropped.
    expect(client.run('sleep')).toBe(false)
    expect(asks('lock')).toBe(false)
    expect(asks('shutdown')).toBe(true)
    expect(confirmText('shutdown').body).toContain('30 seconds')

    expect(client.run('shutdown')).toBe(true)
    expect(sent).toEqual([{ type: 'power.run', action: 'shutdown' }])
    client.handle({ type: 'power.state', enabled: true, actions: ['lock', 'hibernate', 'shutdown'], pending: { action: 'shutdown', remainingMs: 29_500 } })
    client.handle({ type: 'power.result', action: 'shutdown', ok: true })
    now += 10_000
    expect(client.remaining()).toBe(20)
    expect(client.cancel()).toBe(true)
    client.handle({ type: 'power.result', action: 'cancel', ok: true })
    expect(powerResultText(client.getSnapshot().last)).toBe('Cancelled: the PC stays on.')
  })

  it('says when the owner turned it off on the PC', () => {
    const client = new PowerClient({ send: () => undefined })
    client.sessionStarted(['power'])
    client.handle({ type: 'power.state', enabled: false, actions: [] })
    expect(client.run('lock')).toBe(false)
    expect(powerResultText({ action: 'lock', ok: false, error: 'disabled' })).toContain('Settings › Power')
  })
})

describe('the presentation remote (M2.5)', () => {
  it('counts the talk, pauses and resets, and warns near its end', () => {
    let timer = start(NEW_TIMER, 0)
    expect(phase(NEW_TIMER, 0)).toBe('idle')
    expect(timerText(timer, 65_000)).toBe('01:05')
    timer = pause(timer, 65_000)
    expect(elapsed(timer, 999_000)).toBe(65_000)
    timer = start({ ...reset(timer), lengthMs: 10 * 60_000 }, 0)
    expect(phase(timer, 60_000)).toBe('running')
    expect(timerText(timer, 60_000)).toBe('09:00')
    expect(phase(timer, 8 * 60_000 + 1)).toBe('soon') // The last two minutes.
    expect(phase(timer, 10 * 60_000 + 5000)).toBe('over')
    expect(timerText(timer, 10 * 60_000 + 5000)).toBe('+00:05')
    const short = start({ ...NEW_TIMER, lengthMs: 3 * 60_000 }, 0)
    expect(phase(short, 2 * 60_000 - 1)).toBe('running')
    expect(phase(short, 2 * 60_000)).toBe('soon') // A short talk warns in its last minute.
  })

  it('presses the keys a clicker sends', () => {
    expect(PRESENT_KEYS.next.chords).toEqual([['PageDown']])
    expect(PRESENT_KEYS.back.chords).toEqual([['PageUp']])
    expect(PRESENT_KEYS.here.chords).toEqual([['shift', 'F5']])
  })
})

describe('Now Playing keeps only recent artwork (M2.5)', () => {
  it('lets older pictures go in a long listening session, but never the one on screen', async () => {
    const { MediaClient, ART_KEPT } = await import('./nowPlaying')
    const revoked: string[] = []
    let made = 0
    const time = { now: () => 0, setInterval: () => 0, clearInterval: () => undefined, setTimeout: () => 0, clearTimeout: () => undefined }
    const client = new MediaClient({ send: () => undefined }, { ...time, createUrl: () => `blob:${++made}`, revokeUrl: (u) => void revoked.push(u) })
    client.sessionStarted(['media'])
    client.handle({ type: 'media.art', id: 'first', mime: 'image/jpeg', data: 'AAAA' })
    client.handle({ type: 'media.state', session: { title: 'One', status: 'playing', canPlay: true, canPause: true, canNext: true, canPrevious: true, canSeek: false, art: 'first' }, volume: null })
    for (let i = 0; i < ART_KEPT + 3; i++) client.handle({ type: 'media.art', id: `a${i}`, mime: 'image/jpeg', data: 'AAAA' })
    expect(revoked).toHaveLength(4) // Twelve pictures, eight kept.
    expect(revoked).not.toContain('blob:1') // The picture on screen stays.
    expect(client.getSnapshot().art).toBe('blob:1')
  })
})
