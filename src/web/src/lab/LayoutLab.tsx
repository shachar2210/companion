import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import { tone } from '../statusTone'
import { LayoutStore, typingLayout, visibleAreaSource, watchPadGestures, type FrameScheduler } from '../viewport'
import {
  LAYOUT_QUESTIONS,
  LAYOUT_STEPS,
  NO_LAYOUT_OBSERVATIONS,
  STRIP_KEYS,
  TYPING_HINTS,
  analyzeLayout,
  buildLayoutRecording,
  layoutFindings,
  type LayoutObservations,
} from './layoutAnalysis'
import { LabRecorder } from './recorder'
import { describe as describeEvent, type FieldState, type LabEvent, type LabFieldConfig } from './recording'
import { deviceInfo, saveStatus } from './save'

/**
 * What the recorder needs: the zero-width sentinel of the approved capture. The field itself sets
 * neither autocorrect nor spellcheck (the iPhone's own keyboard settings apply) and turns
 * auto-capitalization off (docs/s2-results.md).
 */
const FIELD: LabFieldConfig = { element: 'textarea', autocorrect: true, autocapitalize: false, spellcheck: true, sentinel: 'zwsp', blockUndo: false }

const FRAMES: FrameScheduler = {
  request: (callback) => requestAnimationFrame(callback),
  cancel: (id) => cancelAnimationFrame(id),
}

interface Finished {
  startedAt: Date
  durationMs: number
  final: FieldState
  log: { events: LabEvent[]; dropped: number }
  lines: string[]
}

interface Live {
  lines: string[]
  count: number
  dropped: number
}

const IDLE: Live = { lines: [], count: 0, dropped: 0 }

const isPadTouch = (event: Event) => event.target instanceof Element && event.target.closest('.touchpad') !== null

function clearTyping(root: HTMLElement): void {
  delete root.dataset.typing
  delete root.dataset.pad
  delete root.dataset.strip
  root.style.removeProperty('--vv-top')
  root.style.removeProperty('--vv-height')
}

/**
 * The S2b layout test (development only, page URL with ?lab=layout; docs/s2b-layout-test.md). While
 * the text field has the focus, the whole app is pinned to the visible area above the iPhone keyboard:
 * the live touchpad takes whatever height the text field and the test keys leave. The touchpad works
 * as usual; the field and the keys send nothing to the PC. The field stays the same element in both
 * layouts (only CSS changes), so switching layout never takes its focus. A recording leaves the
 * phone only on Save on PC, like the S2 lab's.
 */
