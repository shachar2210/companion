import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  END_EMPTY_MS,
  END_LOST_MS,
  END_PAUSED_MS,
  EVENTS_KEPT,
  FAST_FOR_MS,
  FRESH_MS,
  GAP_MS,
  INTERRUPTED_QUIT_MS,
  LOST_SHOWN_AFTER_MS,
  LockScreenControls,
  PAUSED_POLL_MS,
  PLAYING_POLL_MS,
  RESTART_AFTER_MS,
  RESTART_GAP_MS,
  SEEK_GAP_MS,
  START_LIMIT_MS,
  TAP_SETTLE_MS,
  browserLockScreenEnvironment,
  lockScreenText,
  noLockScreen,
  silentWav,
  type LockScreenEnvironment,
  type PlayerCommand,
  type PlayerInfo,
  type PlayerTime,
  type SilentSound,
} from './lockScreen'
import { MEDIA_POLL_MS, MediaClient } from './nowPlaying'
import type { ClientMessage, MediaSession } from './protocol'

const TRACK: MediaSession = { title: 'Night Drive', artist: 'The Example Band', album: 'Late Hours', status: 'playing', positionMs: 60_000, durationMs: 200_000, canPlay: true, canPause: true, canNext: true, canPrevious: true, canSeek: true, art: 'a1' }
const PAUSED: MediaSession = { ...TRACK, status: 'paused' }

/** Lets the promises of the sounds settle. */
const settle = async () => {
  for (let i = 0; i < 6; i++) await Promise.resolve()
}

/**
 * The controls with the real Now Playing client between them and a pretend PC, two pretend sounds, and a pretend system player.
 * The PC answers every `media.get` with `pc.session`; time moves by hand.
 */
