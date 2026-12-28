import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { App } from './App'
import { HostConnection } from './connection'
import { createCredentialStore } from './credentials'
import { Diagnostics } from './diagnostics'
import { deviceName, homeScreenFirst, isStandalone, takePairingToken } from './environment'
import { browserLockScreenEnvironment } from './lockScreen'
import { browserPushEnvironment } from './push'
import './styles.css'

// Take the single-use pairing token out of the URL before anything else runs.
const pairingToken = takePairingToken(window.location, window.history)

// Development only: ?lab opens the S2 keyboard lab below the touchpad (docs/s2-keyboard-lab.md),
// ?lab=layout the S2b layout test (docs/s2b-layout-test.md).
const labParam = new URLSearchParams(window.location.search).get('lab')
const lab = labParam === null ? undefined : labParam === 'layout' ? 'layout' : 'keyboard'

// The connection lives outside React so rendering (and StrictMode's double effects) can never
// open a second socket or redeem the pairing token twice.
const diagnostics = new Diagnostics()
const connection = new HostConnection({
  url: `${window.location.protocol === 'https:' ? 'wss' : 'ws'}://${window.location.host}/ws`,
  deviceName: deviceName(navigator.userAgent, navigator.maxTouchPoints, isStandalone(window)),
  credentials: createCredentialStore(),
  diagnostics,
  // M1.9: an unpaired iPhone in Safari is guided to the Home Screen app first (it keeps its own pairing and settings).
  homeScreenFirst: homeScreenFirst(window.location.protocol, navigator.userAgent, navigator.maxTouchPoints, isStandalone(window)),
  // M2.4: notifications, where this browser has them (the Home Screen app on an iPhone or iPad, over HTTPS).
  pushEnvironment: browserPushEnvironment(isStandalone(window), navigator.userAgent, navigator.maxTouchPoints),
  // M2.6: Now Playing in the phone's own player (the Lock Screen, Control Center, the Dynamic Island).
  lockScreenEnvironment: browserLockScreenEnvironment(),
})

// iOS suspends background pages and may kill their sockets at any time. Disconnect deliberately
// (releasing held buttons first) and reconnect when the page is visible again. With the Lock Screen
// controls up (M2.6) the page keeps running, and so does the session.
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'hidden') connection.pageHidden()
  else connection.pageShown()
})
window.addEventListener('pagehide', () => connection.pageClosed())
window.addEventListener('pageshow', (event) => {
  if (event.persisted) connection.pageShown()
})
window.addEventListener('online', () => connection.retryNow())

// M2.6: iOS lets a sound start without a tap once a tap has loaded it. With the controls turned on, the first one does.
for (const type of ['pointerup', 'click']) window.addEventListener(type, () => connection.lockScreen.tapped(), { capture: true, passive: true })

connection.start(pairingToken)

// The installed app opens even while the PC is off (public/sw.js keeps the page and its assets). Only
// over HTTPS: the development transport never gets a service worker.
if ('serviceWorker' in navigator && window.location.protocol === 'https:') {
  navigator.serviceWorker.register('/sw.js', { scope: '/' }).catch(() => undefined)
}

// A page the service worker served from its cache (the PC didn't answer in time) checks, once the PC
// answers, whether the PC now serves a newer app, and reloads into it, so no stale version keeps running.
if (document.querySelector('meta[name="companion-served"][content="offline"]')) {
  const running = document.querySelector('script[type="module"][src]')?.getAttribute('src')
  const unsubscribe = connection.subscribe(() => {
    if (connection.getSnapshot().status.kind !== 'ready') return
    unsubscribe()
    fetch('/', { cache: 'no-store' })
      .then((response) => (response.ok ? response.text() : null))
      .then((html) => {
        if (html && running && !html.includes(`src="${running}"`)) window.location.reload()
      })
      .catch(() => undefined)
  })
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App connection={connection} diagnostics={diagnostics} lab={lab} />
  </StrictMode>,
)
