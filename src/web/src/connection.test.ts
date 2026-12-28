import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import fixtures from '../../shared/protocol/fixtures/protocol-v1.json'
import { CONNECT_TIMEOUT_MS, HostConnection, type SocketEvents, type SocketLike } from './connection'
import { phase } from './statusTone'
import { createCredentialStore } from './credentials'
import { Diagnostics } from './diagnostics'
import { INTERRUPTED_QUIT_MS, PLAYING_POLL_MS, type LockScreenEnvironment, type PlayerInfo } from './lockScreen'

const TOKEN = 'q3Jx9Vb2LmT0yKf8Hc1sZw'
const CREDENTIAL = { deviceId: 'Xk2pQ7vN0aLm4RtY8sWc1g', secret: 'Jb7Kq2Lx9Vn4Pz8Wm1Rt5Ys3Hd6Fg0Ac2Ue9Io7Mk4Q', pairedAt: 0 }

class FakeSocket implements SocketLike {
  readyState = 0
  bufferedAmount = 0
  closedWith: number | null = null
  readonly sent: Record<string, unknown>[] = []
  /** Binary messages (M2.3: a photo's parts). */
  readonly binary: Uint8Array[] = []
  private readonly events: SocketEvents

  constructor(events: SocketEvents) {
    this.events = events
  }

  send(data: string | Uint8Array<ArrayBuffer>): void {
    if (typeof data === 'string') this.sent.push(JSON.parse(data) as Record<string, unknown>)
    else this.binary.push(new Uint8Array(data))
  }

  close(code = 1000): void {
    this.closedWith = code
    this.readyState = 3
  }

  open(): void {
    this.readyState = 1
    this.events.open()
  }

  receive(message: Record<string, unknown>): void {
    this.events.message(JSON.stringify({ v: 1, ...message }))
  }

  /** A binary message, as the browser hands it over with binaryType 'arraybuffer' (M2.1: a picture's part). */
  receiveBinary(bytes: number): void {
    this.events.message(new Uint8Array(bytes).fill(7).buffer)
  }

  serverClose(code: number, reason?: string): void {
    this.readyState = 3
    this.events.close(code, reason)
  }

  types(): unknown[] {
    return this.sent.map((m) => m.type)
  }
}

const PUSH_KEY = 'BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8'

function setup({ paired = false, homeScreenFirst = false, lockScreenEnvironment = undefined as LockScreenEnvironment | undefined, clearWaiting = undefined as (() => void) | undefined } = {}) {
  const sockets: FakeSocket[] = []
  const frames: (() => void)[] = []
  const credentials = createCredentialStore(null)
  if (paired) credentials.save(CREDENTIAL)
  const diagnostics = new Diagnostics({ notifyDelayMs: 0 })
  const connection = new HostConnection({
    url: 'ws://192.168.1.18:47615/ws',
    deviceName: 'iPhone',
    credentials,
    createSocket: (_url, events) => {
      const socket = new FakeSocket(events)
      sockets.push(socket)
      return socket
    },
    scheduleFrame: (callback) => frames.push(callback),
    now: () => Date.now(),
    random: () => 0.5,
    diagnostics,
    homeScreenFirst,
    // M2.4: a browser that can have notifications: subscribing works at once.
    pushEnvironment: {
      support: () => 'supported',
      permission: () => 'granted',
      current: () => Promise.resolve(null),
      subscribe: () => Promise.resolve({ endpoint: 'https://web.push.apple.com/QGuQ', p256dh: PUSH_KEY, auth: 'BTBZMqHH6r4Tts7J_aSIgg', serverKey: PUSH_KEY }),
      unsubscribe: () => Promise.resolve(),
      now: () => Date.now(),
      ...(clearWaiting && { clearWaiting }),
    },
    ...(lockScreenEnvironment && { lockScreenEnvironment }),
    // Live video (M2.2): a decoder that takes everything and shows nothing, so the protocol can be exercised.
    liveEnvironment: {
      supported: () => true,
      createDecoder: () => ({ state: 'configured', configure() {}, decode() {}, flush: () => Promise.resolve(), close() {} }),
      setTimeout: () => 0,
      clearTimeout: () => {},
      now: () => Date.now(),
    },
  })
  return {
    connection,
    credentials,
    diagnostics,
    sockets,
    socket: () => sockets[sockets.length - 1]!,
    runFrames: () => frames.splice(0).forEach((frame) => frame()),
    status: () => connection.getSnapshot().status,
  }
}

/** The host's reply to a ping sent at `t` (host clock values are arbitrary). */
function pong(t: unknown) {
  return { type: 'pong', t, receivedAt: 5000, sentAt: 5000.05, maxGapMs: 250, maxStallMs: 0, maxInputMs: 0.02 }
}

/** A paired connection with an active session. */
function ready() {
  const t = setup({ paired: true })
  t.connection.start()
  t.socket().open()
  t.socket().receive({ type: 'session.ready', sessionId: 's1', hostName: 'DESKTOP-1', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: false, features: [] })
  t.socket().sent.length = 0
  return t
}

beforeEach(() => {
  vi.useFakeTimers()
})

afterEach(() => {
  vi.useRealTimers()
})

describe('pairing and authentication', () => {
  it('pairs with the QR token, stores the credential and becomes ready', () => {
    const t = setup()
    t.connection.start(TOKEN)
    t.socket().open()
    expect(t.socket().sent[0]).toEqual({ v: 1, type: 'pair.request', token: TOKEN, deviceName: 'iPhone' })

    t.socket().receive({ type: 'pair.pending', code: '482913', expiresInMs: 60000 })
    expect(t.status()).toEqual({ kind: 'awaiting_approval', code: '482913' })

    t.socket().receive({ type: 'pair.approved', deviceId: CREDENTIAL.deviceId, secret: CREDENTIAL.secret })
    expect(t.credentials.load()).toMatchObject({ deviceId: CREDENTIAL.deviceId, secret: CREDENTIAL.secret })
    expect(t.connection.getSnapshot().paired).toBe(true)

    t.socket().receive({ type: 'session.ready', sessionId: 's1', hostName: 'DESKTOP-1', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: false, features: [] })
    expect(t.status()).toEqual({ kind: 'ready', hostName: 'DESKTOP-1', secure: false, features: [] })
    expect(t.connection.isReady).toBe(true)
  })

  it('authenticates with the stored credential', () => {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    expect(t.socket().sent).toEqual([{ v: 1, type: 'auth.request', deviceId: CREDENTIAL.deviceId, secret: CREDENTIAL.secret }])
  })

  it('without a token or credential, asks the user to pair and opens no socket', () => {
    const t = setup()
    t.connection.start()
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'not_paired' })
    expect(t.sockets).toHaveLength(0)
  })

  it('forgets the credential when the host no longer knows this device', () => {
    const t = ready()
    t.socket().serverClose(4002)
    expect(t.credentials.load()).toBeNull()
    expect(t.connection.getSnapshot().paired).toBe(false)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'auth_failed' })
  })

  it('ignores a stale QR code when the phone is already paired', () => {
    const t = setup({ paired: true })
    t.connection.start(TOKEN)
    t.socket().open()
    t.socket().serverClose(4003)
    vi.advanceTimersByTime(250)
    t.socket().open()
    expect(t.socket().sent[0]).toMatchObject({ type: 'auth.request' })
  })

  it('forgets the credential and stays stopped when the PC revokes this device', () => {
    const t = ready()
    t.socket().serverClose(4007)
    vi.advanceTimersByTime(60_000)
    expect(t.credentials.load()).toBeNull()
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'revoked' })
    expect(t.sockets).toHaveLength(1)
  })

  it('reports the granted transport security and features from session.ready', () => {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's1', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: [] })
    expect(t.status()).toEqual({ kind: 'ready', hostName: 'PC', secure: true, features: [] })
  })

  it('stops without reconnecting when the host refuses a feature on this connection', () => {
    const t = ready()
    t.socket().serverClose(4009)
    vi.advanceTimersByTime(60_000)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'feature_unavailable' })
    expect(t.sockets).toHaveLength(1)
    expect(t.credentials.load()).not.toBeNull()
  })

  it('reconnects after the host closes LAN access for a network change', () => {
    const t = ready()
    t.socket().serverClose(1001)
    expect(t.status()).toMatchObject({ kind: 'reconnecting', attempt: 1 })
    expect(t.credentials.load()).not.toBeNull()
  })

  it('stops with an update prompt when the host speaks another protocol version', () => {
    const t = ready()
    t.socket().receive({ v: 2, type: 'pong', t: 1 })
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'unsupported_version' })
  })

  it('asks for a reload when an updated host sends a message type this page doesn’t know (M1.5)', () => {
    const t = ready()
    t.socket().receive({ type: 'something.newer', x: 1 })
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'unsupported_version' })
    const broken = ready()
    broken.socket().receive({ type: 'input.ack', seq: 'x' })
    expect(broken.status()).toEqual({ kind: 'stopped', reason: 'protocol_error' })
  })
})

