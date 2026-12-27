import { describe, expect, it } from 'vitest'
import swSource from '../public/sw.js?raw'

/**
 * M2.4: the service worker's notifications, run in a sandbox with a stand-in `self`: every push shows a notification
 * (Safari revokes the permission otherwise), with the PC's words only when they are plain text, and a tap opens Companion
 * or brings it to the front, never another address.
 */
function load() {
  const listeners = new Map<string, (event: unknown) => void>()
  const shown: { title: string; options: Record<string, unknown> }[] = []
  // What the notification centre shows, and the order things happened in (a notice shows before any is closed).
  const showing: { tag: string; closed: boolean; close: () => void }[] = []
  const log: string[] = []
  const options = { listNotifications: true }
  const opened: string[] = []
  const focused: string[] = []
  const windows: { url: string; focus: () => void }[] = []
  const self = {
    addEventListener: (type: string, listener: (event: unknown) => void) => listeners.set(type, listener),
    location: { origin: 'https://companion.example' },
    registration: {
      showNotification: (title: string, notice: Record<string, unknown>) => {
        shown.push({ title, options: notice })
        log.push(`show ${String(notice.tag)}`)
        const entry = {
          tag: String(notice.tag),
          closed: false,
          close: () => {
            entry.closed = true
            log.push(`close ${entry.tag}`)
          },
        }
        showing.push(entry)
        return Promise.resolve()
      },
      getNotifications: (filter?: { tag?: string }) => {
        if (!options.listNotifications) return Promise.reject(new TypeError('not supported'))
        return Promise.resolve(showing.filter((n) => !n.closed && (filter?.tag === undefined || n.tag === filter.tag)))
      },
    },
    clients: {
      matchAll: () => Promise.resolve(windows),
      openWindow: (url: string) => {
        opened.push(url)
        return Promise.resolve()
      },
      claim: () => Promise.resolve(),
    },
    skipWaiting: () => Promise.resolve(),
  }
  // The worker's own script, with a stand-in for what a browser gives it.
  const run = new Function('self', 'URL', 'caches', 'fetch', 'setTimeout', 'clearTimeout', 'Response', swSource) as (...args: unknown[]) => void
  run(self, URL, {}, () => Promise.reject(new Error('offline')), setTimeout, clearTimeout, Response)
  const fire = async (type: string, event: Record<string, unknown>) => {
    let pending: Promise<unknown> = Promise.resolve()
    listeners.get(type)!({ ...event, waitUntil: (promise: Promise<unknown>) => (pending = promise) })
    await pending
  }
  return { fire, shown, showing, log, options, opened, focused, windows }
}

const data = (value: unknown) => ({ json: () => (typeof value === 'string' ? JSON.parse(value) : value) })

