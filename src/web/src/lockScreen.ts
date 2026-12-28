// Lock Screen controls (M2.6): what plays on the PC, in the iPhone's own player: the Lock Screen, Control Center and the
// Dynamic Island. iOS shows a web app there only while the app itself plays sound, and keeps it running only that long. So
// while the controls are up this phone plays two sounds nobody can hear, and describes the PC's track with the Media Session
// API.
//
// Two sounds, because the player's play or pause button follows the state of a sound, never what the page says:
// - the keeper plays the whole time and keeps Companion running, also while the PC is paused;
// - the face plays while the PC plays, and is paused while the PC is. iOS shows the sound the owner touched last, so the face
//   is always started after the keeper.
//
// Pure logic, no React; the browser's parts are in browserLockScreenEnvironment. Off until the owner turns it on, because the
// sounds end whatever else plays on the phone. Why it is built this way, and what it can't do: docs/buttons.md.

import { deviceNameFromUserAgent } from './environment'
import { MEDIA_POLL_MS, type MediaClient, type MediaWatch } from './nowPlaying'
import type { MediaSession } from './protocol'

/** How often the PC is asked for the controls: while it plays, and while it is paused (an open Media page asks every second). */
export const PLAYING_POLL_MS = 2500
export const PAUSED_POLL_MS = 5000
/** After a tap on the iPhone's controls the PC is asked every second for this long, so a new track shows soon. */
export const FAST_FOR_MS = 5000
/** A tap on the iPhone's controls shows at once; the PC has this long to follow before its own state shows again. */
export const TAP_SETTLE_MS = 2500
/** Moving along the timeline sends many positions: the PC gets one at most this often, and always the last. */
export const SEEK_GAP_MS = 250
/** What the PC said counts as current for this long (an answer left from an earlier visit to the Media page starts nothing). */
export const FRESH_MS = 3000
/** Between two tracks the PC may say for a moment that nothing plays: the last track stays this long. */
export const GAP_MS = 5000
/** The PC is out of reach: the last track stays this long, then the controls say so. */
export const LOST_SHOWN_AFTER_MS = 15_000
/** When the controls end by themselves (the sounds cost some battery): the PC out of reach, silent, or paused for this long. */
export const END_LOST_MS = 2 * 60_000
export const END_EMPTY_MS = 5 * 60_000
export const END_PAUSED_MS = 30 * 60_000
/** Paused by the iPhone in the background (a call, another app's sound): the session ends after this, before iOS stops the page. */
export const INTERRUPTED_QUIT_MS = 5000
/** Headphones that go away pause the sounds: they start again after this, at most once per RESTART_GAP_MS. */
export const RESTART_AFTER_MS = 300
export const RESTART_GAP_MS = 3000
/** The iPhone's player runs its own clock: it is set again when it is off by more than this. */
export const POSITION_DRIFT_MS = 1500
/** Things are looked at again at least this often while the controls are up. */
export const TICK_MS = 5000
/** The browser never said whether the sounds started. */
export const START_LIMIT_MS = 10_000
/** Nothing ran for longer than this: iOS had stopped the page. */
const STOPPED_MS = 15_000
/** How many events Settings › Developer lists. */
export const EVENTS_KEPT = 40

/**
 * - `off`: the owner hasn't turned it on.
 * - `waiting`: on; the controls come up once the Media page is open and the PC plays something.
 * - `on`: they are up: iOS shows them as soon as Companion isn't in front.
 * - `interrupted`: the iPhone paused the sounds (a call, another app's sound); it may start them again itself.
 * - `blocked`: the browser wants a tap before it plays anything.
 * - `failed`: the browser can't play the sounds.
 */
export type LockScreenPhase = 'off' | 'waiting' | 'on' | 'interrupted' | 'blocked' | 'failed'

/** What happened, for Settings › Developer: never a title, only what the controls and the iPhone did. */
export interface LockScreenEvent {
  at: number
  text: string
}

