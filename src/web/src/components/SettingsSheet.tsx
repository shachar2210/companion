import { useState } from 'react'
import type { ConnectionSnapshot, HostConnection } from '../connection'
import { DEFAULT_SETTINGS, SETTING_RANGES, type Settings } from '../settings'

interface SettingsSheetProps {
  settings: Settings
  snapshot: ConnectionSnapshot
  connection: HostConnection
  onChange: (settings: Settings) => void
  onClose: () => void
}

export function SettingsSheet({ settings, snapshot, connection, onChange, onClose }: SettingsSheetProps) {
  const [confirmForget, setConfirmForget] = useState(false)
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

        <Slider label="Pointer speed" value={settings.pointerSpeed} range={SETTING_RANGES.pointerSpeed} onChange={(v) => set('pointerSpeed', v)} />
        <Slider label="Acceleration" value={settings.acceleration} range={SETTING_RANGES.acceleration} onChange={(v) => set('acceleration', v)} />
        <Slider label="Scroll speed" value={settings.scrollSpeed} range={SETTING_RANGES.scrollSpeed} onChange={(v) => set('scrollSpeed', v)} />

        <label className="toggle">
          <span>Natural scrolling</span>
          <input type="checkbox" checked={settings.naturalScroll} onChange={(e) => set('naturalScroll', e.target.checked)} />
        </label>
        <label className="toggle">
          <span>Show latency</span>
          <input type="checkbox" checked={settings.showLatency} onChange={(e) => set('showLatency', e.target.checked)} />
        </label>

        <button type="button" className="text-button" onClick={() => onChange(DEFAULT_SETTINGS)}>
          Reset to defaults
        </button>

        <p className="sheet-note">
          {latency
            ? `Round trip to the PC: median ${latency.medianMs.toFixed(0)} ms, 95th percentile ${latency.p95Ms.toFixed(0)} ms (${latency.samples} pings). End-to-end input latency is higher.`
            : 'Round-trip time appears after the first ping (every 2 s while connected).'}
        </p>
        <p className="sheet-note">
          Development build: traffic is unencrypted HTTP on your local network. Use only on a network you trust.
        </p>

        {snapshot.paired &&
          (confirmForget ? (
            <button
              type="button"
              className="danger-button"
              onClick={() => {
                connection.forgetPairing()
                onClose()
              }}
            >
              Tap again to forget this PC
            </button>
          ) : (
            <button type="button" className="danger-button subtle" onClick={() => setConfirmForget(true)}>
              Forget this PC
            </button>
          ))}
      </section>
    </div>
  )
}

interface SliderProps {
  label: string
  value: number
  range: { min: number; max: number; step: number }
  onChange: (value: number) => void
}

function Slider({ label, value, range, onChange }: SliderProps) {
  return (
    <label className="slider">
      <span>
        {label} <output>{value.toFixed(1)}</output>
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