function setup({ stored = false, supported = true } = {}) {
  let now = 1_000_000
  let nextTimer = 1
  const timers = new Map<number, { at: number; every?: number; callback: () => void }>()
  const time = {
    now: () => now,
    setTimeout: (callback: () => void, ms: number) => {
      timers.set(nextTimer, { at: now + ms, callback })
      return nextTimer++
    },
    setInterval: (callback: () => void, ms: number) => {
      timers.set(nextTimer, { at: now + ms, every: ms, callback })
      return nextTimer++
    },
    clearTimeout: (handle: unknown) => void timers.delete(handle as number),
    clearInterval: (handle: unknown) => void timers.delete(handle as number),
  }

  // The PC and the connection to it.
  const sent: ClientMessage[] = []
  const pc = { session: TRACK as MediaSession | null, error: undefined as string | undefined, answers: true, follows: true }
  let state: 'ready' | 'away' | 'stopped' = 'ready'
  const linkListeners = new Set<() => void>()
  const media = new MediaClient(
    {
      send: (message) => {
        sent.push(message)
        if (message.type === 'media.get' && pc.answers) media.handle({ type: 'media.state', session: pc.session, volume: { level: 40, muted: false }, ...(pc.error && { error: pc.error }) })
        if (message.type === 'media.control' && pc.follows && pc.session) {
          if (message.action === 'pause') pc.session = { ...pc.session, status: 'paused', positionMs: media.position() }
          if (message.action === 'play') pc.session = { ...pc.session, status: 'playing' }
          if (message.action === 'seek') pc.session = { ...pc.session, positionMs: message.positionMs! }
        }
      },
    },
    { ...time, createUrl: (base64) => `blob:${base64}`, revokeUrl: () => undefined },
  )
  media.sessionStarted(['media'])
  media.handle({ type: 'media.art', id: 'a1', mime: 'image/jpeg', data: 'AAAA' })

  // The phone: two sounds and the system player. `log` is what happened to the sounds, in order.
  const log: string[] = []
  const sounds: (SilentSound & { stop(): void; go(): void })[] = []
  const phone = {
    refuse: null as string | null,
    hangs: false,
    taken: false as boolean | null,
    tapCounts: true,
    info: null as PlayerInfo | null,
    infos: [] as string[],
    time: null as PlayerTime | null,
    times: 0,
    playing: null as boolean | null,
    commands: [] as readonly PlayerCommand[],
    saved: stored,
    run: (() => undefined) as (command: PlayerCommand, positionMs?: number) => void,
  }
  const calls: string[] = []
  const env: LockScreenEnvironment = {
    ...time,
    supported: () => supported,
    load: () => phone.saved,
    save: (on) => (phone.saved = on),
    createSound: (changed) => {
      const name = sounds.length === 0 ? 'keeper' : 'face'
      let playing = false
      const set = (on: boolean) => {
        if (playing === on) return
        playing = on
        changed()
      }
      const sound = {
        load: () => void log.push(`${name} load`),
        play: () => {
          log.push(`${name} play`)
          if (phone.hangs) return new Promise<void>(() => undefined)
          if (phone.refuse) return Promise.reject(Object.assign(new Error('refused'), { name: phone.refuse }))
          set(true)
          return Promise.resolve()
        },
        pause: () => {
          log.push(`${name} pause`)
          set(false)
        },
        release: () => {
          log.push(`${name} release`)
          set(false)
        },
        // What the iPhone does to a sound by itself.
        stop: () => set(false),
        go: () => set(true),
        get playing() {
          return playing
        },
      }
      sounds.push(sound)
      return sound
    },
    tapCounts: () => phone.tapCounts,
    audioTaken: () => phone.taken,
    describe: (info) => {
      phone.info = info
      if (info) phone.infos.push(info.title)
    },
    time: (value) => {
      phone.time = value
      phone.times += 1
    },
    playing: (playing) => (phone.playing = playing),
    commands: (commands, run) => {
      phone.commands = commands
      phone.run = run
    },
  }
  const controls = new LockScreenControls(
    {
      media,
      link: () => ({ state, pc: 'DESKTOP-1' }),
      subscribe: (listener) => {
        linkListeners.add(listener)
        return () => linkListeners.delete(listener)
      },
      rest: () => {
        calls.push('rest')
        if (state === 'ready') link('away')
      },
      wake: () => void calls.push('wake'),
    },
    env,
  )

  function link(next: typeof state) {
    if (state === 'ready' && next !== 'ready') media.sessionEnded()
    const started = state !== 'ready' && next === 'ready'
    state = next
    if (started) {
      media.sessionStarted(['media'])
      media.handle({ type: 'media.art', id: 'a1', mime: 'image/jpeg', data: 'AAAA' })
    }
    for (const listener of linkListeners) listener()
  }

  async function advance(ms: number) {
    const end = now + ms
    for (;;) {
      const due = [...timers.entries()].filter(([, t]) => t.at <= end).sort((a, b) => a[1].at - b[1].at)[0]
      if (!due) break
      const [id, timer] = due
      now = Math.max(now, timer.at) // Overdue after a freeze: it runs once, now, as in a browser.
      if (timer.every) timer.at = now + timer.every
      else timers.delete(id)
      timer.callback()
      await settle()
    }
    now = end
  }

  return {
    controls,
    media,
    pc,
    phone,
    sent,
    log,
    calls,
    link,
    advance,
    keeper: () => sounds[0]!,
    face: () => sounds[1]!,
    phase: () => controls.getSnapshot().phase,
    events: () => controls.getSnapshot().events.map((e) => e.text),
    gets: () => sent.filter((m) => m.type === 'media.get').length,
    controlled: () => sent.filter((m) => m.type === 'media.control').map((m) => (m.type === 'media.control' ? (m.action === 'seek' ? `seek ${m.positionMs}` : m.action) : '')),
    /** Both sounds stopped by the iPhone: a call (`taken`), or headphones that went away. */
    phonePauses: (taken: boolean | null) => {
      phone.taken = taken
      sounds[0]!.stop()
      sounds[1]!.stop()
    },
    timers: () => timers.size,
    /** Time passes, and nothing runs: iOS stopped the page. */
    freeze: (ms: number) => void (now += ms),
  }
}

/** The controls are up for a playing track, with the Media page open. */
async function up(options?: Parameters<typeof setup>[0]) {
  const t = setup(options)
  const close = t.media.watch()
  t.controls.setEnabled(true)
  await settle()
  t.log.length = 0
  return { ...t, closePage: close }
}