export interface LockScreenSnapshot {
  /** This is a phone or tablet whose browser has a system player (Media Session). */
  supported: boolean
  enabled: boolean
  phase: LockScreenPhase
  events: readonly LockScreenEvent[]
}

export type PlayerCommand = 'play' | 'pause' | 'previous' | 'next' | 'seek'

/** What the iPhone's player shows. `artwork`: an object URL, or null for Companion's own icon. */
export interface PlayerInfo {
  title: string
  artist: string
  album: string
  artwork: string | null
}

/** `durationMs` null: no timeline. */
export interface PlayerTime {
  durationMs: number | null
  positionMs: number
}

/** One of the sounds nobody hears. */
export interface SilentSound {
  /** Loads it. Inside a tap, the browser then lets it start later without one. Starts nothing; never while it plays. */
  load(): void
  play(): Promise<void>
  pause(): void
  /** Stops it and lets go of it, so the iPhone's player goes away. It can be played again. */
  release(): void
  readonly playing: boolean
}

export interface LockScreenEnvironment {
  supported(): boolean
  now(): number
  setTimeout(callback: () => void, ms: number): unknown
  clearTimeout(handle: unknown): void
  /** The owner's choice, kept on this phone. */
  load(): boolean
  save(on: boolean): void
  /** `changed` is called whenever the sound starts or stops, whoever did it. */
  createSound(changed: () => void): SilentSound
  /** The browser accepts what happens now as the owner's tap. */
  tapCounts(): boolean
  /** A call or another app has the phone's sound now; null when the browser doesn't say. */
  audioTaken(): boolean | null
  describe(info: PlayerInfo | null): void
  time(time: PlayerTime | null): void
  playing(playing: boolean | null): void
  commands(commands: readonly PlayerCommand[], run: (command: PlayerCommand, positionMs?: number) => void): void
}

/** What the controls need from the connection. */
export interface LockScreenPort {
  media: Pick<MediaClient, 'subscribe' | 'getSnapshot' | 'follow' | 'control' | 'position'>
  /** `away`: not connected now, and trying. `stopped`: not until the owner does something. */
  link(): { state: 'ready' | 'away' | 'stopped'; pc: string | null }
  subscribe(listener: () => void): () => void
  /** Companion is in the background without a sound: iOS stops the page soon, so the session ends now. */
  rest(): void
  /** Still in the background, and the sounds play again: connect again. */
  wake(): void
}

/** One run of the controls: from the start of the sounds until they end. */
interface Run {
  /** The sounds were asked to start (since when), and the browser hasn't answered: they are left alone meanwhile. */
  startingSince: number | null
  /** They played at least once: a start that fails later is an interruption, not a refusal. */
  played: boolean
  interrupted: boolean
  /** The keeper stopped, and nobody else has the phone's sound: since when, until it is started again. */
  stoppedSince: number | null
  restartedAt: number
  watch: MediaWatch | null
  /** What the PC was last heard to do. */
  playing: boolean
  tap: { playing: boolean; until: number } | null
  fastUntil: number
  seekedAt: number
  seekTo: number | null
  seekTimer: unknown
  lostSince: number | null
  emptySince: number | null
  pausedSince: number | null
  lastSync: number | null
  faceRefused: boolean
  info: PlayerInfo | null
  time: (PlayerTime & { playing: boolean; at: number }) | null
  commands: readonly PlayerCommand[]
  timer: unknown
}

export class LockScreenControls {
  private readonly port: LockScreenPort
  private readonly env: LockScreenEnvironment
  private readonly listeners = new Set<() => void>()
  private readonly unsubscribe: (() => void)[]
  private snapshot: LockScreenSnapshot
  private keeper: SilentSound | null = null
  private face: SilentSound | null = null
  /** A tap loaded both sounds: they may start without one from now on. */
  private primed = false
  private hidden = false
  private run: Run | null = null

