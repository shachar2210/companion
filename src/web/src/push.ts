// Notifications (M2.4): Web Push to the Home Screen app, so the phone hears when the PC is waiting to send it something
// while Companion is closed. Pure logic, no React: whether this browser can have them, turning them on (from a tap, as iOS
// requires), giving the PC this device's subscription, turning them off, and a test. The subscription goes only to the PC
// over the session's own socket; notifications go through the browser's push service, encrypted for this device alone.
// See docs/send-to-iphone.md and the `notifications` section of the protocol fixtures.

import { PUSH_TEST_INTERVAL_MS, type ClientMessage, type HostMessage } from './protocol'

/**
 * Whether this browser can get notifications: 'supported', 'needs_home_screen' (an iPhone or iPad in Safari: only the
 * Home Screen app gets them), or 'unsupported'.
 */
export type PushSupport = 'supported' | 'needs_home_screen' | 'unsupported'

export type PushPermission = 'default' | 'granted' | 'denied'

/** This browser's subscription, as the PC needs it. */
export interface BrowserSubscription {
  endpoint: string
  p256dh: string
  auth: string
  /** The PC key it was made for (base64url), when the browser says. */
  serverKey: string | null
}

export interface PushSnapshot {
  support: PushSupport
  /** A session is ready and the PC sends notifications (the notifications feature). */
  available: boolean
  connected: boolean
  permission: PushPermission
  /** The PC holds this device's subscription. */
  on: boolean
  /** Turning on or off is under way. */
  busy: boolean
  /** Why the last attempt didn't work: 'denied', 'unsupported_service', 'failed', 'not_ready'. */
  error: string | null
  /** When a test was asked for (Date.now()), for the words; null when none. */
  testAt: number | null
}

export interface PushPort {
  send(message: ClientMessage): void
}

export interface PushEnvironment {
  support(): PushSupport
  permission(): PushPermission
  /** This browser's current subscription, or null. */
  current(): Promise<BrowserSubscription | null>
  /**
   * Subscribes with the PC's key. Called straight from the owner's tap: iOS asks for permission here, and only during the
   * tap (so nothing is awaited before it).
   */
  subscribe(key: string): Promise<BrowserSubscription>
  unsubscribe(): Promise<void>
  /** Closes the notifications that said something was waiting (Companion is open now, and receives it). */
  clearWaiting?(): void
  now(): number
}

type PushHostMessage = Extract<HostMessage, { type: 'push.state' }>

/**
 * Notifications for this device. The PC sends its push key after session.ready; turning them on subscribes this browser
 * with that key and hands the subscription to the PC, which keeps it for this device only. Every session hands it over
 * again (the PC may have forgotten it), unless it was made for another key: then it is let go, and the owner turns
 * notifications on again.
 */
export class PushClient {
  private readonly port: PushPort
  private readonly env: PushEnvironment
  private readonly listeners = new Set<() => void>()
  private snapshot: PushSnapshot
  private key: string | null = null
  private session = 0
  /** M2.6: Companion is in the background, maybe still connected. */
  private hidden = false
  /** This session receives what waits on the PC. */
  private receives = false

