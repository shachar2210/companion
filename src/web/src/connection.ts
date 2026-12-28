import type { Foreground } from './apps'
import type { CredentialStore } from './credentials'
import { DIAGNOSTIC_PING_MS, type Diagnostics } from './diagnostics'
import { LatencyTracker, type LatencySummary } from './latency'
import { LiveVideoClient, type LiveEnvironment } from './liveVideo'
import { FileInbox, type InboxEnvironment } from './files'
import { PhotoClient, type PhotoEnvironment } from './photos'
import { PushClient, type PushEnvironment } from './push'
import { ButtonsClient } from './buttons'
import { LockScreenControls, noLockScreen, type LockScreenEnvironment } from './lockScreen'
import { MediaClient, type MediaEnvironment } from './nowPlaying'
import { PowerClient } from './power'
import { ScreenPreviewClient, type ScreenEnvironment } from './screenPreview'
import { isAction, isKeyName, isModifier, orderModifiers, planEdit, MAX_CONTEXT, MAX_KEY_REPEAT, type ActionDefinition, type KeyName, type Modifier } from './keys'
import { TransferClient } from './transfer'
import {
  CloseCode,
  MAX_POINTER_DELTA,
  MAX_SCROLL_DELTA,
  MAX_ZOOM_STEPS,
  encodeClientMessage,
  pairingRefusal,
  parseHostMessage,
  type ButtonState,
  type ClientMessage,
  type AppId,
  type MouseButton,
  type PairingRefusal,
} from './protocol'
import { isAppId } from './protocol'

export type StopReason =
  | 'not_paired'
  /**
   * M1.9: an iPhone in Safari, not paired yet: the Home Screen app first, since it keeps its own pairing and
   * settings. A pairing link that opened this page is kept, unused, until the owner chooses Safari after all.
   */
  | 'add_to_home_screen'
  /** The user asked to pair again (Settings, the unreachable card); the current credential stays until a new one is approved. */
  | 'pairing_requested'
  /** The scanned QR code was refused (why, if the PC said: the status's `refusal`). */
  | 'pairing_invalid'
  /** The typed pairing code was refused: wrong, expired, used, or withdrawn after too many wrong ones. */
  | 'code_invalid'
  | 'pairing_denied'
  | 'pairing_timeout'
  /** Pairing couldn't reach the PC at all; the code wasn't sent, so it still works. */
  | 'pairing_unreachable'
  /** The connection dropped after the code was sent (it may be used up), e.g. while waiting for approval. */
  | 'pairing_interrupted'
  | 'auth_failed'
  | 'revoked'
  | 'replaced'
  | 'unsupported_version'
  | 'protocol_error'
  | 'feature_unavailable'

export type ConnectionStatus =
  | { kind: 'connecting' }
  | { kind: 'awaiting_approval'; code: string }
  | { kind: 'ready'; hostName: string; secure: boolean; features: readonly string[] }
  /**
   * Waiting between attempts (or, after the first, while one is under way). `lost`: a session was
   * ready since the last start, so this is a reconnection; `timedOut`: the last attempt got no answer
   * at all within CONNECT_TIMEOUT_MS. Which of PC off, wrong network or DNS, the browser doesn't say.
   */
  | { kind: 'reconnecting'; attempt: number; retryInMs: number; lost: boolean; timedOut: boolean }
  | { kind: 'suspended' }
  | { kind: 'stopped'; reason: StopReason; refusal?: PairingRefusal }

/** The PC's answer to one keyboard message: applied (error null), or refused with a code (never the text). */
export interface KeyboardAnswer {
  seq: number
  error: string | null
}

/** The PC could not type keyboard input (elevated app focused, a modifier held, nothing focused). */
export interface KeyboardRefusal {
  seq: number
  error: string
  at: number
}

export interface ConnectionSnapshot {
  status: ConnectionStatus
  /** A credential is stored (this app has paired with the PC). */
  paired: boolean
  /** The PC's name from the last session, for "Connecting to <PC>"; null before the first one. */
  knownHost: string | null
  latency: LatencySummary | null
  /** The latest keyboard refusal in this session; the PC's text may no longer match what was typed. */
  keyboardRefusal: KeyboardRefusal | null
  /** A pairing the user started in the app, until it is approved or ends: how it was started. */
  pairing: 'qr' | 'code' | null
  /** Counts every stop, so the same outcome twice in a row still reads as a new answer (M1.4). */
  stops: number
  /**
   * Which known app is in front on the PC (M1.5, `context.app`), or null while this session has no such
   * information (not connected, or no context feature). An app this page doesn't know reads as no app.
   */
  foreground: Foreground | null
  /** M1.9: a pairing link opened this page and is held, unused, while the Home Screen card shows. */
  heldPairing: boolean
}

/** The parts of a WebSocket the connection uses; tests substitute a fake. */
export interface SocketLike {
  readonly readyState: number
  readonly bufferedAmount: number
  /** Text: a message. Binary (M2.3): a part of a photo the PC accepted. */
  send(data: string | Uint8Array<ArrayBuffer>): void
  close(code?: number, reason?: string): void
}

export interface SocketEvents {
  open(): void
  message(data: unknown): void
  /** `reason`: the close frame's reason text (a pairing refusal starts with its name). */
  close(code: number, reason?: string): void
}

export type SocketFactory = (url: string, events: SocketEvents) => SocketLike