  constructor(port: LockScreenPort, env: LockScreenEnvironment) {
    this.port = port
    this.env = env
    const supported = env.supported()
    const enabled = supported && env.load()
    this.snapshot = { supported, enabled, phase: enabled ? 'waiting' : 'off', events: [] }
    this.unsubscribe = supported ? [port.media.subscribe(this.changed), port.subscribe(this.changed)] : []
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): LockScreenSnapshot => this.snapshot

  // ---- The owner's taps in Companion

  /** The switch. Call it straight from the tap: the sounds may start only then, or after it. */
  setEnabled(on: boolean): void {
    if (!this.snapshot.supported || on === this.snapshot.enabled) return
    this.env.save(on)
    this.note(on ? 'Turned on' : 'Turned off')
    this.update({ enabled: on, phase: on ? 'waiting' : 'off' })
    if (on) this.again()
    else this.finish('off', 'turned off')
  }

  /**
   * Brings them up from a tap: the one that turned them on, or "Show again" after the iPhone paused them or wanted a tap. With
   * a tap they come up for whatever the PC has now, also when it is paused.
   */
  again(): void {
    if (!this.snapshot.enabled) return
    const run = this.run
    if (run) {
      if (run.interrupted && run.startingSince === null) this.play(run)
      return
    }
    this.update({ phase: 'waiting' })
    this.prime()
    if (this.session(true)) this.start()
  }

  /**
   * Any tap in Companion (main.tsx). The first one lets the sounds start later without a tap, when the PC starts to play. It
   * starts nothing by itself: sound on the phone stops only for the Media page.
   */
  tapped(): void {
    if (this.snapshot.phase === 'waiting' && !this.primed && this.env.tapCounts()) this.prime()
  }

  // ---- The page

  /** Companion went to the background. True while a sound keeps it running, so the session can stay. */
  pageHidden(): boolean {
    this.hidden = true
    if (!this.run) return false
    this.note('Companion went to the background')
    this.sync()
    return this.run !== null && !this.run.interrupted
  }

  pageShown(): void {
    if (!this.hidden) return
    this.hidden = false
    if (this.run) this.note('Companion is in front')
    this.changed()
  }

  /** Ends the controls for a reason of the connection's: the page closes, or another device took over. */
  end(why: string): void {
    this.finish('waiting', why)
  }

  dispose(): void {
    for (const unsubscribe of this.unsubscribe) unsubscribe()
    this.finish('waiting', 'closed')
    this.listeners.clear()
  }

  // ---- Starting and stopping

  private readonly changed = (): void => {
    if (this.run) this.sync()
    else this.consider()
  }

  /** Brings the controls up when the owner turned them on, the Media page is open and the PC plays something. */
  private consider(): void {
    if (this.snapshot.phase !== 'waiting' || this.hidden || !this.port.media.getSnapshot().pageOpen) return
    if (this.session(true)?.status === 'playing') this.start()
  }

  /** What the PC has now, when it is known. `fresh`: heard just now. */
  private session(fresh = false): MediaSession | null {
    const media = this.port.media.getSnapshot()
    if (this.port.link().state !== 'ready' || !media.loaded) return null
    return fresh && this.env.now() - media.receivedAt > FRESH_MS ? null : media.session
  }

  private prime(): void {
    this.createSounds()
    // iOS shows the sound a tap touched last: always the face.
    this.keeper!.load()
    this.face!.load()
    this.primed = true
  }

  private createSounds(): void {
    this.keeper ??= this.env.createSound(this.changed)
    this.face ??= this.env.createSound(this.changed)
  }

