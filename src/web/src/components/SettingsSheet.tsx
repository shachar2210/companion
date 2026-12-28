import { useState, useSyncExternalStore } from 'react'
import type { ConnectionSnapshot, HostConnection } from '../connection'
import { SOURCES, THRESHOLDS, type DiagnosticSource, type Diagnostics, type DiagnosticsSnapshot } from '../diagnostics'
import { transport } from '../environment'
import { DEFAULT_SETTINGS, SETTING_RANGES, type Settings } from '../settings'
import { setRowVisible, type WorkspacePrefs } from '../profiles'
import { phase, statusLabel, tone } from '../statusTone'
import { ConnectionHelp } from './ConnectionHelp'
import { NotificationsSection } from './NotificationsSection'

interface SettingsSheetProps {
  settings: Settings
  snapshot: ConnectionSnapshot
  diagnostics: Diagnostics
  diagnosticsSnapshot: DiagnosticsSnapshot
  connection: HostConnection
  onChange: (settings: Settings) => void
  onClose: () => void
  /** The action row's preferences (M1.5). */
  workspace: WorkspacePrefs
  onWorkspaceChange: (workspace: WorkspacePrefs) => void
  /** Opens the row's sheet (profiles and buttons). */
  onEditRow: () => void
}

export function SettingsSheet({ settings, snapshot, diagnostics, diagnosticsSnapshot, connection, onChange, onClose, workspace, onWorkspaceChange, onEditRow }: SettingsSheetProps) {
  const set = <K extends keyof Settings>(key: K, value: Settings[K]) => onChange({ ...settings, [key]: value })
  const latency = snapshot.latency

  return (
    <div className="sheet-backdrop" onClick={onClose}>
      <section className="sheet" role="dialog" aria-modal="true" aria-label="Settings" onClick={(e) => e.stopPropagation()}>
        <header className="sheet-header">
          <h2>Settings</h2>
          <button type="button" className="text-button" onClick={onClose}>
            Done
          </button>
        </header>

        <h3 className="sheet-section">Touchpad</h3>
        <Slider label="Pointer speed" value={settings.pointerSpeed} range={SETTING_RANGES.pointerSpeed} onChange={(v) => set('pointerSpeed', v)} />
        <Slider label="Acceleration" value={settings.acceleration} range={SETTING_RANGES.acceleration} onChange={(v) => set('acceleration', v)} />
        <Slider label="Scroll speed" value={settings.scrollSpeed} range={SETTING_RANGES.scrollSpeed} onChange={(v) => set('scrollSpeed', v)} />

        <label className="toggle">
          <span>Natural scrolling</span>
          <input type="checkbox" checked={settings.naturalScroll} onChange={(e) => set('naturalScroll', e.target.checked)} />
        </label>
        <Segmented
          label="Tap and drag"
          value={settings.tapDrag}
          options={[
            ['instant', 'Instant'],
            ['exact', 'Exact'],
            ['off', 'Off'],
          ]}
          note={TAP_DRAG_NOTES[settings.tapDrag]}
          onChange={(v) => set('tapDrag', v)}
        />
        <Segmented
          label="Scroll zone"
          value={settings.scrollZone}
          options={[
            ['off', 'Off'],
            ['left', 'Left'],
            ['right', 'Right'],
          ]}
          note={settings.scrollZone === 'off' ? undefined : 'Slide one finger up or down along that edge to scroll.'}
          onChange={(v) => set('scrollZone', v)}
        />
        {settings.scrollZone !== 'off' && (
          <>
            <Slider label="Zone width" unit="px" value={settings.scrollZoneWidth} range={SETTING_RANGES.scrollZoneWidth} onChange={(v) => set('scrollZoneWidth', v)} />
            <Slider label="Zone scroll speed" value={settings.scrollZoneSpeed} range={SETTING_RANGES.scrollZoneSpeed} onChange={(v) => set('scrollZoneSpeed', v)} />
          </>
        )}
        <h3 className="sheet-section">Gestures</h3>
        <ul className="gesture-list">
          <li>
            <strong>Move</strong> one finger · <strong>Tap</strong> to click · <strong>Double tap</strong> to double-click
          </li>
          {settings.tapDrag !== 'off' && (
            <li>
              <strong>Tap, then touch and move</strong> to drag
            </li>
          )}
          <li>
            <strong>Two-finger tap</strong> to right-click · <strong>Two fingers</strong> to scroll
          </li>
          <li>
            <strong>Pinch</strong> to zoom{settings.scrollZone !== 'off' && ' · Slide the edge strip to scroll'}
          </li>
          <li>
            <strong>Drag lock</strong> holds the left button until you tap the pad
          </li>
        </ul>

        <h3 className="sheet-section">Controls</h3>
        <Segmented
          label="Mouse buttons"
          value={settings.mouseButtons}
          options={[
            ['compact', 'Compact'],
            ['large', 'Large'],
            ['hidden', 'Hidden'],
          ]}
          note={MOUSE_BUTTON_NOTES[settings.mouseButtons]}
          onChange={(v) => set('mouseButtons', v)}
        />
        <label className="toggle">
          <span>
            Actions row
            <small>{location.protocol === 'https:' ? 'A few actions for the app in front on the PC, above the bottom bar.' : 'Needs the secure (HTTPS) connection.'}</small>
          </span>
          <input type="checkbox" checked={workspace.row} onChange={(e) => onWorkspaceChange(setRowVisible(workspace, e.target.checked))} />
        </label>
        <button type="button" className="text-button" onClick={onEditRow}>
          Profiles and buttons…
        </button>

        <NotificationsSection connection={connection} />

        <ConnectionSection snapshot={snapshot} connection={connection} onClose={onClose} />

        <h3 className="sheet-section">Developer</h3>
        <label className="toggle">
          <span>Show latency</span>
          <input type="checkbox" checked={settings.latencyInStatusBar} onChange={(e) => set('latencyInStatusBar', e.target.checked)} />
        </label>
        <label className="toggle">
          <span>
            Diagnostics
            <small>Find the cause of freezes. Pings 4× per second while on.</small>
          </span>
          <input type="checkbox" checked={settings.diagnostics} onChange={(e) => set('diagnostics', e.target.checked)} />
        </label>
        <p className="sheet-note">
          {latency
            ? `Latency ${latency.medianMs.toFixed(0)} / ${latency.p95Ms.toFixed(0)} ms: the median and 95th percentile ` +
              `round trip of the last ${latency.samples} pings (phone → PC → phone over Wi-Fi). Touch sampling, ` +
              'frame batching, Windows and the display add to what you feel.'
            : 'Round-trip time appears after the first ping (every 2 s while connected).'}
        </p>
        {settings.diagnostics && <DiagnosticsPanel snapshot={diagnosticsSnapshot} diagnostics={diagnostics} />}
        <LockScreenEvents connection={connection} />

        <button type="button" className="text-button" onClick={() => onChange(DEFAULT_SETTINGS)}>
          Reset to defaults
        </button>
      </section>
    </div>
  )
}