export interface ConnectionOptions {
  url: string
  deviceName: string
  credentials: CredentialStore
  createSocket?: SocketFactory
  scheduleFrame?: (callback: () => void) => void
  now?: () => number
  random?: () => number
  /** Optional freeze diagnostics; while enabled, pings go out 4x per second. */
  diagnostics?: Diagnostics
  /** M1.9: guide an unpaired page to the Home Screen app before pairing (an iPhone or iPad in a browser, over HTTPS). */
  homeScreenFirst?: boolean
  /** M2.1: timers and blob URLs for Screen Preview (tests substitute fakes). */
  screenEnvironment?: ScreenEnvironment
  /** Live video's browser parts (tests: fakes). */
  liveEnvironment?: LiveEnvironment
  /** M2.3: timers and thumbnails for photos (tests: fakes). */
  photoEnvironment?: PhotoEnvironment
  /** M2.4: what receiving from the PC needs (tests: fakes). */
  inboxEnvironment?: InboxEnvironment
  /** M2.4: the browser's push support (main.tsx gives the real one; without it, notifications are unsupported). */
  pushEnvironment?: PushEnvironment
  /** M2.5: timers and artwork URLs for Now Playing (tests: fakes; else the browser's). */
  mediaEnvironment?: MediaEnvironment
  /** M2.6: the phone's own player (main.tsx gives the real one; without it, the Lock Screen controls aren't offered). */
  lockScreenEnvironment?: LockScreenEnvironment
}

/** No push support: notifications show as unavailable (tests, and pages created without the browser's). */
const noPush: PushEnvironment = {
  support: () => 'unsupported',
  permission: () => 'default',
  current: () => Promise.resolve(null),
  subscribe: () => Promise.reject(new Error('unsupported')),
  unsubscribe: () => Promise.resolve(),
  now: () => Date.now(),
}

const OPEN = 1
const DEFAULT_HEARTBEAT_MS = 2000
const DEAD_AFTER_MS = 5000
const MAX_BACKOFF_MS = 5000
/**
 * An attempt that hasn't opened by now has failed (M1.4). A socket can otherwise sit in CONNECTING
 * for a minute or more (no answer to the TCP handshake: the PC is off, or the name points to an
 * address on another network), which showed as an endless "Connecting…". On a LAN, a working PC
 * answers in well under a second, even over TLS.
 */
export const CONNECT_TIMEOUT_MS = 8000
/** A pairing the user started stops after this many failed attempts instead of retrying behind a spinner. */
const PAIRING_ATTEMPTS = 3
/** Above this much unsent data, motion keeps accumulating instead of queueing behind a slow link. */
const MAX_BUFFERED_BYTES = 8 * 1024

const browserSocket: SocketFactory = (url, events) => {
  const socket = new WebSocket(url)
  // Screen Preview's pictures (M2.1) arrive as binary parts: whole buffers, never streams kept around.
  socket.binaryType = 'arraybuffer'
  socket.onopen = () => events.open()
  socket.onmessage = (event) => events.message(event.data)
  socket.onclose = (event) => events.close(event.code, event.reason)
  return socket
}

type InputMessage = Extract<ClientMessage, { seq: number }>
type WithoutSeq<T> = T extends unknown ? Omit<T, 'seq'> : never

/**
 * A pairing to try on the next connection: the token from a QR code, or the typed code.
 * `afterAuth`: a QR link opened while this app already holds a credential is only a fallback; the
 * app signs in first and pairs only if the PC no longer knows it (no orphaned device records).
 */
interface PendingPairing {
  token?: string
  code?: string
  afterAuth: boolean
}

/**
 * The phone's connection to the host. Owns the WebSocket lifecycle (pairing or authentication,
 * heartbeat, dead-link detection, reconnect with backoff) and the input path:
 *
 * - Motion and scroll are lossy: accumulated and sent at most once per animation frame, and held
 *   back while the socket is backed up, so latency cannot build up behind a slow link.
 * - Buttons, zoom steps and keyboard input are sent immediately and in order: pending motion is
 *   flushed first.
 * - Input is discarded while not connected, never queued: a replay after reconnecting could type
 *   into whatever window has the focus by then. The host releases every button and held key when a
 *   session ends.
 *
 * React reads state through subscribe/getSnapshot (useSyncExternalStore).
 */
export class HostConnection {
  private readonly options: ConnectionOptions
  private readonly createSocket: SocketFactory
  private readonly scheduleFrame: (callback: () => void) => void
  private readonly now: () => number
  private readonly random: () => number
  private readonly listeners = new Set<() => void>()
  private readonly keyboardListeners = new Set<(answer: KeyboardAnswer) => void>()
  private readonly latency = new LatencyTracker()
  /** Screen Preview (M2.1): pictures of the PC's screen, on this same authenticated socket. */
  readonly screen: ScreenPreviewClient

  /** Live video (M2.2): the PC's screen as H.264, on this same authenticated socket. */
  readonly live: LiveVideoClient

  /** Which header the binary parts now arriving belong to: a still picture's, a live frame's or (M2.4) a file's chunk (never mixed). */
  private binaryTarget: 'screen' | 'live' | 'file' = 'screen'

  /** Text transfer to and from the PC over this connection (only while the host grants the clipboard feature). */
  readonly transfers: TransferClient

  /** Photos to the PC (M2.3), on this same authenticated socket (only while the host grants the photos feature). */
  readonly photos: PhotoClient

  /** M2.4: what the owner sends from the PC, on this same socket (only while the host grants the files feature). */
  readonly inbox: FileInbox