export default function LayoutLab({ connection }: { connection: HostConnection }) {
  const snapshot = useSyncExternalStore(connection.subscribe, connection.getSnapshot)
  const transfers = useSyncExternalStore(connection.transfers.subscribe, connection.transfers.getSnapshot)
  const store = useMemo(() => new LayoutStore(visibleAreaSource(window), FRAMES), [])
  const layout = useSyncExternalStore(store.subscribe, store.getSnapshot)
  const [recording, setRecording] = useState(false)
  const [finished, setFinished] = useState<Finished | null>(null)
  const [observations, setObservations] = useState<LayoutObservations>(NO_LAYOUT_OBSERVATIONS)
  const [live, setLive] = useState<Live>(IDLE)
  const field = useRef<HTMLTextAreaElement | null>(null)
  const recorder = useRef<LabRecorder | null>(null)
  const frame = useRef<number | null>(null)
  const stopTap = useRef(false)

  // Follows the visible area; holds the layout while a finger is on the touchpad.
  useEffect(() => {
    store.start()
    let touching = false
    let release: ReturnType<typeof setTimeout> | null = null
    const detach = watchPadGestures(
      document,
      isPadTouch,
      (active) => {
        touching = active
        if (active) store.hold(true)
        // Released only once the last pointerup has reached every listener (the recorder's too), so
        // no layout change can land inside the touch's own events; a new touch meanwhile keeps the hold.
        else
          release ??= setTimeout(() => {
            release = null
            if (!touching) store.hold(false)
          }, 0)
      },
      window,
    )
    return () => {
      detach()
      if (release !== null) clearTimeout(release)
      store.stop()
    }
  }, [store])

  // Applies the layout to the page before it paints, then records what the touchpad really got.
  useLayoutEffect(() => {
    const root = document.documentElement
    if (!layout.typing) {
      clearTyping(root)
      recorder.current?.note({ type: 'layout', mode: 'normal' })
      return
    }
    const applied = typingLayout(layout.area)
    root.dataset.typing = 'true'
    root.dataset.pad = applied.pad > 0 ? 'shown' : 'hidden'
    root.dataset.strip = applied.strip ? 'shown' : 'hidden'
    root.style.setProperty('--vv-top', `${applied.top}px`)
    root.style.setProperty('--vv-height', `${applied.height}px`)
    const pad = Math.round(document.querySelector('.touchpad')?.getBoundingClientRect().height ?? 0)
    recorder.current?.note({ type: 'layout', mode: 'typing', top: applied.top, height: applied.height, pad, strip: applied.strip })
  }, [layout])

  useEffect(
    () => () => {
      clearTyping(document.documentElement)
      recorder.current?.stop()
      if (frame.current !== null) cancelAnimationFrame(frame.current)
    },
    [],
  )

  // The live log re-renders at most once per frame.
  const refresh = useCallback(() => {
    if (frame.current !== null) return
    frame.current = requestAnimationFrame(() => {
      frame.current = null
      const log = recorder.current?.log
      if (log) setLive({ lines: log.events.slice(-4).map(describeEvent), count: log.events.length, dropped: log.dropped })
    })
  }, [])

  const start = () => {
    const element = field.current
    if (!element || recording) return
    const next = new LabRecorder(element, FIELD, refresh)
    recorder.current = next
    setLive(IDLE)
    setFinished(null)
    setObservations(NO_LAYOUT_OBSERVATIONS)
    connection.transfers.dismissOutgoing()
    next.start()
    next.note({ type: 'layout', mode: 'normal' })
    setRecording(true)
  }

  const stop = () => {
    const current = recorder.current
    if (!current) return
    const final = current.stop()
    recorder.current = null
    const log = { events: current.log.events, dropped: current.log.dropped }
    setFinished({ startedAt: current.startedAt, durationMs: current.log.elapsed(), final, log, lines: layoutFindings(analyzeLayout(log.events)) })
    setRecording(false)
    field.current?.blur()
  }

  const save = () => {
    if (!finished) return
    const saved = buildLayoutRecording(finished.log, {
      recordedAt: finished.startedAt,
      durationMs: finished.durationMs,
      device: deviceInfo(),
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

  return (
    <section className="layout-lab" aria-label="Layout test">
      <header className="lab-header">
        <h2>Layout test</h2>
        <span className="lab-badge">S2b · dev only</span>
      </header>

      {/* Open until Start; closed while testing and after Stop, so the field, then the questions, are in view. */}
      <details className="layout-steps" open={!recording && finished === null}>
        <summary>Steps</summary>
        <ol>
          {LAYOUT_STEPS.map((step) => (
            <li key={step}>{step}</li>
          ))}
        </ol>
      </details>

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

      {/* While typing, the steps in a few words over the touchpad; touches go through to the pad. */}
      {recording && (
        <ol className="layout-hint" aria-hidden="true">
          {TYPING_HINTS.map((hint) => (
            <li key={hint}>{hint}</li>
          ))}
        </ol>
      )}

      <div className="compose-row">
        <span className="status-dot" data-tone={tone(snapshot.status)} aria-hidden="true" />
        <textarea
          ref={field}
          className="compose-field"
          rows={1}
          disabled={!recording}
          autoCapitalize="off"
          autoComplete="off"
          enterKeyHint="enter"
          dir="auto"
          placeholder={recording ? 'Type here (stays on the phone)' : 'Tap Start first'}
          aria-label="Text field (test only: nothing is typed on the PC)"
          onFocus={() => store.setTyping(true)}
          onBlur={() => store.setTyping(false)}
        />
        {/* Keys act on touch-down and cancel it, so they never take the field's focus (S2 scenario 16). */}
        <button
          type="button"
          className="compose-close"
          aria-label="Close the keyboard"
          tabIndex={-1}
          disabled={!recording}
          onPointerDown={(e) => {
            e.preventDefault()
            recorder.current?.strip('close')
            field.current?.blur()
          }}
          onMouseDown={(e) => e.preventDefault()}
        >
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
            <path d="M6 9l6 6 6-6" fill="none" stroke="currentColor" strokeWidth="2.4" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
        </button>
      </div>

      <div className="key-strip" aria-label="Test keys (they send nothing)">
        {STRIP_KEYS.map((key) => (
          <button
            key={key.name}
            type="button"
            className="strip-key"
            tabIndex={-1}
            disabled={!recording}
            onPointerDown={(e) => {
              e.preventDefault()
              recorder.current?.strip(key.name)
            }}
            onMouseDown={(e) => e.preventDefault()}
          >
            {key.label}
          </button>
        ))}
      </div>

      <div className="lab-controls">
        <button
          type="button"
          className="transfer-button"
          disabled={!recording}
          onClick={() => {
            recorder.current?.strip('open')
            field.current?.focus()
          }}
        >
          ⌨ Open keyboard
        </button>
      </div>

      {recording && (
        <pre className="lab-log" aria-label="Latest events">
          {live.lines.join('\n')}
        </pre>
      )}

      {finished && !recording && (
        <div className="lab-result">
          {LAYOUT_QUESTIONS.map((question) => (
            <label key={question.key} className="lab-check">
              <input type="checkbox" checked={observations[question.key]} onChange={(e) => setObservations({ ...observations, [question.key]: e.target.checked })} />
              {question.label}
            </label>
          ))}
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
          </div>
          {status && (
            <p className="transfer-status" data-tone={status.tone} role="status">
              {status.text}
            </p>
          )}
          {!transfers.available && (
            <p className="transfer-hint">Saving needs the secure HTTPS connection to your PC, and a host started with --keyboard-lab.</p>
          )}
          <h3>What the test recorded</h3>
          <ul className="lab-findings">
            {finished.lines.map((line) => (
              <li key={line}>{line}</li>
            ))}
          </ul>
        </div>
      )}

      <p className="transfer-note">
        The touchpad works as usual. The text field and the keys send nothing to the PC. Only this text field is recorded, with when the touchpad is touched (never
        where) and the layout applied, while Start is on. Paste is blocked. The recording stays in this page&apos;s memory until you tap Save on PC or Discard.
      </p>
    </section>
  )
}