describe('turning the Lock Screen controls on (M2.6)', () => {
  it('are off until the owner turns them on: no sound is made, and the PC isn\'t asked for them', async () => {
    const t = setup()
    t.controls.tapped()
    t.media.watch()
    await t.advance(3000)
    expect(t.phase()).toBe('off')
    expect(t.log).toEqual([])
    expect(t.phone.info).toBeNull()
    expect(t.controls.pageHidden()).toBe(false)
  })

  it('the switch brings them up at once: both sounds, the keeper first, and what the PC plays', async () => {
    const t = setup()
    t.media.watch()
    t.controls.setEnabled(true)
    // Within the tap: loaded and started, the face last each time (iOS shows the sound a tap touched last).
    expect(t.log).toEqual(['keeper load', 'face load', 'keeper play', 'face play'])
    expect(t.phone.info).toEqual({ title: 'Night Drive', artist: 'The Example Band', album: 'Late Hours', artwork: 'blob:AAAA' })
    await settle()
    expect(t.phase()).toBe('on')
    expect(t.phone.saved).toBe(true)
    expect(t.phone.playing).toBe(true)
    expect(t.phone.time).toEqual({ durationMs: 200_000, positionMs: 60_000 })
    expect(t.phone.commands).toEqual(['play', 'pause', 'previous', 'next', 'seek'])
  })

  it('come up for a paused PC too when the switch asks for them: the keeper plays on, the face shows paused', async () => {
    const t = setup()
    t.pc.session = PAUSED
    t.media.watch()
    t.controls.setEnabled(true)
    await settle()
    expect(t.phase()).toBe('on')
    expect(t.keeper().playing).toBe(true)
    expect(t.face().playing).toBe(false)
    expect(t.phone.playing).toBe(false)
  })

  it('wait when the PC has nothing, then come up without another tap', async () => {
    const t = setup()
    t.pc.session = null
    t.media.watch()
    t.controls.setEnabled(true)
    await settle()
    expect(t.phase()).toBe('waiting')
    expect(t.log).toEqual(['keeper load', 'face load'])
    t.pc.session = TRACK
    await t.advance(MEDIA_POLL_MS)
    expect(t.phase()).toBe('on')
    expect(t.keeper().playing).toBe(true)
  })

  it('turned on before: the first tap loads the sounds, and the Media page brings them up when the PC plays', async () => {
    const t = setup({ stored: true })
    expect(t.phase()).toBe('waiting')
    t.phone.tapCounts = false
    t.controls.tapped()
    expect(t.log).toEqual([]) // The browser doesn't take it as a tap yet.
    t.phone.tapCounts = true
    t.controls.tapped()
    t.controls.tapped()
    expect(t.log).toEqual(['keeper load', 'face load']) // Once.
    await t.advance(5000)
    // Sound on the phone goes on until the owner opens the Media page, also when the PC is known to play.
    t.media.handle({ type: 'media.state', session: TRACK, volume: null })
    expect(t.phase()).toBe('waiting')

    t.media.watch()
    await settle()
    expect(t.phase()).toBe('on')
  })

  it('a paused PC, or an answer left from an earlier visit, starts nothing by itself', async () => {
    const t = setup({ stored: true })
    t.controls.tapped()
    t.pc.session = PAUSED
    const close = t.media.watch()
    await t.advance(3000)
    expect(t.phase()).toBe('waiting')
    close()

    // Playing when the page was last open. Later it opens again, and the PC takes a moment to answer: nothing starts before.
    const other = setup()
    other.media.watch()()
    await other.advance(FRESH_MS + 1)
    other.pc.answers = false
    other.media.watch()
    other.controls.setEnabled(true)
    await settle()
    expect(other.phase()).toBe('waiting')
    expect(other.log).toEqual(['keeper load', 'face load'])
    other.pc.answers = true
    await other.advance(MEDIA_POLL_MS)
    expect(other.phase()).toBe('on')
  })

  it('never come up from the background, but do when Companion is in front again', async () => {
    const t = setup({ stored: true })
    t.controls.tapped()
    t.pc.session = PAUSED
    t.media.watch()
    expect(t.controls.pageHidden()).toBe(false)
    t.pc.session = TRACK
    await t.advance(2000)
    expect(t.phase()).toBe('waiting')
    t.controls.pageShown()
    await settle()
    expect(t.phase()).toBe('on')
  })

  it('the switch turns them off: silent, and gone from the iPhone\'s player', async () => {
    const t = await up()
    t.controls.setEnabled(false)
    expect(t.log).toEqual(['keeper release', 'face release'])
    expect(t.phase()).toBe('off')
    expect(t.phone).toMatchObject({ saved: false, info: null, time: null, playing: null, commands: [] })
    const gets = t.gets()
    t.closePage()
    await t.advance(20_000)
    expect(t.gets()).toBe(gets)
    expect(t.timers()).toBe(0)
  })

  it('without a system player there is nothing to turn on', () => {
    const t = setup({ supported: false, stored: true })
    t.controls.setEnabled(true)
    t.controls.tapped()
    expect(t.controls.getSnapshot()).toMatchObject({ supported: false, enabled: false, phase: 'off' })
    expect(t.log).toEqual([])
  })
})