/**
 * M2.6: what the Lock Screen controls did, newest first: how the iPhone treats them can't be seen from the PC. Times and events
 * only, never what played; kept until the app closes, and shown once there is something.
 */
function LockScreenEvents({ connection }: { connection: HostConnection }) {
  const { events } = useSyncExternalStore(connection.lockScreen.subscribe, connection.lockScreen.getSnapshot)
  if (events.length === 0) return null
  return (
    <details className="event-list">
      <summary>Lock Screen controls: last events</summary>
      <ol>
        {[...events].reverse().map((event, i) => (
          <li key={events.length - i}>
            <time>{new Date(event.at).toTimeString().slice(0, 8)}</time>
            <span>{event.text}</span>
          </li>
        ))}
      </ol>
    </details>
  )
}

/**
 * Settings › Connection (M1.4): what the app is connected to and how, and the ways out of every stuck
 * state: Try again, Pair again (which keeps the current pairing until the PC approves a new one), and
 * Forget this PC. Always present, so recovery never depends on the card over the touchpad.
 */
function ConnectionSection({ snapshot, connection, onClose }: { snapshot: ConnectionSnapshot; connection: HostConnection; onClose: () => void }) {
  const [confirmForget, setConfirmForget] = useState(false)
  const current = phase(snapshot.status)
  const link = transport(location.protocol)
  const pairing = snapshot.status.kind === 'stopped' || current === 'approval' || snapshot.pairing !== null
  const act = (action: () => void) => () => {
    action()
    onClose() // The card over the touchpad shows what happens next.
  }
  return (
    <>
      <h3 className="sheet-section">Connection</h3>
      <dl className="facts">
        <div>
          <dt>Status</dt>
          <dd>
            <span className="status-dot" data-tone={tone(snapshot.status)} aria-hidden="true" /> {statusLabel(snapshot)}
          </dd>
        </div>
        {snapshot.knownHost && (
          <div>
            <dt>PC</dt>
            <dd>{snapshot.knownHost}</dd>
          </div>
        )}
        <div>
          <dt>Address</dt>
          <dd className="facts-mono">{location.host}</dd>
        </div>
        <div>
          <dt>Security</dt>
          <dd>{link.secure ? 'Encrypted (HTTPS)' : 'Unencrypted (development)'}</dd>
        </div>
      </dl>
      {!link.secure && (
        <p className="sheet-note" data-tone="warn">
          {link.description}
        </p>
      )}
      <div className="sheet-buttons">
        {(current === 'unreachable' || current === 'reconnecting') && (
          <button type="button" className="sheet-button primary" onClick={act(() => connection.retryNow())}>
            Try again
          </button>
        )}
        {snapshot.paired && current !== 'ready' && !pairing && (
          <button type="button" className="sheet-button" onClick={act(() => connection.requestPairing())}>
            Pair again
          </button>
        )}
      </div>
      {current !== 'ready' && <ConnectionHelp />}
      {snapshot.paired &&
        (confirmForget ? (
          <button type="button" className="danger-button" onClick={act(() => connection.forgetPairing())}>
            Tap again to forget {snapshot.knownHost ?? 'this PC'}
          </button>
        ) : (
          <button type="button" className="danger-button subtle" onClick={() => setConfirmForget(true)}>
            Forget this PC
          </button>
        ))}
      <p className="sheet-note">
        {snapshot.paired
          ? 'This app stays paired until you forget the PC here, or the PC removes it (X in its Companion window).'
          : 'Not paired yet: use the QR code or the 8-digit code in the Companion window on your PC.'}
      </p>
    </>
  )
}