describe('the Home Screen app first (M1.9)', () => {
  it('an unpaired iPhone in Safari is guided to the Home Screen app and a scanned pairing link is held, unused', () => {
    const t = setup({ homeScreenFirst: true })

    t.connection.start(TOKEN)

    expect(t.status()).toEqual({ kind: 'stopped', reason: 'add_to_home_screen' })
    expect(t.connection.getSnapshot().heldPairing).toBe(true)
    expect(t.sockets).toHaveLength(0) // Nothing was sent: the code still works in the Home Screen app.
  })

  it('coming back to the page shows the same card and still holds the link', () => {
    const t = setup({ homeScreenFirst: true })
    t.connection.start(TOKEN)
    t.connection.suspend()
    t.connection.resume()

    expect(t.status()).toEqual({ kind: 'stopped', reason: 'add_to_home_screen' })
    expect(t.connection.hasHeldPairingLink).toBe(true)
    expect(t.sockets).toHaveLength(0)
  })

  it('choosing Safari pairs with the held link, which the PC still has to approve', () => {
    const t = setup({ homeScreenFirst: true })
    t.connection.start(TOKEN)

    t.connection.useInBrowser()
    t.socket().open()

    expect(t.socket().sent[0]).toMatchObject({ type: 'pair.request', token: TOKEN })
    expect(t.connection.getSnapshot().heldPairing).toBe(false)
    t.socket().receive({ type: 'pair.pending', code: '123456', expiresInMs: 60000 })
    expect(t.status()).toEqual({ kind: 'awaiting_approval', code: '123456' })
  })

  it('choosing Safari without a link shows the ways to pair', () => {
    const t = setup({ homeScreenFirst: true })
    t.connection.start()

    t.connection.useInBrowser()

    expect(t.status()).toEqual({ kind: 'stopped', reason: 'not_paired' })
    expect(t.sockets).toHaveLength(0)
  })

  it('a page that is already paired signs in as before, and the Home Screen app pairs straight away', () => {
    const paired = setup({ paired: true, homeScreenFirst: true })
    paired.connection.start(TOKEN)
    paired.socket().open()
    expect(paired.socket().sent[0]).toMatchObject({ type: 'auth.request' })

    const app = setup() // The Home Screen app (standalone): no guidance.
    app.connection.start()
    expect(app.status()).toEqual({ kind: 'stopped', reason: 'not_paired' })
    app.connection.pairWithToken(TOKEN)
    app.socket().open()
    expect(app.socket().sent[0]).toMatchObject({ type: 'pair.request', token: TOKEN })
  })
})

describe('pairing from inside the app (M1.3)', () => {
  const SESSION = { type: 'session.ready', sessionId: 's1', hostName: 'DESKTOP-1', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: [] }
  const NEW = { deviceId: 'Nw4pQ7vN0aLm4RtY8sWc1g', secret: 'Nn7Kq2Lx9Vn4Pz8Wm1Rt5Ys3Hd6Fg0Ac2Ue9Io7Mk4Q' }

  it('pairs with the typed code', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    t.socket().open()
    expect(t.socket().sent[0]).toEqual({ v: 1, type: 'pair.request', code: '48210937', deviceName: 'iPhone' })
    t.socket().receive({ type: 'pair.pending', code: '482913', expiresInMs: 60000 })
    t.socket().receive({ type: 'pair.approved', ...NEW })
    t.socket().receive(SESSION)
    expect(t.credentials.load()).toMatchObject(NEW)
    expect(t.status()).toMatchObject({ kind: 'ready' })
  })

  it('a QR link opened by an app that is already paired signs in, and never pairs again', () => {
    const t = setup({ paired: true })
    t.connection.start(TOKEN)
    t.socket().open()
    expect(t.socket().sent).toEqual([{ v: 1, type: 'auth.request', deviceId: CREDENTIAL.deviceId, secret: CREDENTIAL.secret }])
    t.socket().receive(SESSION)
    t.socket().serverClose(1001)
    vi.advanceTimersByTime(1000)
    t.socket().open()
    expect(t.socket().sent[0]).toMatchObject({ type: 'auth.request' })
  })

  it('a QR link pairs once the PC no longer knows this app', () => {
    const t = setup({ paired: true })
    t.connection.start(TOKEN)
    t.socket().open()
    t.socket().serverClose(4002)
    expect(t.credentials.load()).toBeNull()
    expect(t.sockets).toHaveLength(2) // Right away, no backoff.
    t.socket().open()
    expect(t.socket().sent[0]).toEqual({ v: 1, type: 'pair.request', token: TOKEN, deviceName: 'iPhone' })
  })

  it('pairing again from an app that holds a credential presents it as the one replaced', () => {
    const t = ready()
    t.connection.pairWithToken(TOKEN)
    t.socket().open()
    expect(t.socket().sent[0]).toEqual({ v: 1, type: 'pair.request', token: TOKEN, deviceName: 'iPhone', replaces: { deviceId: CREDENTIAL.deviceId, secret: CREDENTIAL.secret } })
    t.connection.pairWithCode('48210937')
    t.socket().open()
    expect(t.socket().sent[0]).toMatchObject({ code: '48210937', replaces: { deviceId: CREDENTIAL.deviceId } })
  })

  it('says whether a typed code or a QR code was refused', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    t.socket().open()
    t.socket().serverClose(4003)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'code_invalid' })
    t.connection.pairWithToken(TOKEN)
    t.socket().open()
    t.socket().serverClose(4003)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_invalid' })
  })

  it('never forgets a newer credential when an older one is refused', () => {
    const t = ready()
    t.credentials.save({ ...NEW, pairedAt: 1 }) // Another page of this app paired meanwhile.
    t.socket().serverClose(4002)
    expect(t.credentials.load()).toMatchObject(NEW)
    expect(t.status()).toMatchObject({ kind: 'reconnecting' })
    vi.advanceTimersByTime(1000)
    t.socket().open()
    expect(t.socket().sent[0]).toEqual({ v: 1, type: 'auth.request', ...NEW })
  })

  it('remembers the PC’s name for the next launch', () => {
    const t = ready()
    expect(t.credentials.load()?.hostName).toBe('DESKTOP-1')
    expect(t.connection.getSnapshot().knownHost).toBe('DESKTOP-1')
    const next = new HostConnection({ url: 'ws://x/ws', deviceName: 'iPhone', credentials: t.credentials, createSocket: () => new FakeSocket({ open() {}, message() {}, close() {} }) })
    expect(next.getSnapshot().knownHost).toBe('DESKTOP-1')
  })
})