  private start(): void {
    this.createSounds()
    const run: Run = {
      startingSince: this.env.now(),
      played: false,
      interrupted: false,
      stoppedSince: null,
      restartedAt: -Infinity,
      watch: null,
      playing: false,
      tap: null,
      fastUntil: 0,
      seekedAt: -Infinity,
      seekTo: null,
      seekTimer: null,
      lostSince: null,
      emptySince: null,
      pausedSince: null,
      lastSync: null,
      faceRefused: false,
      info: null,
      time: null,
      commands: [],
      timer: null,
    }
    this.run = run
    this.note('Started')
    this.update({ phase: 'on' })
    run.watch = this.port.media.follow(PLAYING_POLL_MS)
    // Described first: the player never shows up empty.
    this.sync()
    if (this.run === run) this.play(run)
  }

  /** Starts the sounds: the keeper first, then the face, which iOS then shows. */
  private play(run: Run): void {
    run.startingSince = this.env.now()
    const starting = [this.keeper!.play()]
    // The first time the face plays in any case, so the browser knows it as a sound. Later only when the PC plays.
    if (!run.played || run.playing) starting.push(this.face!.play())
    else this.face!.pause()
    this.later(run, START_LIMIT_MS, () => this.sync())
    Promise.all(starting).then(
      () => this.started(run, null),
      (error: unknown) => this.started(run, nameOf(error)),
    )
  }

  private started(run: Run, problem: string | null): void {
    if (this.run !== run || run.startingSince === null) return
    run.startingSince = null
    if (problem === null && this.keeper!.playing) {
      run.played = true
      this.sync()
    } else if (run.played || problem === null || problem === 'AbortError') {
      this.interrupt(run) // Something paused them as they started: a call, or another app.
    } else {
      this.finish(problem === 'NotAllowedError' ? 'blocked' : 'failed', `the browser refused (${problem})`)
    }
  }

  /**
   * The keeper stopped, and nobody here stopped it. When nobody else has the phone's sound either, headphones went away: iOS
   * pauses music then, so it doesn't go on over the speaker. Nobody hears these sounds, so they go on, which iOS allows for a
   * few seconds. Not at once: a call may be just starting.
   */
  private stopped(run: Run, now: number): void {
    if (this.env.audioTaken() !== false || now - run.restartedAt < RESTART_GAP_MS) {
      this.interrupt(run)
      return
    }
    run.stoppedSince ??= now
    const wait = run.stoppedSince + RESTART_AFTER_MS - now
    if (wait > 0) {
      this.later(run, wait, () => this.sync())
      return
    }
    run.stoppedSince = null
    run.restartedAt = now
    this.note('Sound stopped (headphones?): going on')
    this.play(run)
  }

  /** The iPhone paused the sounds. They are left alone: iOS starts them again itself after a call, but not once we touch them. */
  private interrupt(run: Run): void {
    this.note(run.interrupted ? 'Still paused by the iPhone' : 'Paused by the iPhone')
    run.interrupted = true
    run.stoppedSince = null
    run.tap = null
    run.watch?.stop()
    run.watch = null
    this.clearTimers(run)
    this.update({ phase: 'interrupted' })
    if (!this.hidden) return
    this.later(run, INTERRUPTED_QUIT_MS, () => {
      if (this.hidden) this.port.rest()
    })
  }

  private resumed(run: Run): void {
    run.interrupted = false
    run.lostSince = run.emptySince = run.pausedSince = run.lastSync = null
    this.clearTimers(run)
    this.note('Plays again')
    this.update({ phase: 'on' })
    run.watch = this.port.media.follow(PLAYING_POLL_MS)
    if (this.hidden) this.port.wake()
  }

  /** Ends the controls: no sound, nothing in the iPhone's player, and in the background no session either. */
  private finish(phase: LockScreenPhase, why: string): void {
    const run = this.run
    if (!run) return
    this.run = null
    this.clearTimers(run)
    run.watch?.stop()
    this.keeper!.release()
    this.face!.release()
    this.env.commands([], () => undefined)
    this.env.describe(null)
    this.env.time(null)
    this.env.playing(null)
    this.note(`Ended: ${why}`)
    this.update({ phase: this.snapshot.enabled ? phase : 'off' })
    if (this.hidden) this.port.rest()
  }