  /** M2.4: notifications for this device (only while the host grants the notifications feature). */
  readonly push: PushClient

  /** M2.5: the owner's buttons, made on the PC (only while the host grants the buttons feature). */
  readonly buttons: ButtonsClient

  /** M2.5: Now Playing, what plays on the PC and its volume (only while the host grants the media feature). */
  readonly media: MediaClient

  /** M2.5: lock, sleep, restart, shut down (only while the host grants the power feature). */
  readonly power: PowerClient

  /** M2.6: Now Playing in the iPhone's own player. While it is up, the session goes on in the background. */
  readonly lockScreen: LockScreenControls

  private snapshot: ConnectionSnapshot
  private socket: SocketLike | null = null
  private pairing: PendingPairing | null = null
  /** M1.9: a pairing link held while the Home Screen card shows; never sent unless the owner chooses this browser. */
  private heldToken: string | null = null
  private browserChosen = false
  /** The device this connection presented or was given: only its own refusal may forget a credential. */
  private deviceId: string | null = null
  private ready = false
  private features: readonly string[] = []
  private seq = 0
  private attempt = 0
  private lastHeard = 0
  /** The same by the wall clock: `now()` stands still while the phone sleeps (M2.6: a session that outlived the page's front). */
  private heardAt = 0
  /** The page is in the background (M2.6: maybe with the session going on). */
  private hidden = false
  private pending = { dx: 0, dy: 0, sx: 0, sy: 0 }
  private frameRequested = false
  private backlogSince: number | null = null
  private hostHeartbeatMs = DEFAULT_HEARTBEAT_MS
  private heartbeat: ReturnType<typeof setInterval> | null = null
  private retryTimer: ReturnType<typeof setTimeout> | null = null
  private openTimer: ReturnType<typeof setTimeout> | null = null
  /** This connection sent pair.request: from here on, the ticket may be used up. */
  private pairingSent = false
  /** The page was hidden after a pair.request went out; on return, say so rather than retry a used code. */
  private pairingInterrupted = false
  /** A session was ready since the last start(): a failure now is a reconnection. */
  private everReady = false
  private stops = 0

  constructor(options: ConnectionOptions) {
    this.options = options
    this.createSocket = options.createSocket ?? browserSocket
    this.scheduleFrame = options.scheduleFrame ?? ((callback) => requestAnimationFrame(() => callback()))
    this.now = options.now ?? (() => performance.now())
    this.random = options.random ?? Math.random
    const stored = options.credentials.load()
    this.snapshot = { status: { kind: 'connecting' }, paired: stored !== null, knownHost: stored?.hostName ?? null, latency: null, keyboardRefusal: null, pairing: null, stops: 0, foreground: null, heldPairing: false }
    this.screen = new ScreenPreviewClient((message) => this.send(message), options.screenEnvironment)
    this.live = new LiveVideoClient((message) => this.send(message), options.liveEnvironment)
    this.photos = new PhotoClient(
      {
        send: (message) => this.send(message),
        sendBinary: (data) => {
          if (this.socket?.readyState === OPEN) this.socket.send(data)
        },
        bufferedAmount: () => this.socket?.bufferedAmount ?? 0,
      },
      options.photoEnvironment,
    )
    this.inbox = new FileInbox({ send: (message) => this.send(message) }, options.inboxEnvironment)
    this.push = new PushClient({ send: (message) => this.send(message) }, options.pushEnvironment ?? noPush)
    this.buttons = new ButtonsClient({ send: (message) => this.send(message) })
    this.media = new MediaClient({ send: (message) => this.send(message) }, options.mediaEnvironment)
    this.power = new PowerClient({ send: (message) => this.send(message) })
    this.lockScreen = new LockScreenControls(
      {
        media: this.media,
        link: () => ({ state: this.ready ? 'ready' : this.snapshot.status.kind === 'stopped' ? 'stopped' : 'away', pc: this.snapshot.knownHost }),
        subscribe: this.subscribe,
        rest: () => this.suspend(),
        wake: () => {
          this.checkAlive()
          this.resume()
        },
      },
      options.lockScreenEnvironment ?? noLockScreen,
    )
    this.transfers = new TransferClient(
      { send: (message) => this.send(message), bufferedAmount: () => this.socket?.bufferedAmount ?? 0 },
      {
        setTimeout: (callback, ms) => setTimeout(callback, ms),
        clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
        scheduleFrame: this.scheduleFrame,
        now: () => Date.now(),
      },
      this.random,
    )
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): ConnectionSnapshot => this.snapshot

  get isReady(): boolean {
    return this.ready
  }

  /** The session is ready and the host granted the keyboard (HTTPS only). */
  get keyboardEnabled(): boolean {
    return this.ready && this.features.includes('keyboard')
  }

  /** Whether the host offers the keyboard on this transport at all (it does only over HTTPS). */
  /** The PC tells which app is in front and runs app actions (M1.5, HTTPS only). */
  get contextEnabled(): boolean {
    return this.ready && this.features.includes('context')
  }

  get keyboardOffered(): boolean {
    return this.features.includes('keyboard')
  }

  /** Every input.ack and input.refused, in the order the PC sent them (one per keyboard message). */
  onKeyboardAnswer = (listener: (answer: KeyboardAnswer) => void): (() => void) => {
    this.keyboardListeners.add(listener)
    return () => this.keyboardListeners.delete(listener)
  }

