// Companion's service worker (M1.3): only so the installed Home Screen app opens when the PC is off or
// unreachable, and then says so, instead of showing Safari's "can't connect" page.
//
// Deliberately small:
// - It keeps only the app's own static files: the page, its content-hashed /assets/, the icons and the
//   manifest. It never sees or keeps pairing secrets (the #pair= fragment never reaches a server or a
//   cache), credentials, clipboard text or typing: those travel only over the WebSocket, which service
//   workers don't intercept.
// - The page is fetched from the PC first, every time (never a stale version while the PC is
//   reachable). The cached copy is used only when the PC doesn't answer within NAVIGATION_TIMEOUT_MS,
//   and it is marked, so the app reloads once when the PC is back.
// - Assets are content-hashed: a cached one is always right. Assets the newest page no longer uses
//   are dropped.
// - M2.4: notifications. A push the PC sent (through the browser's push service, encrypted for this device)
//   always shows a notification (Safari revokes the permission otherwise); its text says what waits, never a
//   file name. A tap on it opens Companion, which then connects and receives what waits.

const CACHE = 'companion-shell-v1'
const SHELL = ['/', '/manifest.webmanifest', '/icon.svg', '/icon-192.png', '/icon-512.png', '/apple-touch-icon.png']
const NAVIGATION_TIMEOUT_MS = 4000

self.addEventListener('install', (event) => {
  event.waitUntil(
    (async () => {
      const cache = await caches.open(CACHE)
      await cache.addAll(SHELL)
      await cacheAssetsOf(cache, await cache.match('/'))
      await self.skipWaiting()
    })(),
  )
})

self.addEventListener('activate', (event) => {
  event.waitUntil(
    (async () => {
      for (const name of await caches.keys()) if (name !== CACHE) await caches.delete(name)
      await self.clients.claim()
    })(),
  )
})

self.addEventListener('fetch', (event) => {
  const request = event.request
  if (request.method !== 'GET') return
  const url = new URL(request.url)
  if (url.origin !== self.location.origin) return
  if (request.mode === 'navigate') {
    event.respondWith(page(request, event))
  } else if (url.pathname.startsWith('/assets/')) {
    event.respondWith(asset(request))
  } else if (SHELL.includes(url.pathname) && url.search === '') {
    event.respondWith(networkFirst(request))
  }
  // Anything else (there is nothing else today) goes to the network untouched.
})

/**
 * The page: from the PC when it answers in time, otherwise the cached copy, marked. A fresh page is
 * returned at once; caching it and its assets runs afterwards, so it never delays the first paint.
 */
async function page(request, event) {
  const cache = await caches.open(CACHE)
  try {
    const response = await withTimeout(fetch(request), NAVIGATION_TIMEOUT_MS)
    if (response.ok && new URL(request.url).pathname === '/') {
      const copy = response.clone()
      event.waitUntil(
        (async () => {
          await cache.put('/', copy.clone())
          await cacheAssetsOf(cache, copy, { prune: true })
        })(),
      )
    }
    return response
  } catch {
    const cached = await cache.match('/')
    if (!cached) return Response.error()
    const html = (await cached.text()).replace('<head>', '<head><meta name="companion-served" content="offline">')
    return new Response(html, { headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' } })
  }
}

/** Content-hashed: the cached copy is right if there is one. */
async function asset(request) {
  const cache = await caches.open(CACHE)
  const cached = await cache.match(request)
  if (cached) return cached
  const response = await fetch(request)
  if (response.ok) await cache.put(request, response.clone())
  return response
}

async function networkFirst(request) {
  const cache = await caches.open(CACHE)
  try {
    const response = await withTimeout(fetch(request), NAVIGATION_TIMEOUT_MS)
    if (response.ok) await cache.put(request, response.clone())
    return response
  } catch {
    return (await cache.match(request)) ?? Response.error()
  }
}

/** Caches the /assets/ files a page references; with prune, drops cached assets it no longer uses. */
async function cacheAssetsOf(cache, response, { prune = false } = {}) {
  if (!response) return
  const html = await response.text()
  const used = new Set([...html.matchAll(/(?:src|href)="(\/assets\/[^"]+)"/g)].map((match) => match[1]))
  await Promise.all([...used].map(async (path) => (await cache.match(path)) ?? cache.add(path).catch(() => undefined)))
  if (!prune) return
  for (const request of await cache.keys()) {
    const path = new URL(request.url).pathname
    if (path.startsWith('/assets/') && !used.has(path)) await cache.delete(request)
  }
}

/** The notification a push asks for: its own words when they are plain text, else Companion's. */
function noticeOf(data) {
  const fallback = { title: 'Companion', body: 'Something from your PC is waiting. Tap to receive it.', tag: 'companion-waiting' }
  let parsed = null
  try {
    parsed = data ? data.json() : null
  } catch {
    parsed = null
  }
  const text = (value, max) => (typeof value === 'string' && value.length > 0 && value.length <= max ? value : null)
  if (!parsed || typeof parsed !== 'object') return fallback
  return {
    title: text(parsed.title, 120) ?? fallback.title,
    body: text(parsed.body, 300) ?? fallback.body,
    tag: typeof parsed.tag === 'string' && /^[A-Za-z0-9_-]{1,40}$/.test(parsed.tag) ? parsed.tag : fallback.tag,
  }
}

self.addEventListener('push', (event) => {
  const notice = noticeOf(event.data)
  event.waitUntil(
    (async () => {
      // A newer notice takes the place of an older one with its tag, and alerts again: the older one is closed first (a
      // notification that replaces one still showing arrives silently).
      try {
        for (const older of await withTimeout(self.registration.getNotifications({ tag: notice.tag }), 1000)) older.close()
      } catch {
        // No list of notifications here (or it took too long): the new one replaces the old as the browser does.
      }
      // Always a notification: a push that shows nothing makes Safari take the permission back.
      await self.registration.showNotification(notice.title, { body: notice.body, tag: notice.tag, icon: '/icon-192.png', data: { url: '/' } })
    })(),
  )
})

self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  event.waitUntil(
    (async () => {
      // An open Companion comes to the front; otherwise it opens. Only this app's own page, never another address.
      const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
      for (const client of windows) {
        if (new URL(client.url).origin === self.location.origin && 'focus' in client) return client.focus()
      }
      return self.clients.openWindow('/')
    })(),
  )
})

function withTimeout(promise, ms) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('timeout')), ms)
    promise.then(
      (value) => {
        clearTimeout(timer)
        resolve(value)
      },
      (error) => {
        clearTimeout(timer)
        reject(error)
      },
    )
  })
}
