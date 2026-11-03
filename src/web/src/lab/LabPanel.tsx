import { useCallback, useEffect, useRef, useState, useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import type { TransferSnapshot } from '../transfer'
import { analyze, findings } from './analysis'
import { LabRecorder, type LabField } from './recorder'
import {
  buildRecording,
  describe,
  type FieldState,
  type LabEvent,
  type LabFieldConfig,
  type LabObservations,
  type LabRecording,
  type Sentinel,
} from './recording'
import { SCENARIOS, scenarioField, type LabScenario } from './scenarios'

/** A finished recording, kept in memory until it is saved, discarded or replaced. */
interface Finished {
  scenario: LabScenario
  field: LabFieldConfig
  startedAt: Date
  durationMs: number
  final: FieldState
  log: { events: LabEvent[]; dropped: number }
  lines: string[]
}

/** What the live log shows while recording, copied from the recorder once per frame. */
interface Live {
  lines: string[]
  count: number
  dropped: number
}

const IDLE: Live = { lines: [], count: 0, dropped: 0 }

const NO_OBSERVATIONS: LabObservations = {
  keyboardClosed: false,
  unexpectedText: false,
}

/**
 * The S2 keyboard lab (development only, page URL with ?lab): guided scenarios with dummy phrases,
 * a test field whose events are recorded while Start is on, and Save on PC. It takes the mouse
 * buttons' place below the touchpad, so the pad stays usable for the touchpad scenario. Nothing is
 * typed on the PC and nothing is stored on the phone; a recording leaves the phone only on Save.
 */
export default function LabPanel({ connection }: { connection: HostConnection }) {
  const transfers = useSyncExternalStore(connection.transfers.subscribe, connection.transfers.getSnapshot)
  const [index, setIndex] = useState(0)
  const scenario = SCENARIOS[index]!
  const [config, setConfig] = useState<LabFieldConfig>(() => scenarioField(SCENARIOS[0]!))
  const [recording, setRecording] = useState(false)
  const [finished, setFinished] = useState<Finished | null>(null)
  const [observations, setObservations] = useState<LabObservations>(NO_OBSERVATIONS)
  const [live, setLive] = useState<Live>(IDLE)
  const field = useRef<LabField | null>(null)
  const recorder = useRef<LabRecorder | null>(null)
  const frame = useRef<number | null>(null)
  const stopTap = useRef(false)
  const setField = useCallback((element: LabField | null) => {
    field.current = element
  }, [])

  // The live log re-renders at most once per frame, whatever the event rate.
  const refresh = useCallback(() => {
    if (frame.current !== null) return
    frame.current = requestAnimationFrame(() => {
      frame.current = null
      const log = recorder.current?.log
      if (log) setLive({ lines: log.events.slice(-6).map(describe), count: log.events.length, dropped: log.dropped })
    })
  }, [])

  // Test buttons act on pointerdown and cancel it, as a key strip would, so a tap does not move the focus.
  const test = useCallback((name: string) => {
    recorder.current?.strip(name)
    if (name === 'reset') recorder.current?.reset()
  }, [])

  useEffect(
    () => () => {
      recorder.current?.stop()
      if (frame.current !== null) cancelAnimationFrame(frame.current)
    },
    [],
  )

  const pick = (next: number) => {
    if (recording) return
    const target = SCENARIOS[next]
    if (!target) return
    setIndex(next)
    setConfig(scenarioField(target))
  }

  const start = () => {
    const element = field.current
    if (!element || recording) return
    const next = new LabRecorder(element, config, refresh)
    recorder.current = next
    setLive(IDLE)
    setFinished(null)
    setObservations(NO_OBSERVATIONS)
    connection.transfers.dismissOutgoing()
    next.start()
    setRecording(true)
  }

  // Runs on the Stop button's pointerdown, before the tap can move the focus, so the recording
  // never ends with a blur the scenario didn't cause.
  const stop = () => {
    const current = recorder.current
    if (!current) return
    const final = current.stop()
    recorder.current = null
    const log = { events: current.log.events, dropped: current.log.dropped }
    const lines = findings(analyze({ events: log.events, final, field: config }))
    setFinished({
      scenario,
      field: config,
      startedAt: current.startedAt,
      durationMs: current.log.elapsed(),
      final,
      log,
      lines,
    })
    setRecording(false)
    field.current?.blur()
  }

  const save = () => {
    if (!finished) return
    const saved: LabRecording = buildRecording(finished.log, {
      scenario: finished.scenario.id,
      recordedAt: finished.startedAt,
      durationMs: finished.durationMs,
      device: deviceInfo(),
      field: finished.field,
      observations,
      final: finished.final,
    })
    connection.transfers.send(JSON.stringify(saved), 'lab')
  }

  const discard = () => {
    setFinished(null)
    connection.transfers.dismissOutgoing()
  }

  const status = saveStatus(transfers)
  const saved = status?.tone === 'ok'
  const count = recording ? live.count : (finished?.log.events.length ?? 0)
  const dropped = recording ? live.dropped : (finished?.log.dropped ?? 0)

  const testButton = (name: string, label: string) => (
    <button
      type="button"
      className="lab-key"
      tabIndex={-1}
      disabled={!recording}
      onPointerDown={(e) => {
        e.preventDefault()
        test(name)
      }}
      onMouseDown={(e) => e.preventDefault()}
    >
      {label}
    </button>
  )

  const fieldProps = {
    ref: setField,
    className: 'lab-field',
    autoCorrect: config.autocorrect ? 'on' : 'off',
    autoCapitalize: config.autocapitalize ? 'sentences' : 'off',
    spellCheck: config.spellcheck,
    autoComplete: 'off',
    enterKeyHint: 'enter' as const,
    dir: 'auto',
    readOnly: !recording,
    placeholder: recording ? 'Type here' : 'Tap Start first',
    'aria-label': 'Lab test field',
  }

  return (
    <section className="lab-panel" aria-label="Keyboard lab">
      <header className="lab-header">
        <h2>Keyboard lab</h2>
        <span className="lab-badge">S2 · dev only</span>
        <select aria-label="Scenario" value={index} disabled={recording} onChange={(e) => pick(Number(e.target.value))}>
          {SCENARIOS.map((s, i) => (
            <option key={s.id} value={i}>
              {i + 1}. {s.title}
              {s.optional ? ' (optional)' : ''}
            </option>
          ))}
        </select>
      </header>

      <div className="lab-scenario">
        <p className="lab-question">{scenario.question}</p>
        <ol className="lab-steps">
          {scenario.steps.map((step) => (
            <li key={step}>{step}</li>
          ))}
        </ol>
      </div>

      {config.element === 'textarea' ? <textarea key="textarea" rows={2} {...fieldProps} /> : <input key="input" type="text" {...fieldProps} />}

      <div className="lab-strip" aria-label="Test buttons (they send nothing)">
        {testButton('escape', 'Esc')}
        {testButton('shift', 'Shift')}
        {testButton('arrow', '←')}
        {testButton('reset', 'Reset field')}
      </div>

      <div className="lab-controls">
        {/* One element for both states: a tap that stops on pointerdown must not start again on its click. */}
        <button
          type="button"
          className="transfer-button primary"
          onPointerDown={(e) => {
            stopTap.current = false
            if (!recording) return
            e.preventDefault()
            stopTap.current = true
            stop()
          }}
          onClick={() => {
            if (stopTap.current) {
              stopTap.current = false
              return
            }
            if (recording) stop()
            else start()
          }}
        >
          {recording ? 'Stop' : 'Start'}
        </button>
        <span className="transfer-meta">
          {recording ? 'Recording · ' : ''}
          {count} events{dropped > 0 ? ` (${dropped} not kept)` : ''}
        </span>
      </div>

      {recording && (
        <pre className="lab-log" aria-label="Latest events">
          {live.lines.join('\n')}
        </pre>
      )}

      {finished && !recording && (
        <div className="lab-result">
          <label className="lab-check">
            <input
              type="checkbox"
              checked={observations.keyboardClosed}
              onChange={(e) =>
                setObservations({
                  ...observations,
                  keyboardClosed: e.target.checked,
                })
              }
            />
            The keyboard closed when I didn't expect it
          </label>
          <label className="lab-check">
            <input
              type="checkbox"
              checked={observations.unexpectedText}
              onChange={(e) =>
                setObservations({
                  ...observations,
                  unexpectedText: e.target.checked,
                })
              }
            />
            The field showed text I didn't type
          </label>
          <div className="transfer-actions">
            <button
              type="button"
              className="transfer-button primary"
              disabled={!transfers.available || transfers.outgoing.kind === 'sending' || transfers.outgoing.kind === 'delivering' || saved}
              onClick={save}
            >
              Save on PC
            </button>
            <button type="button" className="transfer-button subtle" onClick={discard}>
              Discard
            </button>
            {saved && index + 1 < SCENARIOS.length && (
              <button type="button" className="transfer-button" onClick={() => pick(index + 1)}>
                Next scenario
              </button>
            )}
          </div>
          {status && (
            <p className="transfer-status" data-tone={status.tone} role="status">
              {status.text}
            </p>
          )}
          {!transfers.available && (
            <p className="transfer-hint">Saving needs the secure HTTPS connection to your PC, and a host started with --keyboard-lab.</p>
          )}
          <h3>{finished.scenario.title}: what Safari delivered</h3>
          <ul className="lab-findings">
            {finished.lines.map((line) => (
              <li key={line}>{line}</li>
            ))}
          </ul>
        </div>
      )}

      <details className="lab-config">
        <summary>Field settings (set by the scenario)</summary>
        <Settings config={config} disabled={recording} onChange={setConfig} />
      </details>

      <p className="transfer-note">
        Only this test field is recorded, while Start is on, and only the phrases above should be typed in it. Paste is blocked. The recording stays in this
        page's memory until you tap Save on PC (it goes to your PC over the secure connection) or Discard. Nothing is typed on the PC.
      </p>
    </section>
  )
}

function Settings({ config, disabled, onChange }: { config: LabFieldConfig; disabled: boolean; onChange: (config: LabFieldConfig) => void }) {
  const toggle = (name: 'autocorrect' | 'autocapitalize' | 'spellcheck' | 'blockUndo', label: string) => (
    <label className="lab-check">
      <input type="checkbox" checked={config[name]} disabled={disabled} onChange={(e) => onChange({ ...config, [name]: e.target.checked })} />
      {label}
    </label>
  )
  return (
    <div className="lab-settings">
      <label className="lab-check">
        Field
        <select
          value={config.element}
          disabled={disabled}
          onChange={(e) =>
            onChange({
              ...config,
              element: e.target.value === 'input' ? 'input' : 'textarea',
            })
          }
        >
          <option value="textarea">Multi-line</option>
          <option value="input">Single line</option>
        </select>
      </label>
      <label className="lab-check">
        Keep in the field
        <select value={config.sentinel} disabled={disabled} onChange={(e) => onChange({ ...config, sentinel: e.target.value as Sentinel })}>
          <option value="none">Nothing</option>
          <option value="zwsp">An invisible character</option>
          <option value="space">A space</option>
        </select>
      </label>
      {toggle('autocorrect', 'Autocorrect')}
      {toggle('autocapitalize', 'Auto-capitalization')}
      {toggle('spellcheck', 'Spell check')}
      {toggle('blockUndo', 'Cancel undo gestures')}
    </div>
  )
}

function deviceInfo(): LabRecording['device'] {
  const legacy = navigator as Navigator & { standalone?: boolean }
  return {
    userAgent: navigator.userAgent,
    width: window.screen.width,
    height: window.screen.height,
    dpr: window.devicePixelRatio,
    standalone: window.matchMedia('(display-mode: standalone)').matches || legacy.standalone === true,
    secure: window.location.protocol === 'https:',
  }
}

const SAVE_ERRORS: Record<string, string> = {
  not_available: 'The PC is not accepting lab recordings: it needs the HTTPS connection and a host started with --keyboard-lab.',
  invalid: 'The PC did not recognize the recording.',
  write_failed: 'The PC could not write the file.',
  too_large: 'The recording is too large to save.',
  disconnected: 'The connection dropped; tap Save on PC again once connected.',
  timeout: 'The PC did not answer in time; tap Save on PC again.',
  busy: 'Another transfer is in progress; try again in a moment.',
  cancelled: 'Cancelled.',
}

/** The outcome of the last Save on PC, or null when there is nothing to show. */
function saveStatus(transfers: TransferSnapshot): { tone: 'ok' | 'bad' | 'busy'; text: string } | null {
  const outgoing = transfers.outgoing
  if (outgoing.kind === 'idle' || outgoing.deliver !== 'lab') return null
  switch (outgoing.kind) {
    case 'sending':
    case 'delivering':
      return { tone: 'busy', text: 'Saving on the PC…' }
    case 'done':
      return { tone: 'ok', text: 'Saved on the PC.' }
    case 'failed':
      return {
        tone: 'bad',
        text: SAVE_ERRORS[outgoing.error] ?? `Not saved (${outgoing.error}).`,
      }
  }
}