  /**
   * Connects with the stored credential. A pairing token from a QR link (the iPhone Camera app opens
   * it in Safari) pairs only if there is no credential, or the PC no longer accepts it.
   */
  start(pairingToken?: string | null): void {
    if (this.options.homeScreenFirst && !this.browserChosen && !this.options.credentials.load()) {
      // Pairing here would pair Safari, not the Home Screen app the owner most likely adds next (separate storage).
      if (pairingToken) this.heldToken = pairingToken
      this.stop('add_to_home_screen')
      return
    }
    if (pairingToken) this.pairing = { token: pairingToken, afterAuth: true }
    if (!this.pairing && !this.options.credentials.load()) {
      this.stop('not_paired')
      return
    }
    this.attempt = 0
    this.everReady = false
    this.connect()
  }

  /**
   * M1.9: the owner chose to use Companion in this browser rather than the Home Screen app: pair here, with the
   * pairing link that opened the page if there was one (it still needs the PC's approval), else show the ways to pair.
   */
  useInBrowser(): void {
    this.browserChosen = true
    const token = this.heldToken
    this.heldToken = null
    this.update({ heldPairing: false })
    if (token) this.beginPairing({ token, afterAuth: false })
    else this.stop('not_paired')
  }

  /** M1.9: a pairing link opened this page and is waiting, unused (the Home Screen card says so). */
  get hasHeldPairingLink(): boolean {
    return this.heldToken !== null
  }

  /** Pairs now with a QR code read inside the app; a stored credential is presented as the one it replaces. */
  pairWithToken(token: string): void {
    this.beginPairing({ token, afterAuth: false })
  }

  /** Pairs now with the code typed from the PC screen (digits only, see pairing.ts). */
  pairWithCode(code: string): void {
    this.beginPairing({ code, afterAuth: false })
  }

  /**
   * Shows the ways to pair without forgetting anything (M1.4: Settings › Pair again, and the card
   * when the PC can't be reached). The stored credential keeps working until a new pairing is
   * approved, and pairing again replaces its record on the PC.
   */
  requestPairing(): void {
    this.releaseAll()
    this.pairing = null
    this.stop('pairing_requested')
  }

  /**
   * Stops a pairing the user started (while checking the code or waiting for approval). The PC
   * cancels a pending request when the connection closes; its code is used up by then.
   */
  cancelPairing(): void {
    if (!this.explicitPairing()) return
    this.pairing = null
    this.stop(this.options.credentials.load() ? 'pairing_requested' : 'not_paired')
  }

  /**
   * Companion went to the background. iOS stops a page there, and its socket with it, whenever it likes: the session ends here,
   * on purpose. Unless the Lock Screen controls are up (M2.6), whose sound keeps the page running: then it goes on, quietly.
   * Nothing stays held, nobody views the PC's screen, and what the owner sends waits, with a notification, until Companion is
   * in front again.
   */
  pageHidden(): void {
    if (this.hidden) return
    this.hidden = true
    if (this.lockScreen.pageHidden()) {
      this.releaseAll()
      this.live.pageHidden()
    } else {
      this.suspend()
    }
    this.background(true)
  }

  /** Companion is in front again. */
  pageShown(): void {
    const wasHidden = this.hidden
    this.hidden = false
    if (wasHidden) this.checkAlive()
    this.background(false)
    this.lockScreen.pageShown()
    this.resume()
  }

  /** The page is going away: closed, loaded again, or kept by the browser for its Back button. Its sounds end with it. */
  pageClosed(): void {
    this.lockScreen.end('the page closed')
    this.pageHidden()
  }

  /** iOS may have stopped the page for a while: a socket that heard nothing for so long only looks alive, so a new one is opened. */
  private checkAlive(): void {
    if (!this.ready) return
    if (Date.now() - this.heardAt > this.deadAfterMs()) {
      this.attempt = 0
      this.connect()
    } else {
      this.send({ type: 'ping', t: this.now() })
    }
  }

  /** Tells every part whether somebody looks at Companion now. Without a session they only remember it. */
  private background(hidden: boolean): void {
    this.screen.background(hidden)
    this.inbox.hold(hidden)
    this.push.pageHidden(hidden)
    this.media.pageHidden(hidden)
    if (!hidden) this.photos.pageShown()
  }

  /** Releases everything and disconnects. resume() reconnects. */
  suspend(): void {
    const kind = this.snapshot.status.kind
    if (kind === 'stopped' || kind === 'suspended') return
    // A code already sent may be used up by now (the PC cancels a pending request when the phone leaves).
    if (this.pairingSent && this.explicitPairing()) {
      this.pairing = null
      this.pairingInterrupted = true
    }
    this.releaseAll()
    // The app went to the background: Screen Preview's Auto Refresh and Live stop, and say why (M2.1, M2.2).
    this.screen.pageHidden()
    this.live.pageHidden()
    this.teardown()
    this.setStatus({ kind: 'suspended' })
  }

  resume(): void {
    if (this.snapshot.status.kind !== 'suspended') this.retryNow()
    else if (this.pairingInterrupted) this.stop('pairing_interrupted')
    else this.start()
  }

  /**
   * Tries again now (the Try again button, or the network came back): skips the backoff delay and
   * starts the count over, so the card shows "Connecting" again until this try has an answer.
   */
  retryNow(): void {
    if (this.snapshot.status.kind !== 'reconnecting') return
    this.attempt = 0
    this.connect()
  }

