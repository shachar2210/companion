import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { App } from './App'
import { HostConnection } from './connection'
import { createCredentialStore } from './credentials'
import { Diagnostics } from './diagnostics'
import { deviceName, isStandalone, takePairingToken } from './environment'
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
})

// iOS suspends background pages and may kill their sockets at any time. Disconnect deliberately
// (releasing held buttons first) and reconnect when the page is visible again.
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'hidden') connection.suspend()
  else connection.resume()
})
window.addEventListener('pagehide', () => connection.suspend())
window.addEventListener('pageshow', (event) => {
  if (event.persisted) connection.resume()
})
window.addEventListener('online', () => connection.retryNow())

connection.start(pairingToken)

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App connection={connection} diagnostics={diagnostics} lab={lab} />
  </StrictMode>,
)