describe('the service worker shows what the PC says', () => {
  // alpha.8: what the PC sends, a Declarative Web Push message.
  const declarative = (title: string, body: string, tag: string) => ({ web_push: 8030, notification: { title, body, navigate: 'https://companion.example/', tag } })

  it('leaves a declarative message to the browser, which shows it itself (iOS 18.4 and later)', async () => {
    // The owner's iPhone, 2026-12-27: the PC's notices that something waited never showed, though Apple took them.
    const sw = load()
    const message = declarative('From DESKTOP-1', 'A photo is waiting. Tap to receive it.', 'companion-waiting-7')
    await sw.fire('push', { data: data(message), notification: { title: 'From DESKTOP-1' } })
    expect(sw.shown).toEqual([])
    expect(sw.log).toEqual([])
  })

  it('shows the PC\'s plain words where the browser doesn\'t read declarative messages, and the earlier kind too', async () => {
    const sw = load()
    await sw.fire('push', { data: data(declarative('From DESKTOP-1', '2 photos are waiting. Tap to receive them.', 'companion-waiting-12')) })
    await sw.fire('push', { data: data({ title: 'From DESKTOP-1', body: 'A video is waiting. Tap to receive it.', tag: 'companion-waiting' }) })
    expect(sw.shown).toEqual([
      { title: 'From DESKTOP-1', options: { body: '2 photos are waiting. Tap to receive them.', tag: 'companion-waiting-12', icon: '/icon-192.png', data: { url: '/' } } },
      { title: 'From DESKTOP-1', options: { body: 'A video is waiting. Tap to receive it.', tag: 'companion-waiting', icon: '/icon-192.png', data: { url: '/' } } },
    ])
  })

  it('always shows something, even for a push it can\'t read', async () => {
    const sw = load()
    await sw.fire('push', { data: data('{not json') })
    await sw.fire('push', { data: null })
    await sw.fire('push', { data: data({ title: 'x'.repeat(500), body: 42, tag: '<script>' }) })
    await sw.fire('push', { data: data({ web_push: 8030, notification: 'not an object' }) })
    expect(sw.shown).toHaveLength(4)
    for (const notice of sw.shown) {
      expect(notice.title.length).toBeLessThanOrEqual(120)
      expect(notice.options.tag).toBe('companion-waiting')
      expect(String(notice.options.body)).toContain('waiting')
    }
  })

  it('shows a newer notice first, then lets go of the older ones of its kind; other kinds stay', async () => {
    const sw = load()
    await sw.fire('push', { data: data(declarative('Companion', 'Notifications work.', 'companion-test-1')) })
    await sw.fire('push', { data: data(declarative('From PC', 'A photo is waiting. Tap to receive it.', 'companion-waiting-3')) })
    await sw.fire('push', { data: data(declarative('From PC', '2 photos are waiting. Tap to receive them.', 'companion-waiting-4')) })
    expect(sw.showing.map((n) => [n.tag, n.closed])).toEqual([
      ['companion-test-1', false],
      ['companion-waiting-3', true],
      ['companion-waiting-4', false],
    ])
    // Never closed before the new one shows.
    expect(sw.log).toEqual(['show companion-test-1', 'show companion-waiting-3', 'show companion-waiting-4', 'close companion-waiting-3'])
  })

  it('never lets an older notice close a newer one (two pushes close together, or out of order)', async () => {
    // Seen in Chrome by the browser check: the older push's tidying closed the newer notice, and neither was left.
    const sw = load()
    await sw.fire('push', { data: data(declarative('From PC', '2 photos are waiting. Tap to receive them.', 'companion-waiting-9')) })
    await sw.fire('push', { data: data(declarative('From PC', 'A photo is waiting. Tap to receive it.', 'companion-waiting-8')) })
    await sw.fire('push', { data: data({ title: 'From PC', body: 'A photo is waiting. Tap to receive it.', tag: 'companion-waiting' }) })
    expect(sw.showing.map((n) => [n.tag, n.closed])).toEqual([
      ['companion-waiting-9', false],
      ['companion-waiting-8', false],
      ['companion-waiting', false],
    ])
  })

  it('still shows the notice where the browser can\'t list its notifications', async () => {
    const sw = load()
    sw.options.listNotifications = false
    await sw.fire('push', { data: data({ title: 'From PC', body: 'A photo is waiting. Tap to receive it.', tag: 'companion-waiting' }) })
    expect(sw.shown).toHaveLength(1)
  })

  it('a tap brings Companion to the front, or opens it, and never another site', async () => {
    const sw = load()
    const close = () => {}
    sw.windows.push({ url: 'https://elsewhere.example/', focus: () => sw.focused.push('elsewhere') })
    await sw.fire('notificationclick', { notification: { close } })
    expect(sw.opened).toEqual(['/'])
    expect(sw.focused).toEqual([])

    sw.windows.push({ url: 'https://companion.example/', focus: () => sw.focused.push('companion') })
    await sw.fire('notificationclick', { notification: { close } })
    expect(sw.focused).toEqual(['companion'])
    expect(sw.opened).toEqual(['/'])
  })
})