  forgetPairing(): void {
    this.options.credentials.clear()
    this.pairing = null
    this.update({ paired: false, knownHost: null })
    this.stop('not_paired')
  }

  private beginPairing(pairing: PendingPairing): void {
    this.pairing = pairing
    this.pairingInterrupted = false
    this.attempt = 0
    this.everReady = false
    this.connect()
  }

  /** A pairing is under way that the user started (not a QR link that only signs in first). */
  private explicitPairing(): boolean {
    return this.pairing !== null && !(this.pairing.afterAuth && this.options.credentials.load())
  }

  dispose(): void {
    this.teardown()
    this.transfers.dispose()
    this.photos.dispose()
    this.inbox.dispose()
    this.push.dispose()
    this.lockScreen.dispose()
    this.listeners.clear()
  }

  /** Turns freeze diagnostics on or off; while on, pings go out 4x per second (see docs/diagnostics.md). */
  setDiagnostics(enabled: boolean): void {
    this.options.diagnostics?.setEnabled(enabled)
    if (this.heartbeat) this.startHeartbeat()
  }

  move(dx: number, dy: number): void {
    if (!this.ready) return
    this.pending.dx += dx
    this.pending.dy += dy
    this.requestFlush()
  }

  scroll(dx: number, dy: number): void {
    if (!this.ready) return
    this.pending.sx += dx
    this.pending.sy += dy
    this.requestFlush()
  }

  button(button: MouseButton, state: ButtonState): void {
    if (!this.ready) return
    this.flush(true)
    this.sendInput({ type: 'input.button', button, state })
  }

  click(button: MouseButton): void {
    this.button(button, 'down')
    this.button(button, 'up')
  }

  releaseAll(): void {
    if (!this.ready) return
    this.flush(true)
    this.sendInput({ type: 'input.release_all' })
  }

  /**
   * Presses the left button to start a gesture drag heading along (dx, dy). Released with
   * button('left', 'up'). The host may shift the press a few pixels so it doesn't form a double click.
   */
  dragStart(dx: number, dy: number): void {
    if (!this.ready) return
    this.flush(true)
    this.sendInput({ type: 'input.drag_start', dx: take(dx, MAX_POINTER_DELTA), dy: take(dy, MAX_POINTER_DELTA) })
  }

  /** Zoom by whole steps (positive = in). Sent after pending motion, since apps zoom around the cursor. */
  zoom(steps: number): void {
    if (!this.ready || steps === 0) return
    this.flush(true)
    for (let rest = Math.trunc(steps); rest !== 0; ) {
      const chunk = Math.max(-MAX_ZOOM_STEPS, Math.min(MAX_ZOOM_STEPS, rest))
      this.sendInput({ type: 'input.zoom', steps: chunk })
      rest -= chunk
    }
  }

  /**
   * Deletes `back` characters before the PC's cursor, then types `text` (Unicode, whatever the PC's
   * layout; LF presses Enter), within the edit context `ctx`. Split into protocol-sized messages, sent
   * in order. Returns their seqs (each gets one answer), or null, sending nothing, without the keyboard.
   */
  typeText(text: string, back: number, ctx: number): number[] | null {
    if (!this.keyboardEnabled || !Number.isInteger(ctx) || ctx < 1 || ctx > MAX_CONTEXT) return null
    const edits = planEdit(back, text)
    if (edits.length === 0) return []
    this.flush(true)
    return edits.map((edit) => this.sendInput({ type: 'input.text', ctx, back: edit.back, text: edit.text }))
  }

  /** One key with modifiers held around it, pressed `repeat` times on the PC as one atomic batch. Returns its seq. */
  pressKey(key: KeyName, modifiers: readonly Modifier[] = [], repeat = 1): number | null {
    if (!this.keyboardEnabled || !isKeyName(key) || !modifiers.every(isModifier)) return null
    if (!Number.isInteger(repeat) || repeat < 1 || repeat > MAX_KEY_REPEAT) return null
    this.flush(true)
    return this.sendInput({ type: 'input.key', key, mods: orderModifiers(modifiers), repeat })
  }

  /** Holds a modifier down on the PC until released, or the session ends (the host releases it then). Returns its seq. */
  holdModifier(modifier: Modifier, state: ButtonState): number | null {
    if (!this.keyboardEnabled || !isModifier(modifier) || (state !== 'down' && state !== 'up')) return null
    this.flush(true)
    return this.sendInput({ type: 'input.key_hold', key: modifier, state })
  }

  /**
   * Runs a typed action (a shortcut); the host validates it again. Only the definition is sent, never UI
   * fields. With `app` (M1.5) the PC presses it only while that app is in front; without the context
   * feature such an action isn't sent at all.
   */
  runAction(action: ActionDefinition, app?: AppId): number | null {
    if (!this.keyboardEnabled || !isAction(action)) return null
    if (app !== undefined && (!isAppId(app) || !this.contextEnabled)) return null
    this.flush(true)
    const definition = { kind: action.kind, chords: action.chords }
    return this.sendInput(app === undefined ? { type: 'action.run', action: definition } : { type: 'action.run', action: definition, app })
  }

  private requestFlush(): void {
    if (this.frameRequested) return
    this.frameRequested = true
    this.scheduleFrame(() => {
      this.frameRequested = false
      this.flush(false)
    })
  }