  // ---- Keeping the iPhone's player in step with the PC

  /**
   * Looks at everything and puts it right: called whenever anything may have changed, and every few seconds. It goes by how
   * things are, never by which event came, so a missed or late event can't leave the controls wrong.
   */
  private sync(): void {
    const run = this.run
    if (!run) return
    const now = this.env.now()
    if (run.startingSince !== null) {
      if (now - run.startingSince >= START_LIMIT_MS) {
        this.started(run, 'TimeoutError')
        return
      }
      if (run.interrupted) return
    } else if (this.keeper!.playing) {
      run.stoppedSince = null
      if (run.interrupted) this.resumed(run)
      if (this.run !== run) return
    } else {
      if (!run.interrupted) this.stopped(run, now)
      return
    }
    if (run.lastSync !== null && now - run.lastSync > STOPPED_MS) this.note(`Was stopped for ${Math.round((now - run.lastSync) / 1000)} s`)
    run.lastSync = now

    const link = this.port.link()
    const media = this.port.media.getSnapshot()
    const known = link.state === 'ready' && media.loaded
    const session = known ? media.session : null
    if (known && run.lostSince !== null) this.note('Connected to the PC again')
    if (!known && run.lostSince === null) this.note('Not connected to the PC')
    run.lostSince = known ? null : (run.lostSince ?? now)
    if (session) {
      // Between two tracks ('changing') the button stays as it is.
      run.playing = session.status === 'playing' || (session.status === 'changing' && run.playing)
      run.emptySince = null
      run.pausedSince = run.playing ? null : (run.pausedSince ?? now)
    } else if (known) {
      run.emptySince ??= now
    }

    const over = link.state === 'stopped' ? 'no longer connected' : known && media.error === 'disabled' ? 'Now Playing is off on the PC' : overdue(run, now)
    if (over !== null) {
      this.finish('waiting', over)
      return
    }

    // What it says: the track, or after a while that there is none. Until then the last one stays.
    const pc = link.pc ?? 'your PC'
    const nothing = !session && (known ? now - run.emptySince! >= GAP_MS : now - run.lostSince! >= LOST_SHOWN_AFTER_MS)
    if (session) {
      this.describe(run, { title: session.title, artist: session.artist || (link.pc ?? ''), album: session.album ?? '', artwork: media.art })
    } else if (nothing) {
      run.playing = false
      this.describe(run, { title: known ? 'Nothing is playing' : `Can’t reach ${pc}`, artist: known ? pc : 'Trying again…', album: '', artwork: null })
    }

    // Its button: a tap on it counts at once, and until the PC had time to follow.
    if (run.tap && now >= run.tap.until) run.tap = null
    const playing = run.tap?.playing ?? run.playing
    if (run.startingSince === null) this.showPlaying(run, playing)
    this.env.playing(playing)
    if (session) this.setTime(run, session.durationMs ? { durationMs: session.durationMs, positionMs: this.port.media.position() } : NO_TIME, playing, now)
    else if (nothing) this.setTime(run, NO_TIME, playing, now)

    if (session || nothing) {
      const commands: PlayerCommand[] = ['play', 'pause']
      if (session?.canPrevious) commands.push('previous')
      if (session?.canNext) commands.push('next')
      if (session?.canSeek && session.durationMs) commands.push('seek')
      if (commands.join() !== run.commands.join()) {
        run.commands = commands
        this.env.commands(commands, this.command)
      }
    }

    run.watch?.pace(now < run.fastUntil ? MEDIA_POLL_MS : run.playing ? PLAYING_POLL_MS : PAUSED_POLL_MS)
    this.later(run, run.tap ? Math.max(50, run.tap.until - now) : TICK_MS, () => this.sync())
  }