  constructor(port: PushPort, env: PushEnvironment) {
    this.port = port
    this.env = env
    this.snapshot = { support: env.support(), available: false, connected: false, permission: env.permission(), on: false, busy: false, error: null, testAt: null }
  }

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener)
    return () => this.listeners.delete(listener)
  }

  getSnapshot = (): PushSnapshot => this.snapshot

  sessionStarted(features: readonly string[]): void {
    this.session += 1
    this.update({ available: features.includes('notifications'), connected: true, permission: this.env.permission() })
    this.receives = features.includes('files')
    this.clearWaiting()
  }

  /** M2.6: Companion went to the background, or is in front again. */
  pageHidden(hidden: boolean): void {
    if (hidden === this.hidden) return
    this.hidden = hidden
    this.clearWaiting()
  }

  /** What waited on the PC arrives now: a notification that said so has done its job. Not in the background: there it still waits. */
  private clearWaiting(): void {
    if (this.receives && !this.hidden) this.env.clearWaiting?.()
  }

  sessionEnded(): void {
    this.receives = false
    this.key = null
    this.update({ available: false, connected: false, busy: false })
  }

  handle(message: PushHostMessage): void {
    this.key = message.key
    this.update({ on: message.subscribed, busy: false, error: message.error ?? (message.subscribed ? null : this.snapshot.error) })
    if (!message.subscribed && message.error === undefined) void this.resync(message.key, this.session)
  }

  /**
   * Turns notifications on. Call it straight from the owner's tap: the browser is asked to subscribe before anything else
   * is awaited, so iOS can ask for permission.
   */
  turnOn(): Promise<void> {
    const key = this.key
    if (!key || !this.snapshot.available || this.snapshot.support !== 'supported') return Promise.resolve()
    this.update({ busy: true, error: null })
    let subscribing: Promise<BrowserSubscription>
    try {
      subscribing = this.env.subscribe(key)
    } catch {
      subscribing = Promise.reject(new Error('failed'))
    }
    return subscribing.then(
      (subscription) => {
        this.update({ permission: this.env.permission() })
        this.give(subscription)
      },
      (error: unknown) => {
        const permission = this.env.permission()
        const name = error instanceof Error ? error.name : ''
        this.update({ busy: false, permission, error: permission === 'denied' || name === 'NotAllowedError' ? 'denied' : name === 'InvalidStateError' ? 'not_ready' : 'failed' })
      },
    )
  }

  /** Turns notifications off: this browser lets go of the subscription, and the PC forgets it. */
  async turnOff(): Promise<void> {
    this.update({ busy: true, error: null })
    try {
      await this.env.unsubscribe()
    } catch {
      // The PC forgets it anyway: nothing more is sent to it.
    }
    if (this.snapshot.connected) this.port.send({ type: 'push.unsubscribe' })
    this.update({ busy: false, on: false })
  }

  /** Asks the PC for a test notification (it comes after a few seconds; at most every 30 seconds). */
  test(): void {
    const at = this.snapshot.testAt
    if (!this.snapshot.on || !this.snapshot.connected || (at !== null && this.env.now() - at < PUSH_TEST_INTERVAL_MS)) return
    this.port.send({ type: 'push.test' })
    this.update({ testAt: this.env.now() })
  }

  /** Whether a test can be asked for now. */
  get canTest(): boolean {
    const at = this.snapshot.testAt
    return this.snapshot.on && this.snapshot.connected && (at === null || this.env.now() - at >= PUSH_TEST_INTERVAL_MS)
  }

  dispose(): void {
    this.listeners.clear()
  }

  /** The PC doesn't hold this device's subscription: hands over the one this browser has (made for this PC's key). */
  private async resync(key: string, session: number): Promise<void> {
    if (this.snapshot.support !== 'supported' || this.env.permission() !== 'granted') return
    let current: BrowserSubscription | null
    try {
      current = await this.env.current()
    } catch {
      return
    }
    if (!current || session !== this.session || !this.snapshot.connected) return
    if (current.serverKey !== null && current.serverKey !== key) {
      // Made for another key (this PC made a new one): no notification could reach it. Let it go; the owner turns them on again.
      await this.env.unsubscribe().catch(() => undefined)
      return
    }
    this.give(current)
  }

  private give(subscription: BrowserSubscription): void {
    if (!this.snapshot.connected) {
      this.update({ busy: false })
      return
    }
    this.port.send({ type: 'push.subscribe', endpoint: subscription.endpoint, p256dh: subscription.p256dh, auth: subscription.auth })
  }

  private update(partial: Partial<PushSnapshot>): void {
    this.snapshot = { ...this.snapshot, ...partial }
    for (const listener of this.listeners) listener()
  }
}

/** The kind of the PC's notifications that something waits: `companion-waiting`, or `companion-waiting-<n>` since alpha.8. */
const WAITING_TAG = 'companion-waiting'
const isWaiting = (tag: string) => tag === WAITING_TAG || tag.startsWith(`${WAITING_TAG}-`)

/** The browser's own push support: the service worker's PushManager, prepared ahead so a tap subscribes at once. */
export function browserPushEnvironment(standalone: boolean, userAgent: string, maxTouchPoints: number): PushEnvironment {
  const ios = /iPhone|iPad|iPod/.test(userAgent) || (/Macintosh/.test(userAgent) && maxTouchPoints > 1)
  const capable = typeof window !== 'undefined' && 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window && window.isSecureContext
  let registration: ServiceWorkerRegistration | null = null
  if (capable) {
    navigator.serviceWorker.ready.then((ready) => (registration = ready)).catch(() => undefined)
  }
  const toSubscription = (subscription: PushSubscription): BrowserSubscription => {
    const json = subscription.toJSON()
    const serverKey = subscription.options?.applicationServerKey
    return {
      endpoint: subscription.endpoint,
      p256dh: json.keys?.p256dh ?? '',
      auth: json.keys?.auth ?? '',
      serverKey: serverKey ? toBase64Url(new Uint8Array(serverKey)) : null,
    }
  }
  return {
    support: () => (capable ? 'supported' : ios && !standalone ? 'needs_home_screen' : 'unsupported'),
    permission: () => (capable ? (Notification.permission as PushPermission) : 'default'),
    current: async () => {
      const ready = registration ?? (await navigator.serviceWorker.getRegistration())
      const subscription = await ready?.pushManager.getSubscription()
      return subscription ? toSubscription(subscription) : null
    },
    subscribe: (key) => {
      if (!registration) return Promise.reject(Object.assign(new Error('not ready'), { name: 'InvalidStateError' }))
      return registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: fromBase64Url(key) }).then(toSubscription)
    },
    unsubscribe: async () => {
      const ready = registration ?? (await navigator.serviceWorker.getRegistration())
      const subscription = await ready?.pushManager.getSubscription()
      await subscription?.unsubscribe()
    },
    clearWaiting: () => {
      if (!capable) return
      void (async () => {
        const ready = registration ?? (await navigator.serviceWorker.getRegistration())
        for (const notification of (await ready?.getNotifications()) ?? []) if (isWaiting(notification.tag)) notification.close()
      })().catch(() => undefined)
    },
    now: () => Date.now(),
  }
}

export function fromBase64Url(text: string): Uint8Array<ArrayBuffer> {
  const base64 = text.replace(/-/g, '+').replace(/_/g, '/') + '='.repeat((4 - (text.length % 4)) % 4)
  const binary = atob(base64)
  const bytes = new Uint8Array(binary.length)
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes
}

export function toBase64Url(bytes: Uint8Array): string {
  let binary = ''
  for (const byte of bytes) binary += String.fromCharCode(byte)
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}