  /**
   * Sends accumulated motion and scroll. Unless forced (a button must not overtake earlier motion),
   * nothing is sent while the socket buffer is backed up; motion keeps accumulating meanwhile.
   * Values are rounded to 0.01 and clamped to protocol limits; the remainder stays pending.
   */
  private flush(force: boolean): void {
    const socket = this.socket
    if (!this.ready || !socket) return
    if (!force && socket.bufferedAmount > MAX_BUFFERED_BYTES) {
      this.backlogSince ??= this.now()
      this.requestFlush()
      return
    }
    if (this.backlogSince !== null && socket.bufferedAmount <= MAX_BUFFERED_BYTES) {
      this.options.diagnostics?.recordBacklog(this.now() - this.backlogSince)
      this.backlogSince = null
    }

    const p = this.pending
    const clamped = Math.abs(p.dx) > MAX_POINTER_DELTA || Math.abs(p.dy) > MAX_POINTER_DELTA ||
      Math.abs(p.sx) > MAX_SCROLL_DELTA || Math.abs(p.sy) > MAX_SCROLL_DELTA
    const dx = take(p.dx, MAX_POINTER_DELTA)
    const dy = take(p.dy, MAX_POINTER_DELTA)
    if (dx !== 0 || dy !== 0) {
      p.dx -= dx
      p.dy -= dy
      this.sendInput({ type: 'input.pointer.move', dx, dy })
    }

    const sx = take(p.sx, MAX_SCROLL_DELTA)
    const sy = take(p.sy, MAX_SCROLL_DELTA)
    if (sx !== 0 || sy !== 0) {
      p.sx -= sx
      p.sy -= sy
      this.sendInput({ type: 'input.scroll', dx: sx, dy: sy })
    }

    // What did not fit in this message goes out next frame, even if the finger has stopped.
    if (clamped) this.requestFlush()
  }

  private sendInput(body: WithoutSeq<InputMessage>): number {
    this.seq += 1
    this.send({ ...body, seq: this.seq } as InputMessage)
    return this.seq
  }

  private send(message: ClientMessage): void {
    if (this.socket?.readyState === OPEN) this.socket.send(encodeClientMessage(message))
  }

  private connect(): void {
    this.teardown()
    this.pairingSent = false
    if (this.attempt === 0) this.setStatus({ kind: 'connecting' })
    this.seq = 0
    const socket: SocketLike = this.createSocket(this.options.url, {
      open: () => socket === this.socket && this.onOpen(),
      message: (data) => socket === this.socket && this.onMessage(data),
      close: (code, reason) => socket === this.socket && this.onClose(code, reason),
    })
    this.socket = socket
    this.openTimer = setTimeout(() => {
      this.openTimer = null
      if (socket === this.socket) this.failed(true)
    }, CONNECT_TIMEOUT_MS)
  }

  private onOpen(): void {
    if (this.openTimer) clearTimeout(this.openTimer)
    this.openTimer = null
    this.lastHeard = this.now()
    const credential = this.options.credentials.load()
    const pairing = this.pairing
    this.deviceId = null
    if (pairing && !(pairing.afterAuth && credential)) {
      // Pairing again from an app that holds a credential proves it, so the PC replaces that record.
      const replaces = credential ? { deviceId: credential.deviceId, secret: credential.secret } : undefined
      const deviceName = this.options.deviceName
      this.pairingSent = true
      this.send(pairing.token !== undefined ? { type: 'pair.request', token: pairing.token, deviceName, replaces } : { type: 'pair.request', code: pairing.code!, deviceName, replaces })
    } else if (credential) {
      this.deviceId = credential.deviceId
      this.send({ type: 'auth.request', deviceId: credential.deviceId, secret: credential.secret })
    } else {
      this.stop('not_paired')
      return
    }
    this.hostHeartbeatMs = DEFAULT_HEARTBEAT_MS
    this.startHeartbeat()
  }