  /** The face plays or pauses with the PC: iOS takes the player's button from it. */
  private showPlaying(run: Run, playing: boolean): void {
    const face = this.face!
    if (face.playing === playing) {
      run.faceRefused = false
    } else if (playing) {
      face.play().catch((error: unknown) => {
        // The next look tries again. Said once: it would fill the list.
        if (nameOf(error) === 'AbortError' || run.faceRefused) return
        run.faceRefused = true
        this.note(`The play button may be wrong (${nameOf(error)})`)
      })
    } else {
      face.pause()
    }
  }

  private describe(run: Run, info: PlayerInfo): void {
    const shown = run.info
    if (shown && shown.title === info.title && shown.artist === info.artist && shown.album === info.album && shown.artwork === info.artwork) return
    run.info = info
    this.env.describe(info)
  }

  private setTime(run: Run, time: PlayerTime, playing: boolean, now: number): void {
    const shown = run.time
    if (shown && shown.playing === playing && shown.durationMs === time.durationMs) {
      const position = shown.positionMs + (shown.playing ? now - shown.at : 0)
      if (time.durationMs === null || Math.abs(position - time.positionMs) < POSITION_DRIFT_MS) return
    }
    run.time = { ...time, playing, at: now }
    this.env.time(time)
  }

  /** A tap on the iPhone's controls, or on headphones. Nothing waits for a connection: what can't go now doesn't go later. */
  private readonly command = (command: PlayerCommand, positionMs?: number): void => {
    const run = this.run
    // While a call or another app has the sound, "pause" is the iPhone's doing, not the owner's: the PC plays on.
    if (!run || (command === 'pause' && this.env.audioTaken() === true)) return
    const now = this.env.now()
    if (command !== 'seek') this.note(`Tapped: ${command}`)
    run.fastUntil = now + FAST_FOR_MS
    const session = this.session()
    if (command === 'play' || command === 'pause') {
      const play = command === 'play'
      const changes = run.playing !== play
      run.tap = { playing: play, until: now + TAP_SETTLE_MS }
      // Only a change goes to the PC: an earphone taken out also says pause, and that must never start anything.
      if (session && changes) this.port.media.control(command)
    } else if (command === 'seek') {
      if (session?.canSeek && positionMs !== undefined) this.seek(run, positionMs)
    } else if (session) {
      this.port.media.control(command)
    }
    if (this.run !== run) return
    // On the player that is the owner's tap: sounds the iPhone had paused may start again.
    if (run.interrupted && command !== 'pause' && run.startingSince === null) this.play(run)
    else this.sync()
  }

  private seek(run: Run, positionMs: number): void {
    const now = this.env.now()
    const wait = run.seekedAt + SEEK_GAP_MS - now
    if (wait <= 0) {
      if (now - run.seekedAt > FRESH_MS) this.note('Moved along the timeline') // One line for a whole move.
      run.seekedAt = now
      this.port.media.control('seek', positionMs)
      return
    }
    run.seekTo = positionMs
    run.seekTimer ??= this.env.setTimeout(() => {
      run.seekTimer = null
      if (this.run === run && run.seekTo !== null && this.session()?.canSeek) this.seek(run, run.seekTo)
      run.seekTo = null
    }, wait)
  }

  private later(run: Run, ms: number, callback: () => void): void {
    if (run.timer !== null) this.env.clearTimeout(run.timer)
    run.timer = this.env.setTimeout(() => {
      run.timer = null
      if (this.run === run) callback()
    }, ms)
  }

  private clearTimers(run: Run): void {
    if (run.timer !== null) this.env.clearTimeout(run.timer)
    if (run.seekTimer !== null) this.env.clearTimeout(run.seekTimer)
    run.timer = run.seekTimer = run.seekTo = null
  }

  private note(text: string): void {
    this.update({ events: [...this.snapshot.events, { at: this.env.now(), text }].slice(-EVENTS_KEPT) })
  }