describe('what the iPhone shows (M2.6)', () => {
  it('follows the PC: paused there, the face pauses and the keeper plays on; the next track, its artwork and time', async () => {
    const t = await up()
    t.pc.session = { ...PAUSED, positionMs: 61_000 }
    await t.advance(MEDIA_POLL_MS)
    expect(t.log).toEqual(['face pause'])
    expect(t.phone.playing).toBe(false)
    expect(t.phone.time).toEqual({ durationMs: 200_000, positionMs: 61_000 })

    t.media.handle({ type: 'media.art', id: 'a2', mime: 'image/jpeg', data: 'BBBB' })
    t.pc.session = { ...TRACK, title: 'Morning Light', artist: 'Sample Strings', positionMs: 0, durationMs: 184_500, canSeek: false, canPrevious: false, art: 'a2' }
    await t.advance(MEDIA_POLL_MS)
    expect(t.log).toEqual(['face pause', 'face play'])
    expect(t.keeper().playing).toBe(true)
    expect(t.phone.info).toMatchObject({ title: 'Morning Light', artwork: 'blob:BBBB' })
    expect(t.phone.time).toEqual({ durationMs: 184_500, positionMs: 0 })
    expect(t.phone.commands).toEqual(['play', 'pause', 'next'])
  })

  it('tells the iPhone the time only when it is off, and describes a track once', async () => {
    const t = await up()
    const { times, infos } = t.phone
    let position = 60_000
    for (let i = 0; i < 10; i++) {
      position += MEDIA_POLL_MS
      t.pc.session = { ...TRACK, positionMs: position }
      await t.advance(MEDIA_POLL_MS)
    }
    expect(t.phone.times).toBe(times)
    expect(infos).toEqual(['Night Drive'])
    t.pc.session = { ...TRACK, positionMs: 150_000 } // Somebody jumped, on the PC.
    await t.advance(MEDIA_POLL_MS)
    expect(t.phone.time).toEqual({ durationMs: 200_000, positionMs: 150_000 })
  })

  it('a track without a timeline or an artist: no timeline, and the PC\'s name', async () => {
    const t = setup()
    t.pc.session = { ...TRACK, artist: undefined, album: undefined, positionMs: undefined, durationMs: undefined, canSeek: false, art: undefined }
    t.media.watch()
    t.controls.setEnabled(true)
    await settle()
    expect(t.phone.info).toEqual({ title: 'Night Drive', artist: 'DESKTOP-1', album: '', artwork: null })
    expect(t.phone.time).toEqual({ durationMs: null, positionMs: 0 })
    expect(t.phone.commands).toEqual(['play', 'pause', 'previous', 'next'])
  })

  it('between two tracks the last one stays; after a while it says that nothing plays', async () => {
    const t = await up()
    t.pc.session = null
    await t.advance(GAP_MS - 1000)
    expect(t.phone.info?.title).toBe('Night Drive')
    expect(t.face().playing).toBe(true)
    await t.advance(3000)
    expect(t.phone.info).toEqual({ title: 'Nothing is playing', artist: 'DESKTOP-1', album: '', artwork: null })
    expect(t.phone.commands).toEqual(['play', 'pause'])
    expect(t.face().playing).toBe(false)
    expect(t.keeper().playing).toBe(true)
    t.pc.session = TRACK
    await t.advance(MEDIA_POLL_MS)
    expect(t.phone.info?.title).toBe('Night Drive')
    expect(t.face().playing).toBe(true)
  })

  it('a short trip through "changing" leaves the button as it is', async () => {
    const t = await up()
    t.pc.session = { ...TRACK, status: 'changing' }
    await t.advance(2000)
    expect(t.face().playing).toBe(true)
    expect(t.log).toEqual([])
  })

  it('the PC out of reach: the last track stays for a moment, then it says so, and it comes back by itself', async () => {
    const t = await up()
    t.link('away')
    await t.advance(LOST_SHOWN_AFTER_MS - 1000)
    expect(t.phone.info?.title).toBe('Night Drive')
    await t.advance(6000)
    expect(t.phone.info).toMatchObject({ title: 'Can’t reach DESKTOP-1', artist: 'Trying again…' })
    expect(t.face().playing).toBe(false)
    t.link('ready')
    await settle()
    expect(t.phone.info?.title).toBe('Night Drive')
    expect(t.face().playing).toBe(true)
  })
})

