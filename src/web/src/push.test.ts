import { describe, expect, it } from 'vitest'
import type { ClientMessage } from './protocol'
import { PushClient, fromBase64Url, toBase64Url, type BrowserSubscription, type PushEnvironment, type PushPermission, type PushSupport } from './push'
import { pushWords } from './fileWords'

const KEY = 'BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8'
const OTHER_KEY = 'BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4'
const SUBSCRIPTION: BrowserSubscription = { endpoint: 'https://web.push.apple.com/QGuQ', p256dh: OTHER_KEY, auth: 'BTBZMqHH6r4Tts7J_aSIgg', serverKey: KEY }

function setup({ support = 'supported' as PushSupport, permission = 'default' as PushPermission, current = null as BrowserSubscription | null } = {}) {
  const sent: ClientMessage[] = []
  let clock = 0
  const calls: string[] = []
  const state = { permission, current }
  const env: PushEnvironment = {
    support: () => support,
    permission: () => state.permission,
    current: () => Promise.resolve(state.current),
    subscribe: (key) => {
      calls.push(`subscribe ${key}`)
      state.permission = 'granted'
      state.current = { ...SUBSCRIPTION, serverKey: key }
      return Promise.resolve(state.current)
    },
    unsubscribe: () => {
      calls.push('unsubscribe')
      state.current = null
      return Promise.resolve()
    },
    clearWaiting: () => calls.push('clearWaiting'),
    now: () => clock,
  }
  const client = new PushClient({ send: (message) => sent.push(message) }, env)
  return {
    client,
    sent,
    calls,
    state,
    advance: (ms: number) => (clock += ms),
    snapshot: () => client.getSnapshot(),
    settle: async () => {
      for (let i = 0; i < 5; i++) await Promise.resolve()
    },
  }
}

describe('notifications', () => {
  it('turn on from a tap with the PC\'s key, and the PC confirms it keeps the subscription', async () => {
    const t = setup()
    t.client.sessionStarted(['notifications'])
    t.client.handle({ type: 'push.state', key: KEY, subscribed: false })
    await t.settle()
    expect(t.sent).toEqual([]) // Nothing to hand over yet.

    const turningOn = t.client.turnOn()
    expect(t.calls).toEqual([`subscribe ${KEY}`]) // Asked at once, within the tap.
    expect(t.snapshot().busy).toBe(true)
    await turningOn
    expect(t.sent).toEqual([{ type: 'push.subscribe', endpoint: SUBSCRIPTION.endpoint, p256dh: SUBSCRIPTION.p256dh, auth: SUBSCRIPTION.auth }])

    t.client.handle({ type: 'push.state', key: KEY, subscribed: true })
    expect(t.snapshot()).toMatchObject({ on: true, busy: false, error: null, permission: 'granted' })
    expect(pushWords(t.snapshot())[0]).toContain('On:')
  })

  it('hands this browser\'s subscription over again when the PC lost it, but lets go of one made for another key', async () => {
    const t = setup({ permission: 'granted', current: SUBSCRIPTION })
    t.client.sessionStarted(['notifications'])
    t.client.handle({ type: 'push.state', key: KEY, subscribed: false })
    await t.settle()
    expect(t.sent).toEqual([{ type: 'push.subscribe', endpoint: SUBSCRIPTION.endpoint, p256dh: SUBSCRIPTION.p256dh, auth: SUBSCRIPTION.auth }])

    const other = setup({ permission: 'granted', current: { ...SUBSCRIPTION, serverKey: OTHER_KEY } })
    other.client.sessionStarted(['notifications'])
    other.client.handle({ type: 'push.state', key: KEY, subscribed: false })
    await other.settle()
    expect(other.sent).toEqual([])
    expect(other.calls).toEqual(['unsubscribe'])
  })

  it('turn off: this browser lets go and the PC forgets', async () => {
    const t = setup({ permission: 'granted', current: SUBSCRIPTION })
    t.client.sessionStarted(['notifications'])
    t.client.handle({ type: 'push.state', key: KEY, subscribed: true })

    await t.client.turnOff()

    expect(t.calls).toEqual(['unsubscribe'])
    expect(t.sent).toEqual([{ type: 'push.unsubscribe' }])
    t.client.handle({ type: 'push.state', key: KEY, subscribed: false })
    await t.settle()
    expect(t.sent).toEqual([{ type: 'push.unsubscribe' }]) // Nothing handed over again.
    expect(t.snapshot().on).toBe(false)
  })

  it('a test goes at most every 30 seconds, and only while on', () => {
    const t = setup({ permission: 'granted' })
    t.client.sessionStarted(['notifications'])
    t.client.test()
    expect(t.sent).toEqual([])
    t.client.handle({ type: 'push.state', key: KEY, subscribed: true })
    t.client.test()
    t.client.test()
    expect(t.sent).toEqual([{ type: 'push.test' }])
    expect(t.client.canTest).toBe(false)
    t.advance(30_000)
    t.client.test()
    expect(t.sent).toEqual([{ type: 'push.test' }, { type: 'push.test' }])
  })

  it('a refusal says why: blocked in iOS Settings, or a push service the PC doesn\'t send to', async () => {
    const t = setup()
    t.client.sessionStarted(['notifications'])
    t.client.handle({ type: 'push.state', key: KEY, subscribed: false, error: 'unsupported_service' })
    expect(pushWords(t.snapshot())[0]).toContain('push service')

    const blocked = setup({ permission: 'denied' })
    blocked.client.sessionStarted(['notifications'])
    expect(pushWords(blocked.snapshot())[0]).toContain('Settings › Notifications')
  })

  it('Safari on an iPhone points to the Home Screen app; a PC without notifications says so', () => {
    expect(pushWords(setup({ support: 'needs_home_screen' }).snapshot())[0]).toContain('Home Screen app')
    const t = setup()
    t.client.sessionStarted([])
    expect(pushWords(t.snapshot())[0]).toContain('Update Companion on the PC')
  })

  it('once Companion is connected and takes files, the notification that something waited goes', () => {
    const t = setup()
    t.client.sessionStarted(['notifications'])
    expect(t.calls).toEqual([]) // Without files nothing comes from the PC: a waiting notice stays.
    t.client.sessionStarted(['files', 'notifications'])
    expect(t.calls).toEqual(['clearWaiting'])
  })

  it('keeps the notice that something waits while Companion is in the background, also when it connects there (M2.6)', () => {
    const t = setup()
    t.client.pageHidden(true)
    t.client.sessionStarted(['files', 'notifications'])
    expect(t.calls).toEqual([])
    t.client.pageHidden(false)
    t.client.pageHidden(false)
    expect(t.calls).toEqual(['clearWaiting'])

    const away = setup()
    away.client.sessionStarted(['files'])
    away.calls.length = 0
    away.client.pageHidden(true)
    away.client.sessionEnded()
    away.client.pageHidden(false)
    expect(away.calls).toEqual([]) // Not connected: nothing arrives yet.
  })

  it('base64url round-trips the PC\'s key', () => {
    const bytes = fromBase64Url(KEY)
    expect(bytes.length).toBe(65)
    expect(bytes[0]).toBe(4)
    expect(toBase64Url(bytes)).toBe(KEY)
  })
})
