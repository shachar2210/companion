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
  // What the notification centre shows: a newer notice with the same tag only alerts when the older one was closed first.
  const showing: { tag: string; closed: boolean; close: () => void }[] = []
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
        const entry = { tag: String(notice.tag), closed: false, close: () => (entry.closed = true) }
        showing.push(entry)
        return Promise.resolve()
      },
      getNotifications: (filter: { tag: string }) => {
        if (!options.listNotifications) return Promise.reject(new TypeError('not supported'))
        return Promise.resolve(showing.filter((n) => !n.closed && n.tag === filter.tag))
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
  return { fire, shown, showing, options, opened, focused, windows }
}

const data = (value: unknown) => ({ json: () => (typeof value === 'string' ? JSON.parse(value) : value) })

describe('the service worker shows what the PC says', () => {
  it('shows the PC\'s plain words, tagged so a newer one replaces it', async () => {
    const sw = load()
    await sw.fire('push', { data: data({ title: 'From DESKTOP-1', body: '2 photos are waiting. Tap to receive them.', tag: 'companion-waiting' }) })
    expect(sw.shown).toEqual([{ title: 'From DESKTOP-1', options: { body: '2 photos are waiting. Tap to receive them.', tag: 'companion-waiting', icon: '/icon-192.png', data: { url: '/' } } }])
  })

  it('always shows something, even for a push it can\'t read', async () => {
    const sw = load()
    await sw.fire('push', { data: data('{not json') })
    await sw.fire('push', { data: null })
    await sw.fire('push', { data: data({ title: 'x'.repeat(500), body: 42, tag: '<script>' }) })
    expect(sw.shown).toHaveLength(3)
    for (const notice of sw.shown) {
      expect(notice.title.length).toBeLessThanOrEqual(120)
      expect(notice.options.tag).toBe('companion-waiting')
      expect(String(notice.options.body)).toContain('waiting')
    }
  })

  it('a newer notice closes the older one with its tag first, so it alerts again; other tags stay', async () => {
    const sw = load()
    await sw.fire('push', { data: data({ title: 'Companion', body: 'Notifications work.', tag: 'companion-test' }) })
    await sw.fire('push', { data: data({ title: 'From PC', body: 'A photo is waiting. Tap to receive it.', tag: 'companion-waiting' }) })
    await sw.fire('push', { data: data({ title: 'From PC', body: '2 photos are waiting. Tap to receive them.', tag: 'companion-waiting' }) })
    expect(sw.shown).toHaveLength(3)
    expect(sw.showing.map((n) => [n.tag, n.closed])).toEqual([
      ['companion-test', false],
      ['companion-waiting', true],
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