  private onMessage(data: unknown): void {
    this.lastHeard = this.now()
    this.heardAt = Date.now()
    if (data instanceof ArrayBuffer) {
      // Binary from the PC: Screen Preview's pictures, Live's frames and (M2.4) the chunks of what the PC sends, each after
      // its header, never mixed (a photo's parts go the other way).
      if (this.binaryTarget === 'file') {
        if (this.ready && this.features.includes('files')) this.inbox.binary(data)
      } else if (this.ready && this.features.includes('screen')) {
        if (this.binaryTarget === 'live') this.live.binary(data)
        else this.screen.binary(data)
      }
      return
    }
    if (typeof data !== 'string') return
    const result = parseHostMessage(data)
    if (!result.ok) {
      // Most likely a stale page talking to an updated host: a message type this page doesn't know (such as
      // M1.5's context.app for a page left open across the update) asks for a reload, not "something went wrong".
      this.stop(result.error === 'unsupported_version' || result.error === 'unknown_type' ? 'unsupported_version' : 'protocol_error')
      return
    }

    const message = result.message
    switch (message.type) {
      case 'pair.pending':
        this.setStatus({ kind: 'awaiting_approval', code: message.code })
        break
      case 'pair.approved':
        this.options.credentials.save({ deviceId: message.deviceId, secret: message.secret, pairedAt: Date.now() })
        this.deviceId = message.deviceId
        this.pairing = null
        this.pairingSent = false
        this.update({ paired: true })
        break
      case 'transfer.text':
      case 'transfer.ack':
      case 'transfer.result':
        this.transfers.handle(message)
        break
      case 'photo.state':
      case 'photo.accept':
      case 'photo.ack':
      case 'photo.result':
      case 'photo.done':
        // Only a session granted the photos feature hears these; anything else is ignored.
        if (this.ready && this.features.includes('photos')) this.photos.handle(message)
        break
      case 'file.offer':
      case 'file.data':
      case 'file.cancel':
        // Only a session granted the files feature hears these; anything else is ignored.
        if (message.type === 'file.data') this.binaryTarget = 'file'
        if (this.ready && this.features.includes('files')) this.inbox.handle(message)
        break
      case 'push.state':
        if (this.ready && this.features.includes('notifications')) this.push.handle(message)
        break
      case 'buttons.state':
      case 'buttons.result':
        // Only a session granted the feature hears these; anything else is ignored.
        if (this.ready && this.features.includes('buttons')) this.buttons.handle(message)
        break
      case 'media.state':
      case 'media.art':
        if (this.ready && this.features.includes('media')) this.media.handle(message)
        break
      case 'power.state':
      case 'power.result':
        if (this.ready && this.features.includes('power')) this.power.handle(message)
        break
      case 'session.ready': {
        // Signed in with the stored credential: a QR link that came along wasn't needed.
        if (this.pairing?.afterAuth) this.pairing = null
        const stored = this.options.credentials.load()
        if (stored && stored.deviceId === this.deviceId && stored.hostName !== message.hostName) {
          this.options.credentials.save({ ...stored, hostName: message.hostName })
        }
        this.transfers.sessionStarted(message.features, message.secure)
        this.features = message.features
        this.update({ keyboardRefusal: null, knownHost: message.hostName })
        this.ready = true
        this.everReady = true
        this.attempt = 0
        this.hostHeartbeatMs = message.heartbeatIntervalMs
        this.startHeartbeat()
        this.setStatus({ kind: 'ready', hostName: message.hostName, secure: message.secure, features: message.features })
        this.screen.sessionStarted(message.features)
        this.inbox.sessionStarted(message.features)
        this.push.sessionStarted(message.features)
        this.buttons.sessionStarted(message.features)
        this.media.sessionStarted(message.features)
        this.power.sessionStarted(message.features)
        // Last: photos chosen or dropped while this connection was coming back go out now.
        this.photos.sessionStarted(message.features, message.secure)
        break
      }
      case 'input.refused':
        this.update({ keyboardRefusal: { seq: message.seq, error: message.error, at: this.now() } })
        for (const listener of this.keyboardListeners) listener({ seq: message.seq, error: message.error })
        break
      case 'input.ack':
        for (const listener of this.keyboardListeners) listener({ seq: message.seq, error: null })
        break
      case 'live.state':
      case 'live.frame':
      case 'live.stats':
        if (this.ready && this.features.includes('screen')) {
          if (message.type === 'live.frame') this.binaryTarget = 'live'
          this.live.handle(message)
        }
        break
      case 'screen.frame':
        this.binaryTarget = 'screen'
        if (this.ready && this.features.includes('screen')) this.screen.handle(message)
        break
      case 'screen.state':
      case 'screen.refused':
      case 'screen.pointed':
      case 'screen.point_refused':
        if (this.ready && this.features.includes('screen')) this.screen.handle(message)
        break
      case 'context.app':
        // Only a session granted the context feature hears this; anything else is ignored.
        if (this.ready && this.features.includes('context')) {
          const app = isAppId(message.app) ? message.app : null
          this.update({ foreground: app === 'ableton' && message.version !== undefined ? { app, version: message.version } : { app } })
        }
        break
      case 'pong': {
        const receivedAt = this.now()
        this.latency.add(receivedAt - message.t)
        this.options.diagnostics?.recordPong({ ...message, pingSentAt: message.t, pongReceivedAt: receivedAt })
        this.update({ latency: this.latency.summary() })
        break
      }
    }
  }

  private onClose(code: number, reason?: string): void {
    // Read before anything changes: whether this was a pairing the user started, and whether its code went out.
    const explicit = this.explicitPairing()
    const sent = this.pairingSent
    this.teardown()
    switch (code) {
      case CloseCode.authFailed:
      case CloseCode.revoked: {
        // Forget only the credential that was refused: another page of this app may have paired since.
        if (this.deviceId !== null) this.options.credentials.clear(this.deviceId)
        const remaining = this.options.credentials.load()
        this.update({ paired: remaining !== null, knownHost: remaining?.hostName ?? null })
        if (code === CloseCode.authFailed && this.pairing?.afterAuth) {
          // The PC no longer knows this app: the QR link it came with pairs it now.
          this.pairing = { ...this.pairing, afterAuth: false }
          this.attempt = 0
          this.connect()
        } else if (remaining) {
          this.scheduleReconnect()
        } else {
          this.stop(code === CloseCode.revoked ? 'revoked' : 'auth_failed')
        }
        return
      }
      case CloseCode.pairingInvalid: {
        const typed = this.pairing?.code !== undefined
        this.pairing = null
        // A stale QR link that came along with a sign-in doesn't matter. A pairing the user started
        // always gets its answer, even when an older credential is stored (M1.4: it used to fall back
        // to signing in silently, which looked like nothing happened).
        if (!explicit && this.options.credentials.load()) this.scheduleReconnect()
        else this.stop(typed ? 'code_invalid' : 'pairing_invalid', pairingRefusal(reason) ?? undefined)
        return
      }
      case CloseCode.pairingDenied:
        this.pairing = null
        this.stop('pairing_denied')
        return
      case CloseCode.pairingTimeout:
        this.pairing = null
        this.stop('pairing_timeout')
        return
      case CloseCode.sessionReplaced:
        // Do not reconnect automatically, or two tabs/devices would keep taking control from each other. In the background
        // (M2.6) this counts as having left: opening Companion again takes control back, as it always did.
        if (!this.hidden) {
          this.stop('replaced')
          return
        }
        this.lockScreen.end('another device took over')
        this.suspend()
        return
      case CloseCode.unsupportedVersion:
        this.stop('unsupported_version')
        return
      case CloseCode.protocolError:
        this.stop('protocol_error')
        return
      case CloseCode.featureUnavailable:
        this.stop('feature_unavailable')
        return
      default:
        this.failed(false, explicit, sent)
    }
  }