describe('taps on the iPhone\'s controls (M2.6)', () => {
  it('pause and play reach the PC, and show at once', async () => {
    const t = await up()
    t.phone.run('pause')
    expect(t.controlled()).toEqual(['pause'])
    expect(t.face().playing).toBe(false)
    expect(t.keeper().playing).toBe(true) // Else iOS would stop Companion, and play would never arrive.
    await t.advance(TAP_SETTLE_MS + 3000)
    expect(t.phone.playing).toBe(false)
    t.phone.run('play')
    await t.advance(TAP_SETTLE_MS + 3000)
    expect(t.controlled()).toEqual(['pause', 'play'])
    expect(t.phone.playing).toBe(true)
  })

  it('a PC that doesn\'t follow: its own state shows again after a moment', async () => {
    const t = await up()
    t.pc.follows = false
    t.phone.run('pause')
    await t.advance(TAP_SETTLE_MS - 500)
    expect(t.phone.playing).toBe(false)
    await t.advance(1500)
    expect(t.phone.playing).toBe(true)
    expect(t.face().playing).toBe(true)
  })

  it('pause never starts anything and play never stops anything: earphones taken out say pause too', async () => {
    const t = await up()
    t.phone.run('play')
    t.pc.session = PAUSED
    await t.advance(TAP_SETTLE_MS + 1000)
    t.phone.run('pause')
    await t.advance(1000)
    expect(t.controlled()).toEqual([])
  })

  it('skips go to the PC, and the next answers come sooner', async () => {
    const t = await up()
    t.closePage()
    t.controls.pageHidden()
    t.media.pageHidden(true)
    const before = t.gets()
    await t.advance(PLAYING_POLL_MS * 4)
    expect(t.gets()).toBe(before + 4)
    t.phone.run('next')
    t.phone.run('previous')
    expect(t.controlled()).toEqual(['next', 'previous'])
    expect(t.gets()).toBe(before + 5)
    await t.advance(FAST_FOR_MS)
    expect(t.gets()).toBeGreaterThanOrEqual(before + 5 + FAST_FOR_MS / MEDIA_POLL_MS - 1)
    await t.advance(PLAYING_POLL_MS * 2) // Back to the slower pace.
    const slow = t.gets()
    await t.advance(PLAYING_POLL_MS * 4)
    expect(t.gets()).toBe(slow + 4)
  })

  it('moving along the timeline sends at most four places a second, and always the last', async () => {
    const t = await up()
    for (let i = 1; i <= 20; i++) {
      t.phone.run('seek', i * 1000)
      await t.advance(50)
    }
    await t.advance(SEEK_GAP_MS)
    const places = t.controlled()
    expect(places.length).toBeLessThanOrEqual(1000 / SEEK_GAP_MS + 2)
    expect(places[0]).toBe('seek 1000')
    expect(places.at(-1)).toBe('seek 20000')
    expect(t.events().filter((e) => e.includes('timeline'))).toHaveLength(1)
  })

  it('nothing waits for the connection: a tap made while the PC is out of reach isn\'t done later', async () => {
    const t = await up()
    t.link('away')
    t.phone.run('pause')
    t.phone.run('next')
    t.phone.run('seek', 5000)
    t.link('ready')
    await t.advance(10_000)
    expect(t.controlled()).toEqual([])
    expect(t.phone.playing).toBe(true)
  })

  it('a paused PC is asked less often', async () => {
    const t = await up()
    t.closePage()
    t.pc.session = PAUSED
    await t.advance(10_000)
    const before = t.gets()
    await t.advance(PAUSED_POLL_MS * 3)
    expect(t.gets()).toBe(before + 3)
  })
})

describe('when the iPhone pauses the sounds (M2.6)', () => {
  it('a call: nothing is touched, the session ends before iOS stops the page, and all goes on when iOS starts them again', async () => {
    const t = await up()
    expect(t.controls.pageHidden()).toBe(true)
    t.phonePauses(true)
    expect(t.phase()).toBe('interrupted')
    await t.advance(INTERRUPTED_QUIT_MS - 1)
    expect(t.calls).toEqual([])
    await t.advance(1)
    expect(t.calls).toEqual(['rest'])
    await t.advance(60_000)
    expect(t.log).toEqual([]) // Not started again by us: iOS wouldn't do it after the call then.
    expect(t.calls).toEqual(['rest'])

    t.phone.taken = false
    t.keeper().go()
    t.face().go()
    expect(t.phase()).toBe('on')
    expect(t.calls).toEqual(['rest', 'wake'])
    t.link('ready')
    await t.advance(1000)
    expect(t.phone.info?.title).toBe('Night Drive')
    expect(t.phone.playing).toBe(true)
  })

  it('the pause the iPhone reports for a call isn\'t the owner\'s: the PC plays on', async () => {
    const t = await up()
    t.controls.pageHidden()
    t.phone.taken = true
    t.phone.run('pause')
    t.phonePauses(true)
    t.phone.run('pause')
    expect(t.controlled()).toEqual([])
  })

  it('back in front before the session ended, it stays; "Show again" starts them from a tap', async () => {
    const t = await up()
    t.controls.pageHidden()
    t.phonePauses(true)
    await t.advance(1000)
    t.controls.pageShown()
    await t.advance(20_000)
    expect(t.calls).toEqual([])
    expect(t.phase()).toBe('interrupted')
    expect(t.controls.pageHidden()).toBe(false) // Leaving now ends the session, as without the controls.
    t.controls.pageShown()

    t.phone.taken = false
    t.controls.again()
    expect(t.log).toEqual(['keeper play', 'face play'])
    await settle()
    expect(t.phase()).toBe('on')
  })

  it('play on the iPhone\'s player starts them again too, pause doesn\'t', async () => {
    const t = await up()
    t.controls.pageHidden()
    t.phonePauses(true)
    t.phone.taken = false
    t.phone.run('pause')
    await settle()
    expect(t.phase()).toBe('interrupted')
    t.phone.run('play')
    await settle()
    expect(t.phase()).toBe('on')
    expect(t.calls).toEqual(['wake'])
  })

  it('a start that fails again leaves them paused, and the session still ends in time', async () => {
    const t = await up()
    t.controls.pageHidden()
    t.phonePauses(true)
    await t.advance(4000)
    t.phone.refuse = 'NotAllowedError'
    t.phone.run('play')
    await settle()
    expect(t.phase()).toBe('interrupted')
    await t.advance(INTERRUPTED_QUIT_MS)
    expect(t.calls).toEqual(['rest'])
  })

  it('headphones that go away: the sounds go on after a moment, also when the PC answers meanwhile', async () => {
    const t = await up()
    t.controls.pageHidden()
    t.phonePauses(false)
    expect(t.phase()).toBe('on')
    expect(t.log).toEqual([])
    await t.advance(RESTART_AFTER_MS / 2)
    t.media.handle({ type: 'media.state', session: TRACK, volume: null }) // An answer in between changes nothing.
    await t.advance(RESTART_AFTER_MS / 2)
    expect(t.log).toEqual(['keeper play', 'face play'])
    expect(t.keeper().playing).toBe(true)
    expect(t.controlled()).toEqual([])

    await t.advance(RESTART_GAP_MS - 1000)
    t.phonePauses(false) // Again so soon: something else is going on, so they are left alone.
    expect(t.phase()).toBe('interrupted')
  })

  it('a call that starts a moment after the sounds stopped is still a call', async () => {
    const t = await up()
    t.phonePauses(false)
    await t.advance(RESTART_AFTER_MS / 2)
    t.phone.taken = true
    await t.advance(RESTART_AFTER_MS)
    expect(t.phase()).toBe('interrupted')
    expect(t.log).toEqual([])
  })

  it('a browser that doesn\'t say why: the sounds are left alone', async () => {
    const t = await up()
    t.phonePauses(null)
    expect(t.phase()).toBe('interrupted')
  })
})