describe('connection and pairing reliability (M1.4)', () => {
  const SESSION = { type: 'session.ready', sessionId: 's1', hostName: 'DESKTOP-1', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: [] }
  const NEW = { deviceId: 'Nw4pQ7vN0aLm4RtY8sWc1g', secret: 'Nn7Kq2Lx9Vn4Pz8Wm1Rt5Ys3Hd6Fg0Ac2Ue9Io7Mk4Q' }

  it('gives up on a socket that never opens, instead of showing Connecting forever', () => {
    const t = setup({ paired: true })
    t.connection.start()
    expect(t.status()).toEqual({ kind: 'connecting' })
    vi.advanceTimersByTime(CONNECT_TIMEOUT_MS - 1)
    expect(t.status()).toEqual({ kind: 'connecting' })
    vi.advanceTimersByTime(1)
    expect(t.status()).toEqual({ kind: 'reconnecting', attempt: 1, retryInMs: 250, lost: false, timedOut: true })
    expect(phase(t.status())).toBe('unreachable')
    expect(t.sockets[0]!.closedWith).toBe(1000)
    // It keeps trying, and keeps the credential.
    vi.advanceTimersByTime(250)
    expect(t.sockets).toHaveLength(2)
    expect(t.credentials.load()).not.toBeNull()
  })

  it('reads a quick failure at start as connecting, and only then as unreachable', () => {
    const t = setup({ paired: true })
    t.connection.start()
    const phases = []
    for (let i = 0; i < 3; i++) {
      t.socket().serverClose(1006)
      phases.push(phase(t.status()))
      vi.runOnlyPendingTimers()
    }
    expect(phases).toEqual(['connecting', 'connecting', 'unreachable'])
  })

  it('reads a dropped session as reconnecting, then unreachable', () => {
    const t = ready()
    t.socket().serverClose(1006)
    expect(phase(t.status())).toBe('reconnecting')
    vi.advanceTimersByTime(250)
    t.socket().serverClose(1006)
    expect(phase(t.status())).toBe('reconnecting')
    vi.advanceTimersByTime(500)
    t.socket().serverClose(1006)
    expect(phase(t.status())).toBe('unreachable')
  })

  it('Try again connects right away and starts the count over', () => {
    const t = setup({ paired: true })
    t.connection.start()
    vi.advanceTimersByTime(CONNECT_TIMEOUT_MS)
    expect(phase(t.status())).toBe('unreachable')
    t.connection.retryNow()
    expect(t.sockets).toHaveLength(2)
    expect(t.status()).toEqual({ kind: 'connecting' })
    t.socket().open()
    t.socket().receive(SESSION)
    expect(t.status()).toMatchObject({ kind: 'ready' })
  })

  it('never forgets the credential over network failures, however many', () => {
    const t = setup({ paired: true })
    t.connection.start()
    for (let i = 0; i < 20; i++) {
      if (i % 2) t.socket().serverClose(1006)
      else vi.advanceTimersByTime(CONNECT_TIMEOUT_MS)
      vi.runOnlyPendingTimers()
    }
    expect(t.credentials.load()).toMatchObject({ deviceId: CREDENTIAL.deviceId })
    expect(t.connection.getSnapshot().paired).toBe(true)
    expect(t.status()).toMatchObject({ kind: 'reconnecting' })
  })

  it('says why the PC refused a code, and stays quiet about an older host’s reason', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    t.socket().open()
    t.socket().serverClose(4003, 'expired: the pairing code has expired')
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'code_invalid', refusal: 'expired' })

    t.connection.pairWithToken(TOKEN)
    t.socket().open()
    t.socket().serverClose(4003, 'replaced: this QR code is no longer the current one')
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_invalid', refusal: 'replaced' })

    t.connection.pairWithCode('48210937')
    t.socket().open()
    t.socket().serverClose(4003, 'pairing code is invalid, expired or already used')
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'code_invalid' })
  })

  it('answers a pairing the user started even when an older credential is stored (it used to sign in silently)', () => {
    const t = ready()
    t.connection.pairWithToken(TOKEN)
    t.socket().open()
    t.socket().serverClose(4003, 'used: the pairing code was already used')
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_invalid', refusal: 'used' })
    vi.advanceTimersByTime(60_000)
    expect(t.sockets).toHaveLength(2) // No silent sign-in behind the answer.
    expect(t.credentials.load()).toMatchObject({ deviceId: CREDENTIAL.deviceId }) // Still there for Use the current pairing.
  })

  it('counts every answer, so the same refusal twice still reads as new', () => {
    const t = setup()
    const before = t.connection.getSnapshot().stops
    for (let i = 0; i < 2; i++) {
      t.connection.pairWithCode('48210937')
      t.socket().open()
      t.socket().serverClose(4003, 'wrong_code: the typed code doesn’t match')
    }
    expect(t.connection.getSnapshot().stops).toBe(before + 2)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'code_invalid', refusal: 'wrong_code' })
  })

  it('stops a pairing that can’t reach the PC, and says its code wasn’t used', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    vi.advanceTimersByTime(CONNECT_TIMEOUT_MS)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_unreachable' })
    expect(t.sockets).toHaveLength(1)

    // Quick failures: a few tries, then the same answer, never an endless spinner.
    t.connection.pairWithCode('48210937')
    for (let i = 0; i < 3; i++) {
      t.socket().serverClose(1006)
      vi.runOnlyPendingTimers()
    }
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_unreachable' })
    expect(t.sockets).toHaveLength(4)
    expect(t.sockets.every((s) => !s.sent.some((m) => m.type === 'pair.request'))).toBe(true)
  })

  it('never resends a code after the connection dropped with it: pairing was interrupted', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    t.socket().open()
    t.socket().serverClose(1006)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_interrupted' })
    vi.advanceTimersByTime(60_000)
    expect(t.sockets).toHaveLength(1)
  })

  it('a silent link while waiting for approval interrupts pairing too', () => {
    const t = setup()
    t.connection.pairWithToken(TOKEN)
    t.socket().open()
    t.socket().receive({ type: 'pair.pending', code: '482913', expiresInMs: 60000 })
    expect(phase(t.status())).toBe('approval')
    vi.advanceTimersByTime(6000)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_interrupted' })
  })

  it('hiding the app while waiting for approval says so on return, without resending the code', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    t.socket().open()
    t.socket().receive({ type: 'pair.pending', code: '482913', expiresInMs: 60000 })
    t.connection.suspend()
    t.connection.resume()
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_interrupted' })
    expect(t.sockets).toHaveLength(1)
  })

  it('hiding the app before the code went out pairs on return', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    t.connection.suspend()
    t.connection.resume()
    t.socket().open()
    expect(t.socket().sent[0]).toMatchObject({ type: 'pair.request', code: '48210937' })
  })

  it('tells the card how a pairing the user started is going', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    expect(t.connection.getSnapshot().pairing).toBe('code')
    t.socket().open()
    t.socket().receive({ type: 'pair.pending', code: '482913', expiresInMs: 60000 })
    expect(t.connection.getSnapshot().pairing).toBe('code')
    t.socket().receive({ type: 'pair.approved', ...NEW })
    expect(t.connection.getSnapshot().pairing).toBeNull()

    // A QR link that only signs in first is not a pairing the user started.
    const paired = setup({ paired: true })
    paired.connection.start(TOKEN)
    expect(paired.connection.getSnapshot().pairing).toBeNull()
  })

  it('Pair again keeps the current pairing until a new one is approved', () => {
    const t = ready()
    t.connection.requestPairing()
    expect(t.socket().types()).toEqual(['input.release_all'])
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'pairing_requested' })
    expect(t.connection.getSnapshot().paired).toBe(true)
    expect(t.credentials.load()).toMatchObject({ deviceId: CREDENTIAL.deviceId })

    // Use the current pairing.
    t.connection.start()
    t.socket().open()
    expect(t.socket().sent[0]).toMatchObject({ type: 'auth.request', deviceId: CREDENTIAL.deviceId })
  })

  it('Cancel ends a pairing the user started and goes back to the ways to pair', () => {
    const t = setup()
    t.connection.pairWithCode('48210937')
    t.socket().open()
    t.socket().receive({ type: 'pair.pending', code: '482913', expiresInMs: 60000 })
    t.connection.cancelPairing()
    expect(t.socket().closedWith).toBe(1000)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'not_paired' })

    const paired = ready()
    paired.connection.pairWithCode('48210937')
    paired.connection.cancelPairing()
    expect(paired.status()).toEqual({ kind: 'stopped', reason: 'pairing_requested' })
  })

  it('shows Access revoked when the PC refuses a revoked credential at sign-in', () => {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    t.socket().serverClose(4007)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'revoked' })
    expect(t.credentials.load()).toBeNull()
    vi.advanceTimersByTime(60_000)
    expect(t.sockets).toHaveLength(1)
  })

  it('drops nothing held and sends nothing while stopped for pairing', () => {
    const t = ready()
    t.connection.button('left', 'down')
    t.connection.requestPairing()
    expect(t.socket().types()).toEqual(['input.button', 'input.release_all'])
    t.connection.move(5, 5)
    t.connection.click('left')
    t.runFrames()
    expect(t.socket().types()).toEqual(['input.button', 'input.release_all'])
  })
})