  private update(partial: Partial<LockScreenSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}

const NO_TIME: PlayerTime = { durationMs: null, positionMs: 0 }

/** Why the controls end by themselves now, or null. */
function overdue(run: Run, now: number): string | null {
  if (run.lostSince !== null && now - run.lostSince >= END_LOST_MS) return 'the PC was out of reach'
  if (run.emptySince !== null && now - run.emptySince >= END_EMPTY_MS) return 'nothing played on the PC'
  if (run.pausedSince !== null && now - run.pausedSince >= END_PAUSED_MS) return 'the PC was paused for long'
  return null
}

function nameOf(error: unknown): string {
  return error instanceof Error ? error.name : 'Error'
}

/** No system player: the controls aren't offered (tests, and pages created without the browser's). */
export const noLockScreen: LockScreenEnvironment = {
  supported: () => false,
  now: () => Date.now(),
  setTimeout: () => null,
  clearTimeout: () => undefined,
  load: () => false,
  save: () => undefined,
  createSound: () => ({ load: () => undefined, play: () => Promise.reject(new Error('unsupported')), pause: () => undefined, release: () => undefined, playing: false }),
  tapCounts: () => false,
  audioTaken: () => null,
  describe: () => undefined,
  time: () => undefined,
  playing: () => undefined,
  commands: () => undefined,
}

const PHONES = ['iPhone', 'iPad', 'Android phone']
const PREFERENCE_KEY = 'companion.lockscreen.v1'
const ACTIONS: Record<PlayerCommand, MediaSessionAction> = { play: 'play', pause: 'pause', previous: 'previoustrack', next: 'nexttrack', seek: 'seekto' }

/** The browser's own system player and two sounds made here. */
export function browserLockScreenEnvironment(): LockScreenEnvironment {
  const nav = globalThis.navigator as Navigator & { audioSession?: { state?: string }; userActivation?: { isActive: boolean } }
  // WebKit takes the play or pause button from the sound. Told by the page as well, it would press "pause" on the PC when a
  // call comes in. Other browsers want to be told.
  const webKit = nav.vendor.startsWith('Apple')
  let source: string | null = null
  const silence = () => (source ??= URL.createObjectURL(new Blob([silentWav()], { type: 'audio/wav' })))
  return {
    // Phones and tablets only: in a browser on the PC itself, Windows would take these for something the PC plays.
    supported: () => 'mediaSession' in nav && typeof MediaMetadata === 'function' && typeof Audio === 'function' && PHONES.includes(deviceNameFromUserAgent(nav.userAgent, nav.maxTouchPoints)),
    now: () => Date.now(),
    setTimeout: (callback, ms) => setTimeout(callback, ms),
    clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
    load: () => {
      try {
        return localStorage.getItem(PREFERENCE_KEY) === 'on'
      } catch {
        return false
      }
    },
    save: (on) => {
      try {
        if (on) localStorage.setItem(PREFERENCE_KEY, 'on')
        else localStorage.removeItem(PREFERENCE_KEY)
      } catch {
        // Kept for this visit only.
      }
    },
    createSound: (changed) => {
      const audio = new Audio()
      audio.loop = true
      audio.preload = 'auto'
      // Never muted and never at volume 0: neither counts as playing sound.
      for (const event of ['playing', 'pause', 'error']) audio.addEventListener(event, changed)
      const attach = () => {
        if (!audio.hasAttribute('src')) audio.src = silence()
      }
      return {
        load: () => {
          attach()
          audio.load()
        },
        play: () => {
          attach()
          return audio.play()
        },
        pause: () => audio.pause(),
        release: () => {
          audio.pause()
          audio.removeAttribute('src')
          audio.load()
        },
        get playing() {
          return !audio.paused && audio.error === null
        },
      }
    },
    tapCounts: () => nav.userActivation?.isActive ?? true,
    audioTaken: () => (nav.audioSession?.state === undefined ? null : nav.audioSession.state === 'interrupted'),
    describe: (info) => {
      nav.mediaSession.metadata = info
        ? new MediaMetadata({
            title: info.title,
            artist: info.artist,
            album: info.album,
            artwork: [info.artwork ? { src: info.artwork, sizes: '300x300', type: 'image/jpeg' } : { src: '/icon-512.png', sizes: '512x512', type: 'image/png' }],
          })
        : null
    },
    time: (time) => {
      try {
        if (time === null) nav.mediaSession.setPositionState()
        else if (time.durationMs === null) nav.mediaSession.setPositionState({ duration: Infinity, playbackRate: 1, position: 0 }) // Else WebKit shows the silent sound's own ten seconds.
        else nav.mediaSession.setPositionState({ duration: time.durationMs / 1000, playbackRate: 1, position: Math.min(time.positionMs, time.durationMs) / 1000 })
      } catch {
        // No timeline in this browser.
      }
    },
    playing: (playing) => {
      if (!webKit) nav.mediaSession.playbackState = playing === null ? 'none' : playing ? 'playing' : 'paused'
    },
    commands: (commands, run) => {
      for (const [command, action] of Object.entries(ACTIONS) as [PlayerCommand, MediaSessionAction][]) {
        const handler = (details: MediaSessionActionDetails) => run(command, details.seekTime === undefined ? undefined : Math.round(details.seekTime * 1000))
        try {
          nav.mediaSession.setActionHandler(action, commands.includes(command) ? handler : null)
        } catch {
          // This browser doesn't know the action.
        }
      }
    },
  }
}

const SOUND_SECONDS = 10
const SOUND_RATE = 48_000
const SOUND_HZ = 24
const SOUND_PEAK = 24

/**
 * Ten seconds nobody can hear, as a WAV file: a 24 Hz tone at -63 dB, far below what ears notice and what a phone's speaker
 * can play, that loops without a seam. Not plain zeros, so nothing takes it for silence and switches the sound off.
 */
export function silentWav(): Uint8Array<ArrayBuffer> {
  const samples = SOUND_SECONDS * SOUND_RATE
  const bytes = new Uint8Array(44 + samples * 2)
  const view = new DataView(bytes.buffer)
  const word = (at: number, text: string) => {
    for (let i = 0; i < text.length; i++) bytes[at + i] = text.charCodeAt(i)
  }
  word(0, 'RIFF')
  view.setUint32(4, 36 + samples * 2, true)
  word(8, 'WAVEfmt ')
  view.setUint32(16, 16, true)
  view.setUint16(20, 1, true) // PCM
  view.setUint16(22, 1, true) // mono
  view.setUint32(24, SOUND_RATE, true)
  view.setUint32(28, SOUND_RATE * 2, true)
  view.setUint16(32, 2, true)
  view.setUint16(34, 16, true)
  word(36, 'data')
  view.setUint32(40, samples * 2, true)
  const period = SOUND_RATE / SOUND_HZ
  for (let i = 0; i < period; i++) view.setInt16(44 + i * 2, Math.round(Math.sin((2 * Math.PI * i) / period) * SOUND_PEAK), true)
  for (let filled = period; filled < samples; filled += period) bytes.copyWithin(44 + filled * 2, 44, 44 + period * 2)
  return bytes
}

/** The row on the Media page: what it says, and the button when a tap is needed. `device`: "iPhone", "iPad"… */
export function lockScreenText(phase: LockScreenPhase, device: string): { text: string; button: string | null } {
  const phone = device === 'iPhone' || device === 'iPad' ? device : 'device'
  switch (phase) {
    case 'off':
      return { text: `Stops other sound on this ${phone}.`, button: null }
    case 'waiting':
      return { text: 'Waiting for your PC to play.', button: null }
    case 'on':
      return { text: 'Leave Companion to see them.', button: null }
    case 'interrupted':
      return { text: 'Paused by a call or app.', button: 'Show again' }
    case 'blocked':
      return { text: `This ${phone} wants a tap first.`, button: 'Show' }
    case 'failed':
      return { text: `This ${phone} couldn’t start them.`, button: 'Try again' }
  }
}