describe('when the browser doesn\'t play (M2.6)', () => {
  it('wants a tap: says so, leaves nothing in the player, and the button brings them up', async () => {
    const t = setup({ stored: true })
    t.phone.refuse = 'NotAllowedError'
    t.media.watch()
    await settle()
    expect(t.phase()).toBe('blocked')
    expect(t.phone.info).toBeNull()
    t.log.length = 0
    t.controls.tapped() // Another tap somewhere starts nothing.
    await t.advance(3000)
    expect(t.log).toEqual([])
    t.phone.refuse = null
    t.controls.again()
    await settle()
    expect(t.phase()).toBe('on')
    expect(t.log).toEqual(['keeper load', 'face load', 'keeper play', 'face play'])
  })

  it('can\'t play them, or never says: failed, not an endless start', async () => {
    const t = setup()
    t.phone.refuse = 'NotSupportedError'
    t.media.watch()
    t.controls.setEnabled(true)
    await settle()
    expect(t.phase()).toBe('failed')

    const silent = setup()
    silent.phone.hangs = true
    silent.media.watch()
    silent.controls.setEnabled(true)
    await silent.advance(START_LIMIT_MS)
    expect(silent.phase()).toBe('failed')
  })
})

describe('when the controls end by themselves (M2.6)', () => {
  it('after half an hour paused; and in the background the session ends with them', async () => {
    const t = await up()
    t.controls.pageHidden()
    t.pc.session = PAUSED
    await t.advance(END_PAUSED_MS - 60_000)
    expect(t.phase()).toBe('on')
    await t.advance(70_000)
    expect(t.phase()).toBe('waiting')
    expect(t.phone.info).toBeNull()
    expect(t.keeper().playing).toBe(false)
    expect(t.calls).toEqual(['rest'])
  })

  it('after a while with nothing on the PC, or the PC out of reach', async () => {
    const empty = await up()
    empty.pc.session = null
    await empty.advance(END_EMPTY_MS - 10_000)
    expect(empty.phase()).toBe('on')
    await empty.advance(20_000)
    expect(empty.phase()).toBe('waiting')
    expect(empty.calls).toEqual([]) // In front: the session stays.

    const lost = await up()
    lost.link('away')
    await lost.advance(END_LOST_MS - 10_000)
    expect(lost.phase()).toBe('on')
    await lost.advance(20_000)
    expect(lost.phase()).toBe('waiting')
  })

  it('at once when Now Playing is turned off on the PC, or the connection won\'t come back by itself', async () => {
    const off = await up()
    off.pc.session = null
    off.pc.error = 'disabled'
    await off.advance(MEDIA_POLL_MS)
    expect(off.phase()).toBe('waiting')

    const stopped = await up()
    stopped.link('stopped')
    expect(stopped.phase()).toBe('waiting')
    expect(stopped.phone.info).toBeNull()
  })

  it('and come up again with the next thing the PC plays, without a tap', async () => {
    const t = await up()
    t.pc.session = null
    await t.advance(END_EMPTY_MS + 10_000)
    expect(t.phase()).toBe('waiting')
    t.pc.session = TRACK
    await t.advance(MEDIA_POLL_MS)
    expect(t.phase()).toBe('on')
    expect(t.phone.info?.title).toBe('Night Drive')
  })

  it('end with the page, and leave no timer behind', async () => {
    const t = await up()
    t.closePage()
    t.controls.end('the page closed')
    expect(t.phase()).toBe('waiting')
    expect(t.timers()).toBe(0)
    t.controls.dispose()
    t.pc.session = TRACK
    t.media.watch()
    await settle()
    expect(t.phase()).toBe('waiting')
  })
})