describe('input path', () => {
  it('coalesces motion into one message per animation frame', () => {
    const t = ready()
    t.connection.move(1, 2)
    t.connection.move(3, 4.5)
    expect(t.socket().sent).toEqual([])
    t.runFrames()
    expect(t.socket().sent).toEqual([{ v: 1, type: 'input.pointer.move', dx: 4, dy: 6.5, seq: 1 }])
  })

  it('flushes pending motion before a button, so the click lands where the pointer is', () => {
    const t = ready()
    t.connection.move(5, 0)
    t.connection.click('left')
    expect(t.socket().sent).toEqual([
      { v: 1, type: 'input.pointer.move', dx: 5, dy: 0, seq: 1 },
      { v: 1, type: 'input.button', button: 'left', state: 'down', seq: 2 },
      { v: 1, type: 'input.button', button: 'left', state: 'up', seq: 3 },
    ])
  })

  it('holds motion back while the socket is congested, but never buttons', () => {
    const t = ready()
    t.socket().bufferedAmount = 100_000
    t.connection.move(1, 0)
    t.runFrames()
    t.runFrames()
    expect(t.socket().sent).toEqual([])

    t.connection.button('right', 'down')
    expect(t.socket().types()).toEqual(['input.pointer.move', 'input.button'])

    t.socket().bufferedAmount = 0
    t.connection.scroll(0, 120)
    t.runFrames()
    expect(t.socket().sent.at(-1)).toEqual({ v: 1, type: 'input.scroll', dx: 0, dy: 120, seq: 3 })
  })

  it('splits accumulated motion that exceeds the protocol limit', () => {
    const t = ready()
    t.connection.move(5000, -10)
    t.runFrames()
    t.runFrames()
    expect(t.socket().sent).toEqual([
      { v: 1, type: 'input.pointer.move', dx: 4096, dy: -10, seq: 1 },
      { v: 1, type: 'input.pointer.move', dx: 904, dy: 0, seq: 2 },
    ])
  })

  it('sends zoom steps after pending motion, split to the protocol limit', () => {
    const t = ready()
    t.connection.move(3, 0)
    t.connection.zoom(12)
    t.connection.zoom(-1)
    expect(t.socket().sent).toEqual([
      { v: 1, type: 'input.pointer.move', dx: 3, dy: 0, seq: 1 },
      { v: 1, type: 'input.zoom', steps: 10, seq: 2 },
      { v: 1, type: 'input.zoom', steps: 2, seq: 3 },
      { v: 1, type: 'input.zoom', steps: -1, seq: 4 },
    ])
  })

  it('discards input while there is no session', () => {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    t.connection.move(10, 10)
    t.connection.click('left')
    t.connection.releaseAll()
    t.runFrames()
    expect(t.socket().types()).toEqual(['auth.request'])
  })

  it('releases buttons and disconnects when the page is hidden, then reconnects', () => {
    const t = ready()
    t.connection.suspend()
    expect(t.socket().types()).toEqual(['input.release_all'])
    expect(t.socket().closedWith).toBe(1000)
    expect(t.status()).toEqual({ kind: 'suspended' })

    t.connection.resume()
    expect(t.sockets).toHaveLength(2)
  })

  it('sends exactly the fields the protocol contract defines for each message type', async () => {
    const t = setup()
    t.connection.start(TOKEN)
    t.socket().open()
    t.socket().receive({ type: 'pair.approved', deviceId: CREDENTIAL.deviceId, secret: CREDENTIAL.secret })
    t.socket().receive({ type: 'session.ready', sessionId: 's1', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: ['clipboard', 'keyboard', 'screen', 'photos', 'files', 'notifications', 'buttons', 'media', 'power'] })
    // M2.5: a button pressed; Now Playing asked for, a skip and a jump, the volume (unmuting, muting, a level); power: a lock,
    // then a countdown stopped.
    t.socket().receive({ type: 'buttons.state', buttons: [{ id: 'b1Xk2pQ7', label: 'Music', kind: 'app', color: 'green' }] })
    t.connection.buttons.press('b1Xk2pQ7')
    const stopWatching = t.connection.media.watch()
    const session = { title: 'Night Drive', status: 'playing', positionMs: 0, durationMs: 1000, canPlay: true, canPause: true, canNext: true, canPrevious: true, canSeek: true }
    t.socket().receive({ type: 'media.state', session, volume: { level: 10, muted: true } })
    t.connection.media.control('next')
    t.connection.media.control('seek', 500)
    t.connection.media.setVolume(20)
    vi.advanceTimersByTime(200)
    t.connection.media.setMuted(true)
    vi.advanceTimersByTime(2000)
    t.socket().receive({ type: 'media.state', session, volume: { level: 20, muted: false } })
    t.connection.media.setVolume(40)
    stopWatching()
    t.socket().receive({ type: 'power.state', enabled: true, actions: ['lock', 'shutdown'] })
    t.connection.power.run('lock')
    t.socket().receive({ type: 'power.result', action: 'lock', ok: true })
    t.connection.power.cancel()
    // M2.4: something from the PC (taken, a chunk acknowledged, then dismissed while it arrives), and notifications
    // (turned on, tested, turned off).
    t.socket().receive({ type: 'file.offer', id: 1, name: 'a.jpg', kind: 'photo', mime: 'image/jpeg', bytes: 70000 })
    t.socket().receive({ type: 'file.data', id: 1, offset: 0, bytes: 65536, parts: 2 })
    t.socket().receiveBinary(32768)
    t.socket().receiveBinary(32768)
    t.connection.inbox.dismiss(1)
    t.connection.inbox.hold(true) // M2.6: connected, but in the background.
    t.connection.inbox.hold(false)
    t.socket().receive({ type: 'push.state', key: PUSH_KEY, subscribed: false })
    await t.connection.push.turnOn()
    t.socket().receive({ type: 'push.state', key: PUSH_KEY, subscribed: true })
    t.connection.push.test()
    await t.connection.push.turnOff()
    // Photos (M2.3): one offered and cancelled (the send then ends).
    t.connection.photos.choose([{ name: 'a.jpg', size: 10, type: 'image/jpeg', slice: () => ({ arrayBuffer: () => Promise.resolve(new ArrayBuffer(10)) }) }])
    t.connection.photos.cancel()
    t.connection.move(1, 1)
    t.connection.scroll(0, 10)
    t.runFrames()
    t.connection.typeText('hi', 1, 3)
    t.connection.pressKey('KeyS', ['ctrl'])
    t.connection.holdModifier('alt', 'down')
    t.connection.runAction({ kind: 'keys', chords: [['ctrl', 'KeyC']] })
    t.connection.button('middle', 'down')
    t.connection.zoom(1)
    t.connection.dragStart(1, 0)
    t.connection.releaseAll()
    t.connection.transfers.send('x'.repeat(20000), 'clipboard')
    t.connection.transfers.cancel()
    t.connection.transfers.requestClipboard()
    const request = t.socket().sent.find((m) => m.type === 'clipboard.get')!
    t.socket().receive({ type: 'transfer.text', id: request.id, source: 'clipboard', part: 0, parts: 1, text: 'from the PC' })
    t.connection.screen.open()
    t.socket().receive({ type: 'screen.state', enabled: true, displays: [{ width: 1920, height: 1080, primary: true }] })
    // A picture, then Interact mode's pointing at it (M2.1).
    const capture = t.socket().sent.find((m) => m.type === 'screen.capture')!
    t.socket().receive({ type: 'screen.frame', id: capture.id, display: 0, width: 1920, height: 1080, format: 'jpeg', bytes: 100, parts: 1, displays: [{ width: 1920, height: 1080, primary: true }] })
    t.socket().receiveBinary(100)
    t.connection.screen.pointAt(t.connection.screen.getSnapshot().image!, 0.5, 0.5)
    // Live (M2.2): started, a frame that can't be decoded yet (acknowledged, a key frame asked for), a tap on it, stopped.
    t.connection.live.start(0, '720p')
    t.socket().receive({ type: 'live.state', state: 'running', display: 0, width: 1280, height: 720, quality: '720p' })
    t.socket().receive({ type: 'live.frame', seq: 1, key: false, bytes: 4, parts: 1 })
    t.socket().receiveBinary(4)
    t.connection.screen.handle({ type: 'screen.pointed', id: 1 })
    t.connection.screen.pointAtLive(1, 0, 0.5, 0.5)
    t.connection.live.stop()
    t.connection.screen.close()
    vi.advanceTimersByTime(2000)
    t.socket().serverClose(1006)
    vi.advanceTimersByTime(250)
    t.socket().open()

    const sent = t.sockets.flatMap((s) => s.sent)
    // Every field set a fixture shows for a type (pair.request has a token, a code and a replacing variant).
    const shapesByType = new Map<string, Set<string>>()
    for (const c of fixtures.clientToHost.valid.filter((c) => !('extraFields' in c))) {
      const shapes = shapesByType.get(c.message.type) ?? new Set<string>()
      shapes.add(Object.keys(c.message).sort().join(','))
      shapesByType.set(c.message.type, shapes)
    }
    expect(new Set(sent.map((m) => m.type))).toEqual(new Set(shapesByType.keys()))
    for (const message of sent) {
      expect(shapesByType.get(String(message.type))).toContain(Object.keys(message).sort().join(','))
    }
  })
})