  /**
   * The connection failed without an answer from the PC: closed, dropped, silent, or (timedOut) never
   * opened in time. A paired app keeps trying with backoff and keeps its credential. A pairing the user
   * started stops instead, saying whether its code went out: a sent code may be used up.
   */
  private failed(timedOut: boolean, explicit = this.explicitPairing(), sent = this.pairingSent): void {
    this.teardown()
    if (explicit) {
      if (sent) {
        this.pairing = null
        this.stop('pairing_interrupted')
        return
      }
      if (timedOut || this.attempt + 1 >= PAIRING_ATTEMPTS) {
        this.pairing = null
        this.stop('pairing_unreachable')
        return
      }
    }
    this.scheduleReconnect(timedOut)
  }

  private startHeartbeat(): void {
    if (this.heartbeat) clearInterval(this.heartbeat)
    const intervalMs = this.options.diagnostics?.isEnabled ? DIAGNOSTIC_PING_MS : this.hostHeartbeatMs
    const deadAfter = this.deadAfterMs()
    this.heartbeat = setInterval(() => {
      if (this.now() - this.lastHeard > deadAfter) {
        // Nothing heard, not even a pong: the link is dead even if the browser has not noticed yet
        // (e.g. Wi-Fi dropped). The host's idle timeout releases any held buttons on its side.
        this.failed(false)
        return
      }
      this.send({ type: 'ping', t: this.now() })
    }, intervalMs)
  }

  /** Nothing heard for this long, not even a pong: the connection is gone. */
  private deadAfterMs(): number {
    return Math.max(DEAD_AFTER_MS, this.hostHeartbeatMs * 2.5)
  }

  private scheduleReconnect(timedOut = false): void {
    this.attempt += 1
    const base = Math.min(MAX_BACKOFF_MS, 250 * 2 ** (this.attempt - 1))
    const retryInMs = Math.round(base * (0.75 + this.random() * 0.5))
    this.setStatus({ kind: 'reconnecting', attempt: this.attempt, retryInMs, lost: this.everReady, timedOut })
    this.retryTimer = setTimeout(() => {
      this.retryTimer = null
      this.connect()
    }, retryInMs)
  }

  private stop(reason: StopReason, refusal?: PairingRefusal): void {
    this.teardown()
    this.pairingSent = false
    if (reason !== 'pairing_interrupted') this.pairingInterrupted = false
    this.stops += 1
    this.update({ status: refusal ? { kind: 'stopped', reason, refusal } : { kind: 'stopped', reason }, stops: this.stops, heldPairing: this.heldToken !== null })
  }

  /** Drops the socket and all per-connection state. Its events are ignored from here on. */
  private teardown(): void {
    const socket = this.socket
    this.socket = null
    this.ready = false
    this.features = []
    this.transfers.sessionEnded()
    // A photo on its way is put back in line; the send goes on once connected again (M2.4: from what the PC kept).
    this.photos.sessionEnded()
    // What arrives from the PC keeps its whole chunks; the PC offers the rest again next time.
    this.inbox.sessionEnded()
    this.push.sessionEnded()
    this.buttons.sessionEnded()
    this.media.sessionEnded()
    this.power.sessionEnded()
    // A picture on its way belonged to that session; Auto Refresh and Live stop with it.
    this.screen.sessionEnded()
    this.live.sessionEnded()
    this.binaryTarget = 'screen'
    // What was in front belonged to that session: never act on it after a reconnection.
    if (this.snapshot.foreground !== null) this.update({ foreground: null })
    this.pending = { dx: 0, dy: 0, sx: 0, sy: 0 }
    this.backlogSince = null
    if (this.heartbeat) clearInterval(this.heartbeat)
    if (this.retryTimer) clearTimeout(this.retryTimer)
    if (this.openTimer) clearTimeout(this.openTimer)
    this.heartbeat = null
    this.retryTimer = null
    this.openTimer = null
    if (socket && socket.readyState <= OPEN) socket.close(1000)
  }

  private setStatus(status: ConnectionStatus): void {
    this.update({ status })
  }

  private update(partial: Partial<ConnectionSnapshot>): void {
    const pairing = this.explicitPairing() ? (this.pairing!.code !== undefined ? 'code' : 'qr') : null
    this.snapshot = { ...this.snapshot, ...partial, pairing }
    for (const listener of this.listeners) listener()
  }
}

/** The part of an accumulated value that goes out now: cut to 0.01 precision and clamped to the protocol limit. */
function take(value: number, limit: number): number {
  const clamped = Math.min(Math.max(value, -limit), limit)
  return Math.trunc(clamped * 100) / 100
}