describe('the list in Settings › Developer (M2.6)', () => {
  it('says what happened, never what played, and keeps the last ones', async () => {
    const t = await up()
    t.controls.pageHidden()
    t.phone.run('pause')
    t.phone.run('seek', 1000)
    t.link('away')
    t.link('ready')
    await settle()
    t.phonePauses(true)
    const all = t.events().join('\n')
    expect(all).toContain('Turned on\nStarted\nCompanion went to the background\nTapped: pause')
    expect(all).toContain('Not connected to the PC\nConnected to the PC again')
    expect(all).toContain('Paused by the iPhone')
    expect(all).not.toMatch(/Night Drive|Example Band|Late Hours|DESKTOP/)
    for (let i = 0; i < EVENTS_KEPT; i++) t.controls.setEnabled(i % 2 === 1)
    expect(t.events()).toHaveLength(EVENTS_KEPT)
  })

  it('notices that iOS had stopped the page for a while', async () => {
    const t = await up()
    await t.advance(20_000)
    expect(t.events().some((e) => e.startsWith('Was stopped'))).toBe(false)
    t.freeze(60_000)
    await t.advance(1)
    expect(t.events().at(-1)).toMatch(/^Was stopped for 6\d s$/)
  })
})

describe('the words on the Media page (M2.6)', () => {
  it('say what happens on this device, and offer a button only when a tap is needed', () => {
    expect(lockScreenText('off', 'iPhone').text).toBe('Stops other sound on this iPhone.')
    expect(lockScreenText('off', 'iPad').text).toBe('Stops other sound on this iPad.')
    expect(lockScreenText('off', 'Android phone').text).toBe('Stops other sound on this device.')
    expect(lockScreenText('on', 'iPhone').button).toBeNull()
    expect(lockScreenText('waiting', 'iPhone').button).toBeNull()
    expect(lockScreenText('interrupted', 'iPhone').button).toBe('Show again')
    expect(lockScreenText('blocked', 'iPhone').button).toBe('Show')
    expect(lockScreenText('failed', 'iPhone').button).toBe('Try again')
  })
})

describe('the sound nobody hears (M2.6)', () => {
  it('is a valid WAV file of ten seconds, very quiet but never silent, that loops without a seam', () => {
    const bytes = silentWav()
    const view = new DataView(bytes.buffer)
    const word = (at: number) => String.fromCharCode(...bytes.slice(at, at + 4))
    expect([word(0), word(8), word(12), word(36)]).toEqual(['RIFF', 'WAVE', 'fmt ', 'data'])
    expect(view.getUint32(4, true)).toBe(bytes.length - 8)
    expect(view.getUint32(40, true)).toBe(bytes.length - 44)
    expect(view.getUint32(24, true)).toBe(48_000)
    expect((bytes.length - 44) / 2 / 48_000).toBe(10) // Longer than five seconds: Chrome shows nothing shorter.
    const samples = new Int16Array(bytes.buffer.slice(44))
    let peak = 0
    let step = Math.abs(samples[0]! - samples.at(-1)!)
    let quiet = 0
    let longestQuiet = 0
    for (let i = 0; i < samples.length; i++) {
      peak = Math.max(peak, Math.abs(samples[i]!))
      if (i > 0) step = Math.max(step, Math.abs(samples[i]! - samples[i - 1]!))
      quiet = samples[i] === 0 ? quiet + 1 : 0
      longestQuiet = Math.max(longestQuiet, quiet)
    }
    expect(peak).toBe(24) // Of 32,767: -63 dB.
    expect(step).toBeLessThanOrEqual(1) // Also from the last sample to the first.
    expect(longestQuiet).toBeLessThan(100) // Two milliseconds.
  })
})