/** A phone with a system player (M2.6): two sounds, which the phone may stop and start itself, and what the player shows. */
function fakePlayer() {
  const sounds: { playing: boolean; changed: () => void }[] = []
  const set = (playing: boolean) => {
    for (const sound of sounds) sound.playing = playing
    for (const sound of sounds) sound.changed()
  }
  const player = {
    info: null as PlayerInfo | null,
    taken: false,
    call: () => {
      player.taken = true
      set(false)
    },
    callEnds: () => {
      player.taken = false
      set(true)
    },
  }
  const env: LockScreenEnvironment = {
    supported: () => true,
    now: () => Date.now(),
    setTimeout: (callback, ms) => setTimeout(callback, ms),
    clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
    load: () => false,
    save: () => undefined,
    createSound: (changed) => {
      const sound = { playing: false, changed }
      sounds.push(sound)
      return {
        load: () => undefined,
        play: () => {
          sound.playing = true
          return Promise.resolve()
        },
        pause: () => void (sound.playing = false),
        release: () => void (sound.playing = false),
        get playing() {
          return sound.playing
        },
      }
    },
    tapCounts: () => true,
    audioTaken: () => player.taken,
    describe: (info) => void (player.info = info),
    time: () => undefined,
    playing: () => undefined,
    commands: () => undefined,
  }
  return { player, env }
}

describe('in the background with the Lock Screen controls up (M2.6)', () => {
  const SESSION = { title: 'Night Drive', status: 'playing', positionMs: 0, durationMs: 200_000, canPlay: true, canPause: true, canNext: true, canPrevious: true, canSeek: true }
  const READY = { type: 'session.ready', sessionId: 's1', hostName: 'DESKTOP-1', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: ['keyboard', 'screen', 'photos', 'files', 'notifications', 'media'] }

  /** Connected, the Media page open, the controls up for a playing track. */
  async function up() {
    const { player, env } = fakePlayer()
    let cleared = 0
    const t = setup({ paired: true, lockScreenEnvironment: env, clearWaiting: () => void (cleared += 1) })
    t.connection.start()
    t.socket().open()
    t.socket().receive(READY)
    t.connection.media.watch()
    t.socket().receive({ type: 'media.state', session: SESSION, volume: null })
    t.connection.lockScreen.setEnabled(true)
    await vi.advanceTimersByTimeAsync(0)
    expect(t.connection.lockScreen.getSnapshot().phase).toBe('on')
    cleared = 0
    t.socket().sent.length = 0
    /** The PC answers whatever this socket was asked, for as long as time goes on. */
    const run = async (ms: number) => {
      for (let left = ms; left > 0; left -= 500) {
        const before = t.socket().sent.length
        await vi.advanceTimersByTimeAsync(Math.min(500, left))
        for (const message of t.socket().sent.slice(before)) {
          if (message.type === 'ping') t.socket().receive(pong(message.t))
          if (message.type === 'media.get') t.socket().receive({ type: 'media.state', session: SESSION, volume: null })
        }
      }
    }
    return { ...t, player, run, cleared: () => cleared, input: () => t.socket().types().filter((type) => type !== 'ping' && type !== 'media.get') }
  }

  it('the session goes on, quietly: nothing held, nobody viewing, nothing new taken, and the PC asked less often', async () => {
    const t = await up()
    t.connection.screen.open()
    t.socket().receive({ type: 'screen.state', enabled: true, displays: [{ width: 1920, height: 1080, primary: true }] })
    t.connection.button('left', 'down')
    t.socket().sent.length = 0
    t.connection.pageHidden()
    t.connection.pageHidden() // The browser may say it twice.
    expect(t.socket().closedWith).toBeNull()
    expect(t.input()).toEqual(['input.release_all', 'screen.close', 'file.hold'])
    expect(t.socket().sent.at(-1)).toMatchObject({ type: 'file.hold', hold: true })

    t.socket().sent.length = 0
    await t.run(PLAYING_POLL_MS * 8)
    expect(t.status().kind).toBe('ready')
    expect(t.socket().types().filter((type) => type === 'media.get')).toHaveLength(8)
    // What the owner sends from the PC now waits there, with a notification: an offer already on its way isn't taken.
    t.socket().receive({ type: 'file.offer', id: 4, name: 'a.jpg', kind: 'photo', mime: 'image/jpeg', bytes: 10 })
    expect(t.input()).toEqual([])
    expect(t.connection.inbox.getSnapshot().items).toEqual([])
    expect(t.cleared()).toBe(0)
  })

  it('back in front it all comes back: files, the preview with a fresh picture, the page asking every second', async () => {
    const t = await up()
    t.connection.screen.open()
    t.socket().receive({ type: 'screen.state', enabled: true, displays: [{ width: 1920, height: 1080, primary: true }] })
    t.connection.pageHidden()
    await t.run(60_000)
    t.socket().sent.length = 0
    t.connection.pageShown()
    expect(t.sockets).toHaveLength(1)
    expect(t.socket().types()).toEqual(['ping', 'screen.open', 'file.hold', 'media.get'])
    expect(t.socket().sent[2]).toMatchObject({ hold: false })
    expect(t.cleared()).toBe(1) // The notice that something waits: it arrives now.
    t.socket().receive({ type: 'file.offer', id: 4, name: 'a.jpg', kind: 'photo', mime: 'image/jpeg', bytes: 10 })
    expect(t.socket().sent.at(-1)).toMatchObject({ type: 'file.accept', id: 4 })
  })

  it('without the controls nothing changed: it disconnects, and connects again in front', async () => {
    const t = await up()
    t.connection.lockScreen.setEnabled(false)
    t.connection.pageHidden()
    expect(t.input()).toEqual(['input.release_all'])
    expect(t.socket().closedWith).toBe(1000)
    expect(t.status()).toEqual({ kind: 'suspended' })
    t.connection.pageShown()
    expect(t.sockets).toHaveLength(2)
    t.socket().open()
    t.socket().receive(READY)
    expect(t.socket().types()).not.toContain('file.hold') // The PC starts a session taking files.
    expect(t.cleared()).toBe(1)
  })

  it('a socket that heard nothing while iOS had the page stopped is replaced at once', async () => {
    const t = await up()
    t.connection.pageHidden()
    await t.run(4000)
    vi.setSystemTime(Date.now() + 10 * 60_000) // Ten minutes pass; no timer ran.
    t.connection.pageShown()
    expect(t.sockets).toHaveLength(2)
    expect(t.sockets[0]!.closedWith).toBe(1000)
    expect(t.status().kind).toBe('connecting')
  })

  it('a connection lost in the background comes back there, and the PC keeps new things from the start', async () => {
    const t = await up()
    t.connection.pageHidden()
    t.socket().serverClose(1006)
    await vi.advanceTimersByTimeAsync(300)
    t.socket().open()
    t.socket().receive(READY)
    expect(t.socket().types()).toEqual(['auth.request', 'file.hold', 'media.get'])
    expect(t.socket().sent[1]).toMatchObject({ hold: true })
    expect(t.cleared()).toBe(0) // Still waiting on the PC: the notification stays.
    t.connection.pageShown()
    expect(t.cleared()).toBe(1)
  })

  it('a call ends the session before iOS stops the page; after the call it connects again', async () => {
    const t = await up()
    t.connection.pageHidden()
    t.player.call()
    await vi.advanceTimersByTimeAsync(INTERRUPTED_QUIT_MS)
    expect(t.status()).toEqual({ kind: 'suspended' })
    expect(t.socket().closedWith).toBe(1000)
    await vi.advanceTimersByTimeAsync(60_000)
    expect(t.sockets).toHaveLength(1)
    t.player.callEnds()
    expect(t.sockets).toHaveLength(2)
    t.socket().open()
    t.socket().receive(READY)
    t.socket().receive({ type: 'media.state', session: SESSION, volume: null })
    expect(t.connection.lockScreen.getSnapshot().phase).toBe('on')
    expect(t.player.info?.title).toBe('Night Drive')
  })

  it('a call that stopped the page at once: the socket that looks alive is replaced after it', async () => {
    const t = await up()
    t.connection.pageHidden()
    await t.run(2000)
    t.player.call()
    vi.setSystemTime(Date.now() + 5 * 60_000) // Five minutes on the phone; no timer ran, not even the one that ends the session.
    expect(t.status().kind).toBe('ready')
    t.player.callEnds()
    expect(t.sockets).toHaveLength(2)
    expect(t.sockets[0]!.closedWith).toBe(1000)
  })

  it('Live stops when Companion leaves, and stays stopped', async () => {
    const t = await up()
    t.connection.screen.open()
    t.socket().receive({ type: 'screen.state', enabled: true, displays: [{ width: 1920, height: 1080, primary: true }] })
    t.connection.live.start(0, '720p')
    t.socket().receive({ type: 'live.state', state: 'running', display: 0, width: 1280, height: 720, quality: '720p' })
    t.socket().sent.length = 0
    t.connection.pageHidden()
    expect(t.input()).toEqual(['input.release_all', 'live.stop', 'screen.close', 'file.hold'])
    expect(t.connection.live.getSnapshot()).toMatchObject({ state: 'off', reason: 'background' })
    t.connection.pageShown()
    expect(t.input().slice(4)).toEqual(['screen.open', 'file.hold'])
  })

  it('another device taking over in the background ends it; opened again, Companion takes control back', async () => {
    const t = await up()
    t.connection.pageHidden()
    t.socket().serverClose(4006)
    expect(t.status()).toEqual({ kind: 'suspended' })
    expect(t.player.info).toBeNull()
    await vi.advanceTimersByTimeAsync(60_000)
    expect(t.sockets).toHaveLength(1) // Never by itself: two devices would take it from each other.
    t.connection.pageShown()
    expect(t.sockets).toHaveLength(2)
  })

  it('a page that closes ends the controls and the session', async () => {
    const t = await up()
    t.connection.pageClosed()
    expect(t.player.info).toBeNull()
    expect(t.status()).toEqual({ kind: 'suspended' })

    const hidden = await up()
    hidden.connection.pageHidden()
    hidden.connection.pageClosed()
    expect(hidden.player.info).toBeNull()
    expect(hidden.status()).toEqual({ kind: 'suspended' })
  })

  it('photos on their way go on in the background', async () => {
    const t = await up()
    t.socket().receive({ type: 'photo.state', enabled: true, videos: true })
    t.connection.photos.choose([{ name: 'a.jpg', size: 10, type: 'image/jpeg', slice: () => ({ arrayBuffer: () => Promise.resolve(new ArrayBuffer(10)) }) }])
    const offer = t.socket().sent.find((m) => m.type === 'photo.offer')!
    t.connection.pageHidden()
    t.socket().receive({ type: 'photo.accept', id: offer.id })
    await vi.advanceTimersByTimeAsync(10)
    expect(t.socket().binary).toHaveLength(1)
  })
})