const MOUSE_BUTTON_NOTES: Record<Settings['mouseButtons'], string> = {
  compact: 'Left, Drag lock and Right in the bottom row, next to Keyboard, Transfer and Actions.',
  large: 'A full-width row of large buttons above the bottom row; panels take its place while open.',
  hidden: 'No mouse buttons: tap to click, two-finger tap to right-click, tap and drag to drag.',
}

const TAP_DRAG_NOTES: Record<Settings['tapDrag'], string> = {
  instant: 'Taps click instantly. Tap, then touch and move to drag (the item is clicked first).',
  exact: 'Drags start exactly where you tap, without a click. Taps click after ~0.2 s.',
  off: 'Taps click instantly. Drag with Drag lock or the Left button.',
}

function Segmented<T extends string>({ label, value, options, note, onChange }: {
  label: string
  value: T
  options: [T, string][]
  note?: string
  onChange: (value: T) => void
}) {
  return (
    <div className="segmented-row">
      <span>{label}</span>
      <div className="segmented" role="radiogroup" aria-label={label}>
        {options.map(([option, text]) => (
          <button key={option} type="button" role="radio" aria-checked={option === value} onClick={() => onChange(option)}>
            {text}
          </button>
        ))}
      </div>
      {note && <small>{note}</small>}
    </div>
  )
}

const SOURCE_LABELS: Record<DiagnosticSource, string> = {
  'phone-to-pc': 'Network delay, phone → PC',
  'pc-to-phone': 'Network delay, PC → phone',
  'no-traffic': 'PC received nothing',
  'phone-browser': 'Phone page busy',
  'pc-host': 'PC host stalled',
  'windows-input': 'Windows input slow',
  'send-backlog': 'Phone send backlog',
}

function DiagnosticsPanel({ snapshot, diagnostics }: { snapshot: DiagnosticsSnapshot; diagnostics: Diagnostics }) {
  const rtt = snapshot.networkRtt
  return (
    <section className="diagnostics" aria-label="Diagnostics">
      <h3>Diagnostics</h3>
      <p className="sheet-note">
        {rtt
          ? `Network round trip (host time excluded): median ${ms(rtt.medianMs)}, p95 ${ms(rtt.p95Ms)}, max ${ms(rtt.maxMs)} over ${snapshot.samples} pings.`
          : 'Collecting pings…'}{' '}
        Delays over {THRESHOLDS.networkMs} ms (host: {THRESHOLDS.hostStallMs} ms, Windows input: {THRESHOLDS.windowsInputMs} ms) are recorded below.
      </p>
      <table>
        <tbody>
          {SOURCES.map((source) => (
            <tr key={source} data-active={snapshot.counts[source] > 0}>
              <td>{SOURCE_LABELS[source]}</td>
              <td>{snapshot.counts[source]}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {snapshot.recent.length > 0 && (
        <ol className="diagnostic-events">
          {snapshot.recent.map((event) => (
            <li key={`${event.at}-${event.source}`}>
              <time>{new Date(event.at).toLocaleTimeString()}</time> {SOURCE_LABELS[event.source]} <b>{ms(event.ms)}</b>
            </li>
          ))}
        </ol>
      )}
      <button type="button" className="text-button" onClick={() => diagnostics.reset()}>
        Reset diagnostics
      </button>
    </section>
  )
}

function ms(value: number): string {
  return value >= 1000 ? `${(value / 1000).toFixed(1)} s` : `${Math.round(value)} ms`
}

interface SliderProps {
  label: string
  value: number
  range: { min: number; max: number; step: number }
  /** Shown after a whole-number value; without it the value is a factor with one decimal. */
  unit?: string
  onChange: (value: number) => void
}

function Slider({ label, value, range, unit, onChange }: SliderProps) {
  return (
    <label className="slider">
      <span>
        {label} <output>{unit ? `${Math.round(value)} ${unit}` : value.toFixed(1)}</output>
      </span>
      <input
        type="range"
        min={range.min}
        max={range.max}
        step={range.step}
        value={value}
        onChange={(e) => onChange(Number(e.target.value))}
      />
    </label>
  )
}