describe('the browser\'s part (M2.6)', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  /** A pretend browser: what it was told ends up in `session`. */
  function browser({ vendor = 'Apple Computer, Inc.', userAgent = 'Mozilla/5.0 (iPhone; CPU iPhone OS 27_1 like Mac OS X)', state = 'active' as string | null, without = '' } = {}) {
    const handlers = new Map<string, ((details: { action: string; seekTime?: number }) => void) | null>()
    const session = {
      metadata: null as { init: { title: string; artwork: { src: string; sizes: string }[] } } | null,
      playbackState: 'untouched',
      positions: [] as unknown[],
      setPositionState: (value?: unknown) => void session.positions.push(value),
      setActionHandler: (action: string, handler: ((details: { action: string; seekTime?: number }) => void) | null) => {
        if (action === without) throw new TypeError('unknown action')
        handlers.set(action, handler)
      },
    }
    vi.stubGlobal('navigator', { mediaSession: session, vendor, userAgent, maxTouchPoints: 5, userActivation: { isActive: true }, ...(state !== null && { audioSession: { state } }) })
    vi.stubGlobal('Audio', class {})
    vi.stubGlobal(
      'MediaMetadata',
      class {
        init: unknown
        constructor(init: unknown) {
          this.init = init
        }
      },
    )
    return { env: browserLockScreenEnvironment(), session, handlers }
  }

  it('is offered on phones and tablets, never in a browser on the PC (Windows would take it for something the PC plays)', () => {
    expect(browser().env.supported()).toBe(true)
    expect(browser({ userAgent: 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7)' }).env.supported()).toBe(true) // An iPad says so.
    expect(browser({ userAgent: 'Mozilla/5.0 (Linux; Android 16; Pixel 9)', vendor: 'Google Inc.' }).env.supported()).toBe(true)
    expect(browser({ userAgent: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64)', vendor: 'Google Inc.' }).env.supported()).toBe(false)
    vi.stubGlobal('navigator', { vendor: 'Apple Computer, Inc.', userAgent: 'Mozilla/5.0 (iPhone)', maxTouchPoints: 5 })
    expect(browserLockScreenEnvironment().supported()).toBe(false)
  })

  it('never tells WebKit whether it plays: the iPhone would press pause on the PC when a call comes in', () => {
    const iPhone = browser()
    iPhone.env.playing(true)
    iPhone.env.playing(false)
    iPhone.env.playing(null)
    expect(iPhone.session.playbackState).toBe('untouched')
    const android = browser({ userAgent: 'Mozilla/5.0 (Linux; Android 16; Pixel 9)', vendor: 'Google Inc.' })
    android.env.playing(true)
    expect(android.session.playbackState).toBe('playing')
    android.env.playing(false)
    expect(android.session.playbackState).toBe('paused')
    android.env.playing(null)
    expect(android.session.playbackState).toBe('none')
  })

  it('describes a track with its artwork, or Companion\'s icon; no timeline is told apart from the sound\'s own ten seconds', () => {
    const { env, session } = browser()
    env.describe({ title: 'Night Drive', artist: 'A', album: 'B', artwork: 'blob:1' })
    expect(session.metadata!.init).toMatchObject({ title: 'Night Drive', artwork: [{ src: 'blob:1' }] })
    env.describe({ title: 'Nothing is playing', artist: 'DESKTOP-1', album: '', artwork: null })
    expect(session.metadata!.init.artwork[0]).toMatchObject({ src: '/icon-512.png', sizes: '512x512' })
    env.describe(null)
    expect(session.metadata).toBeNull()
    env.time({ durationMs: 200_000, positionMs: 61_500 })
    env.time({ durationMs: 1000, positionMs: 1500 }) // Never past the end: the browser would refuse it.
    env.time({ durationMs: null, positionMs: 0 })
    env.time(null)
    expect(session.positions).toEqual([
      { duration: 200, playbackRate: 1, position: 61.5 },
      { duration: 1, playbackRate: 1, position: 1 },
      { duration: Infinity, playbackRate: 1, position: 0 },
      undefined,
    ])
  })

  it('offers just the buttons given, in milliseconds, and lives with a browser that doesn\'t know one', () => {
    const { env, handlers } = browser({ without: 'seekto' })
    const ran: [PlayerCommand, number | undefined][] = []
    env.commands(['play', 'pause', 'next', 'seek'], (command, positionMs) => ran.push([command, positionMs]))
    expect(handlers.get('previoustrack')).toBeNull()
    handlers.get('nexttrack')!({ action: 'nexttrack' })
    expect(ran).toEqual([['next', undefined]])
    expect([...handlers.keys()].some((action) => action.startsWith('seek'))).toBe(false) // seekforward would replace "next" on the iPhone.

    const other = browser()
    other.env.commands(['seek'], (command, positionMs) => ran.push([command, positionMs]))
    other.handlers.get('seekto')!({ action: 'seekto', seekTime: 61.25 })
    expect(ran.at(-1)).toEqual(['seek', 61_250])
    expect(other.handlers.get('play')).toBeNull()
  })

  it('knows a call or another app from headphones that went away, and when the browser doesn\'t say', () => {
    expect(browser({ state: 'interrupted' }).env.audioTaken()).toBe(true)
    expect(browser({ state: 'active' }).env.audioTaken()).toBe(false)
    expect(browser({ state: null }).env.audioTaken()).toBeNull()
  })

  it('nothing at all without it', () => {
    expect(noLockScreen.supported()).toBe(false)
    expect(noLockScreen.load()).toBe(false)
  })
})