describe('heartbeat and reconnection', () => {
  it('pings on the host-provided interval and measures the round trip', () => {
    const t = ready()
    vi.advanceTimersByTime(2000)
    const ping = t.socket().sent[0]!
    expect(ping.type).toBe('ping')
    vi.advanceTimersByTime(25)
    t.socket().receive(pong(ping.t))
    expect(t.connection.getSnapshot().latency).toEqual({ medianMs: 25, p95Ms: 25, samples: 1 })
  })

  it('pings 4x per second while diagnostics are on and feeds the pong timing to them', () => {
    const t = ready()
    t.connection.setDiagnostics(true)
    vi.advanceTimersByTime(250)
    const ping = t.socket().sent[0]!
    expect(ping.type).toBe('ping')
    t.socket().receive(pong(ping.t))
    expect(t.diagnostics.getSnapshot().samples).toBe(1)

    t.connection.setDiagnostics(false)
    t.socket().sent.length = 0
    vi.advanceTimersByTime(1999)
    expect(t.socket().sent).toEqual([])
    vi.advanceTimersByTime(1)
    expect(t.socket().types()).toEqual(['ping'])
  })

  it('records how long motion was held back by a backed-up socket (diagnostics)', () => {
    const t = ready()
    t.connection.setDiagnostics(true)
    t.socket().bufferedAmount = 100_000
    t.connection.move(1, 0)
    t.runFrames()
    vi.advanceTimersByTime(400)
    t.socket().bufferedAmount = 0
    t.runFrames()
    expect(t.socket().types()).toContain('input.pointer.move')
    expect(t.diagnostics.getSnapshot().recent).toEqual([expect.objectContaining({ source: 'send-backlog', ms: 400 })])
  })

  it('treats a silent host as gone, even if the socket still looks open', () => {
    const t = ready()
    vi.advanceTimersByTime(6000)
    expect(t.socket().closedWith).toBe(1000)
    expect(t.status()).toMatchObject({ kind: 'reconnecting', attempt: 1 })
    vi.advanceTimersByTime(250)
    expect(t.sockets).toHaveLength(2)
  })

  it('backs off exponentially and resets after a successful session', () => {
    const t = ready()
    t.socket().serverClose(1006)
    expect(t.status()).toEqual({ kind: 'reconnecting', attempt: 1, retryInMs: 250, lost: true, timedOut: false })
    vi.advanceTimersByTime(250)
    t.socket().serverClose(1006)
    expect(t.status()).toEqual({ kind: 'reconnecting', attempt: 2, retryInMs: 500, lost: true, timedOut: false })
    vi.advanceTimersByTime(500)
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's2', hostName: 'DESKTOP-1', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: false, features: [] })
    t.socket().serverClose(1001)
    expect(t.status()).toEqual({ kind: 'reconnecting', attempt: 1, retryInMs: 250, lost: true, timedOut: false })
  })

  it('does not fight another device or tab for control', () => {
    const t = ready()
    t.socket().serverClose(4006)
    vi.advanceTimersByTime(60_000)
    expect(t.status()).toEqual({ kind: 'stopped', reason: 'replaced' })
    expect(t.sockets).toHaveLength(1)
  })
})

describe('the app in front (M1.5)', () => {
  const session = (features: string[]) => ({ type: 'session.ready', sessionId: 's1', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features })
  function contextReady(features = ['clipboard', 'context', 'keyboard']) {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    t.socket().receive(session(features))
    t.socket().sent.length = 0
    return t
  }

  it('hears which known app is in front, with Live’s version, and nothing else', () => {
    const t = contextReady()
    expect(t.connection.getSnapshot().foreground).toBeNull()
    t.socket().receive({ type: 'context.app', app: 'ableton', version: 12 })
    expect(t.connection.getSnapshot().foreground).toEqual({ app: 'ableton', version: 12 })
    t.socket().receive({ type: 'context.app', app: 'vscode', version: 3 })
    expect(t.connection.getSnapshot().foreground).toEqual({ app: 'vscode' })
    t.socket().receive({ type: 'context.app', app: 'figma' }) // A newer PC's app: no known app here.
    expect(t.connection.getSnapshot().foreground).toEqual({ app: null })
    t.socket().receive({ type: 'context.app', app: null })
    expect(t.connection.getSnapshot().foreground).toEqual({ app: null })
  })

  it('ignores app information without the context feature, and forgets it when the session ends', () => {
    const plain = contextReady(['clipboard', 'keyboard'])
    plain.socket().receive({ type: 'context.app', app: 'chrome' })
    expect(plain.connection.getSnapshot().foreground).toBeNull()

    const t = contextReady()
    t.socket().receive({ type: 'context.app', app: 'chrome' })
    t.socket().serverClose(1006)
    expect(t.connection.getSnapshot().foreground).toBeNull()
    vi.advanceTimersByTime(250)
    t.socket().open()
    t.socket().receive(session(['clipboard', 'context', 'keyboard']))
    expect(t.connection.getSnapshot().foreground).toBeNull() // Until the new session says what is in front.
  })

  it('sends an app action with its app, and only with the context feature', () => {
    const t = contextReady()
    const seq = t.connection.runAction({ kind: 'keys', chords: [['ctrl', 'Backquote']] }, 'vscode')
    expect(t.socket().sent).toEqual([{ v: 1, type: 'action.run', seq, action: { kind: 'keys', chords: [['ctrl', 'Backquote']] }, app: 'vscode' }])
    t.connection.runAction({ kind: 'keys', chords: [['ctrl', 'KeyC']] })
    expect(t.socket().sent.at(-1)).not.toHaveProperty('app')

    const plain = contextReady(['clipboard', 'keyboard'])
    expect(plain.connection.runAction({ kind: 'keys', chords: [['Space']] }, 'ableton')).toBeNull()
    expect(plain.connection.runAction({ kind: 'keys', chords: [['Space']] }, 'notepad' as 'vscode')).toBeNull()
    expect(plain.socket().sent).toEqual([])
  })

  it('never sends an app action while disconnected, so nothing replays after reconnecting', () => {
    const t = contextReady()
    t.socket().serverClose(1006)
    expect(t.connection.runAction({ kind: 'keys', chords: [['Space']] }, 'ableton')).toBeNull()
    vi.advanceTimersByTime(250)
    t.socket().open()
    t.socket().receive(session(['clipboard', 'context', 'keyboard']))
    expect(t.socket().types()).toEqual(['auth.request'])
  })
})

describe('keyboard (M1.2)', () => {
  /** A ready session over HTTPS whose host granted the keyboard. */
  function keyboardReady() {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's1', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: ['clipboard', 'keyboard'] })
    t.socket().sent.length = 0
    return t
  }

  it('sends nothing unless the host granted the keyboard', () => {
    const t = ready()
    expect(t.connection.keyboardEnabled).toBe(false)
    expect(t.connection.typeText('hello', 0, 1)).toBeNull()
    expect(t.connection.pressKey('Enter')).toBeNull()
    expect(t.connection.holdModifier('alt', 'down')).toBeNull()
    expect(t.connection.runAction({ kind: 'keys', chords: [['ctrl', 'KeyC']] })).toBeNull()
    expect(t.connection.keyboardOffered).toBe(false)
    expect(t.socket().sent).toEqual([])
  })

  it('sends text, keys, holds and actions in order, after pending motion', () => {
    const t = keyboardReady()
    expect(t.connection.keyboardEnabled).toBe(true)

    t.connection.move(4, 0)
    expect(t.connection.typeText('teh', 0, 7)).toEqual([2])
    expect(t.connection.typeText('the ', 3, 7)).toEqual([3])
    expect(t.connection.pressKey('ArrowLeft', ['shift'], 2)).toBe(4)
    expect(t.connection.holdModifier('alt', 'down')).toBe(5)
    expect(t.connection.runAction({ kind: 'keys', chords: [['alt', 'Tab']] })).toBe(6)

    expect(t.socket().sent).toEqual([
      { v: 1, type: 'input.pointer.move', seq: 1, dx: 4, dy: 0 },
      { v: 1, type: 'input.text', seq: 2, ctx: 7, back: 0, text: 'teh' },
      { v: 1, type: 'input.text', seq: 3, ctx: 7, back: 3, text: 'the ' },
      { v: 1, type: 'input.key', seq: 4, key: 'ArrowLeft', mods: ['shift'], repeat: 2 },
      { v: 1, type: 'input.key_hold', seq: 5, key: 'alt', state: 'down' },
      { v: 1, type: 'action.run', seq: 6, action: { kind: 'keys', chords: [['alt', 'Tab']] } },
    ])
  })

  it('splits long edits into protocol-sized messages and cleans the text', () => {
    const t = keyboardReady()

    expect(t.connection.typeText('x'.repeat(300) + '\r\n', 70, 2)).toEqual([1, 2, 3])

    expect(t.socket().sent.every((m) => m.ctx === 2)).toBe(true)
    expect(t.socket().sent.map((m) => [m.back, String(m.text).length])).toEqual([
      [64, 0],
      [6, 256],
      [0, 45],
    ])
    expect(t.socket().sent.at(-1)!.text).toBe('x'.repeat(44) + '\n')
  })

  it('refuses what the host would refuse, sending nothing', () => {
    const t = keyboardReady()
    expect(t.connection.pressKey('ctrl' as never)).toBeNull()
    expect(t.connection.pressKey('KeyA', ['cmd' as never])).toBeNull()
    expect(t.connection.pressKey('KeyA', [], 33)).toBeNull()
    expect(t.connection.holdModifier('KeyA' as never, 'down')).toBeNull()
    expect(t.connection.runAction({ kind: 'keys', chords: [['KeyC', 'ctrl']] } as never)).toBeNull()
    expect(t.connection.holdModifier('alt', 'pressed' as never)).toBeNull()
    expect(t.connection.typeText('a', 0, 0)).toBeNull() // Contexts start at 1.
    expect(t.connection.typeText('a', 0, 2 ** 31)).toBeNull()
    expect(t.connection.typeText('', 0, 1)).toEqual([]) // Nothing to do.
    expect(t.socket().sent).toEqual([])
  })

  it('never queues typing while disconnected, so nothing replays after reconnecting', () => {
    const t = keyboardReady()
    t.socket().serverClose(1006)

    expect(t.connection.typeText('typed while away', 0, 1)).toBeNull()
    expect(t.connection.pressKey('Enter')).toBeNull()
    vi.advanceTimersByTime(250)
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's2', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: ['clipboard', 'keyboard'] })

    expect(t.sockets.flatMap((s) => s.types())).not.toContain('input.text')
    expect(t.sockets.flatMap((s) => s.types())).not.toContain('input.key')
  })

  it('passes every acknowledgement and refusal to its listeners, in order', () => {
    const t = keyboardReady()
    const answers: unknown[] = []
    const stop = t.connection.onKeyboardAnswer((answer) => answers.push(answer))
    t.connection.typeText('abc', 0, 1)
    t.connection.pressKey('Enter')
    t.socket().receive({ type: 'input.ack', seq: 1 })
    t.socket().receive({ type: 'input.refused', seq: 2, error: 'context_changed' })
    stop()
    t.socket().receive({ type: 'input.ack', seq: 3 })
    expect(answers).toEqual([
      { seq: 1, error: null },
      { seq: 2, error: 'context_changed' },
    ])
  })

  it('reports a refusal from the PC and forgets it when a new session starts', () => {
    const t = keyboardReady()
    t.connection.typeText('abc', 0, 1)
    t.socket().receive({ type: 'input.refused', seq: 1, error: 'elevated_target' })
    expect(t.connection.getSnapshot().keyboardRefusal).toMatchObject({ seq: 1, error: 'elevated_target' })

    t.socket().serverClose(1006)
    vi.advanceTimersByTime(250)
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's2', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: ['keyboard'] })
    expect(t.connection.getSnapshot().keyboardRefusal).toBeNull()
  })

  it('sends only the action definition, not the catalog entry around it', () => {
    const t = keyboardReady()
    const entry = { id: 'copy', label: 'Copy', group: 'edit', kind: 'keys' as const, chords: [['ctrl', 'KeyC'] as const] }
    t.connection.runAction(entry)
    expect(t.socket().sent).toEqual([{ v: 1, type: 'action.run', seq: 1, action: { kind: 'keys', chords: [['ctrl', 'KeyC']] } }])
  })

  it('loses the keyboard with the session', () => {
    const t = keyboardReady()
    t.socket().serverClose(1006)
    expect(t.connection.keyboardEnabled).toBe(false)
  })
})

describe('Screen Preview on the session (M2.1)', () => {
  const DISPLAYS = [{ width: 1920, height: 1080, primary: true }]

  function screenReady(features = ['clipboard', 'keyboard', 'screen']) {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's1', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features })
    t.socket().sent.length = 0
    return t
  }

  it('assembles a picture from its header and binary parts on the same socket', () => {
    const t = screenReady()
    expect(t.connection.screen.isAvailable).toBe(true)
    t.connection.screen.open()
    expect(t.socket().types()).toEqual(['screen.open'])
    t.socket().receive({ type: 'screen.state', enabled: true, displays: DISPLAYS })
    const capture = t.socket().sent.find((m) => m.type === 'screen.capture')!
    expect(capture).toEqual({ v: 1, type: 'screen.capture', id: 1, display: 0, quality: 'full' })

    t.socket().receive({ type: 'screen.frame', id: 1, display: 0, width: 1920, height: 1080, format: 'jpeg', bytes: 40000, parts: 2, displays: DISPLAYS })
    t.socket().receiveBinary(32768)
    t.socket().receive(pong(1)) // Other messages may arrive between the parts.
    t.socket().receiveBinary(40000 - 32768)
    const screen = t.connection.screen.getSnapshot()
    expect(screen.loading).toBe(false)
    expect(screen.image).toMatchObject({ width: 1920, height: 1080, display: 0 })
    expect(screen.image!.url.startsWith('blob:')).toBe(true)
    t.connection.screen.close()
  })

  it('ignores binary messages and screen answers on a session without the screen feature', () => {
    const t = screenReady(['clipboard', 'keyboard'])
    expect(t.connection.screen.isAvailable).toBe(false)
    t.connection.screen.open()
    expect(t.socket().sent).toEqual([]) // Nothing to ask a PC that doesn't offer it.
    t.socket().receiveBinary(100)
    t.socket().receive({ type: 'screen.state', enabled: true, displays: DISPLAYS })
    expect(t.connection.screen.getSnapshot()).toMatchObject({ enabled: null, problem: 'disconnected', image: null })
    expect(t.status().kind).toBe('ready')
  })

  it('stops with the session and opens again on the next one, without Auto Refresh', () => {
    const t = screenReady()
    t.connection.screen.open()
    t.socket().receive({ type: 'screen.state', enabled: true, displays: DISPLAYS })
    t.connection.screen.setAuto(true)
    const old = t.socket()
    old.serverClose(1006) // Wi-Fi drops while a picture is on its way.
    expect(t.connection.screen.getSnapshot()).toMatchObject({ open: true, loading: false, auto: false, problem: 'disconnected' })

    vi.advanceTimersByTime(5000)
    expect(old.sent.filter((m) => m.type === 'screen.capture')).toHaveLength(1) // Auto Refresh asked nothing more.
    expect(t.socket()).not.toBe(old)
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's2', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: ['screen'] })
    expect(t.socket().types()).toContain('screen.open') // The new session hears it again; the PC forgot with the old one.
    t.socket().receive({ type: 'screen.state', enabled: true, displays: DISPLAYS })
    expect(t.socket().sent.filter((m) => m.type === 'screen.capture')).toHaveLength(1)
    expect(t.connection.screen.getSnapshot()).toMatchObject({ auto: false, problem: null, loading: true })
  })
})

describe('photos on the session (M2.3)', () => {
  function photosReady(features = ['clipboard', 'keyboard', 'photos']) {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's1', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features })
    t.socket().sent.length = 0
    return t
  }

  const file = (size: number) => ({
    name: 'IMG_0001.jpeg',
    size,
    type: 'image/jpeg',
    slice: (start: number, end: number) => ({ arrayBuffer: () => Promise.resolve(new Uint8Array(Math.min(end, size) - start).fill(9).buffer) }),
  })

  const settle = async () => {
    for (let i = 0; i < 5; i++) await Promise.resolve()
  }

  it('offers a photo, sends its bytes as binary messages on the same socket once accepted, and ends the send', async () => {
    const t = photosReady()
    t.socket().receive({ type: 'photo.state', enabled: true })
    expect(t.connection.photos.getSnapshot()).toMatchObject({ available: true, enabled: true })

    t.connection.photos.choose([file(40_000)])
    expect(t.socket().sent).toEqual([{ v: 1, type: 'photo.offer', id: 1, batch: 1, bytes: 40_000 }])
    expect(t.socket().binary).toEqual([])

    t.socket().receive({ type: 'photo.accept', id: 1 })
    await settle()
    expect(t.socket().binary.map((b) => b.length)).toEqual([32768, 40_000 - 32768])
    t.socket().receive({ type: 'photo.ack', id: 1, part: 0 })
    t.socket().receive({ type: 'photo.ack', id: 1, part: 1 })
    t.socket().receive({ type: 'photo.result', id: 1, ok: true, format: 'jpeg' })
    expect(t.socket().types()).toEqual(['photo.offer', 'photo.end'])
    t.socket().receive({ type: 'photo.done', batch: 1, saved: 1, shown: 'opened' })
    expect(t.connection.photos.getSnapshot().send).toMatchObject({ kind: 'done', saved: 1, shown: 'opened' })
    expect(t.status().kind).toBe('ready')
  })

  it('without the photos feature, photo messages are ignored and nothing goes out', () => {
    const t = photosReady(['clipboard', 'keyboard'])
    t.socket().receive({ type: 'photo.state', enabled: true })
    t.socket().receive({ type: 'photo.accept', id: 1 })
    expect(t.connection.photos.getSnapshot()).toMatchObject({ available: false, enabled: null })

    t.connection.photos.choose([file(1000)])
    expect(t.socket().sent).toEqual([])
    expect(t.connection.photos.getSnapshot().items[0]).toMatchObject({ status: 'failed', error: 'not_available' })
    expect(t.status().kind).toBe('ready')
  })

  it('a photo on its way when the connection drops goes again, whole, on the next session', async () => {
    const t = photosReady()
    t.connection.photos.choose([file(100_000)])
    t.socket().receive({ type: 'photo.accept', id: 1 })
    await settle()
    const old = t.socket()
    old.serverClose(1006)
    expect(t.connection.photos.getSnapshot().items[0]!.status).toBe('waiting')

    vi.advanceTimersByTime(1000)
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's2', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: ['photos'] })
    expect(t.socket()).not.toBe(old)
    expect(t.socket().sent.filter((m) => m.type === 'photo.offer')).toEqual([{ v: 1, type: 'photo.offer', id: 2, batch: 2, bytes: 100_000 }])
  })
})

describe('from the PC and notifications on the session (M2.4)', () => {
  function sessionWith(features: string[]) {
    const t = setup({ paired: true })
    t.connection.start()
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's1', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features })
    t.socket().sent.length = 0
    return t
  }

  it('binary parts after a file chunk go to what arrives from the PC, never to Screen Preview', () => {
    const t = sessionWith(['screen', 'files'])
    t.socket().receive({ type: 'file.offer', id: 4, name: 'a.pdf', kind: 'file', mime: 'application/pdf', bytes: 100 })
    expect(t.socket().sent).toEqual([{ v: 1, type: 'file.accept', id: 4, from: 0 }])
    t.socket().receive({ type: 'file.data', id: 4, offset: 0, bytes: 100, parts: 1 })
    t.socket().receiveBinary(100)

    expect(t.socket().sent[1]).toEqual({ v: 1, type: 'file.ack', id: 4, offset: 100 })
    expect(t.connection.inbox.getSnapshot().items[0]).toMatchObject({ status: 'received' })
    expect(t.connection.screen.getSnapshot().image).toBeNull()
  })

  it('nothing is taken from the PC, and no push key kept, without their features', () => {
    const t = sessionWith(['screen'])
    t.socket().receive({ type: 'file.offer', id: 4, name: 'a.pdf', kind: 'file', mime: 'application/pdf', bytes: 100 })
    t.socket().receive({ type: 'push.state', key: PUSH_KEY, subscribed: true })
    expect(t.socket().sent).toEqual([])
    expect(t.connection.inbox.getSnapshot().items).toEqual([])
    expect(t.connection.push.getSnapshot().on).toBe(false)
  })

  it('a lost connection keeps the whole chunks that arrived; the next session goes on from there', () => {
    const t = sessionWith(['files'])
    t.socket().receive({ type: 'file.offer', id: 4, name: 'clip.mov', kind: 'video', mime: 'video/quicktime', bytes: 300000 })
    t.socket().receive({ type: 'file.data', id: 4, offset: 0, bytes: 262144, parts: 8 })
    for (let i = 0; i < 8; i++) t.socket().receiveBinary(32768)
    t.socket().serverClose(1006)
    expect(t.connection.inbox.getSnapshot()).toMatchObject({ available: false, receiving: false })
    expect(t.connection.inbox.getSnapshot().items[0]).toMatchObject({ status: 'receiving', received: 262144 })

    vi.advanceTimersByTime(1000)
    t.socket().open()
    t.socket().receive({ type: 'session.ready', sessionId: 's2', hostName: 'PC', heartbeatIntervalMs: 2000, idleTimeoutMs: 7000, secure: true, features: ['files'] })
    t.socket().receive({ type: 'file.offer', id: 4, name: 'clip.mov', kind: 'video', mime: 'video/quicktime', bytes: 300000 })
    expect(t.socket().sent.at(-1)).toEqual({ v: 1, type: 'file.accept', id: 4, from: 262144 })
  })
})
