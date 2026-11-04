// S2b layout test (development only, ?lab=layout; docs/s2b-layout-test.md): the steps, what a
// recording contains, and what it says. Observation only: it reports whether the compact layout
// kept the keyboard open, without deciding the final keyboard UI.

import { BLUR_ATTRIBUTION_MS, analyze } from './analysis'
import { LAB_KIND, LAB_VERSION, clip, type FieldState, type LabEvent, type LabRecording } from './recording'

export const LAYOUT_SCENARIO = 'layout'

/** The test keys under the compose line. They send nothing; the final strip will send these keys. */
export const STRIP_KEYS: readonly { name: string; label: string }[] = [
  { name: 'escape', label: 'Esc' },
  { name: 'tab', label: 'Tab' },
  { name: 'ctrl', label: 'Ctrl' },
  { name: 'alt', label: 'Alt' },
  { name: 'shift', label: '⇧' },
  { name: 'win', label: '⊞' },
  { name: 'left', label: '←' },
  { name: 'up', label: '↑' },
  { name: 'down', label: '↓' },
  { name: 'right', label: '→' },
]

/** The whole test, shown while the keyboard is closed. */
export const LAYOUT_STEPS: readonly string[] = [
  'Tap Start, then tap the text field: the keyboard opens and the touchpad stays above it.',
  'Type: hello pad',
  'Move one finger on the touchpad: the PC pointer moves.',
  'Tap the touchpad once: a click on the PC.',
  'Scroll with two fingers on the touchpad.',
  'Pinch out, then in, on the touchpad (zoom on the PC).',
  'Type: after pad',
  'Tap every key under the field, Esc to → (they send nothing).',
  'Switch to the emoji keyboard and back: the touchpad resizes.',
  'Tap the close button (⌄) right of the field: the keyboard closes and the full touchpad returns.',
  'Tap ⌨ Open keyboard. If the keyboard doesn’t open, tap the field.',
  'Optional: rotate to landscape and back.',
  'Tap the close button (⌄) again, then Stop. Answer the questions, then Save on PC.',
]

/** The same steps in a few words, over the touchpad while the keyboard is open. */
export const TYPING_HINTS: readonly string[] = [
  'Type: hello pad',
  'Move one finger',
  'Tap once (click)',
  'Two-finger scroll',
  'Pinch out and in',
  'Type: after pad',
  'Tap every key below',
  'Emoji keyboard and back',
  'Close: button at right',
]

/** What the owner noticed, answered after Stop (yes/no only, no free text). */
export interface LayoutObservations {
  padClosedKeyboard: boolean
  padComfortable: boolean
  screenJumped: boolean
  controlsComfortable: boolean
  openButtonWorked: boolean
}

export const NO_LAYOUT_OBSERVATIONS: LayoutObservations = {
  padClosedKeyboard: false,
  padComfortable: false,
  screenJumped: false,
  controlsComfortable: false,
  openButtonWorked: false,
}

export const LAYOUT_QUESTIONS: readonly { key: keyof LayoutObservations; label: string }[] = [
  { key: 'padClosedKeyboard', label: 'Touching the touchpad closed the keyboard' },
  { key: 'padComfortable', label: 'The touchpad was comfortable to use while typing' },
  { key: 'screenJumped', label: 'The screen jumped or flickered (keyboard opening, typing or closing)' },
  { key: 'controlsComfortable', label: 'The text field and the keys were comfortable to tap' },
  { key: 'openButtonWorked', label: '⌨ Open keyboard opened the keyboard' },
]

export interface LayoutAnalysis {
  /** Touches on the pad that started while the compose line had the focus. */
  padTouches: number
  twoFingerTouches: number
  /** Of those, how many the field lost the focus right after (the keyboard closed). */
  padBlurs: number
  /** Taps on the test keys while typing, and how many the field lost the focus right after. */
  keyTaps: number
  keyBlurs: number
  /** Keys never tapped while typing, by label. */
  untestedKeys: string[]
  /** ⌨ Open keyboard: whether the field got the focus right after, or null when it wasn't tapped. */
  openButton: 'opened' | 'failed' | null
  keyboardOpens: number
  keyboardCloses: number
  /** Touchpad heights applied while typing, in order of first appearance; 0 means hidden. */
  padHeights: number[]
  /** Layout changes recorded while a finger was on the pad (the rule says none). */
  changesDuringTouch: number
  /** Visible heights reported by Safari. */
  viewportHeights: number[]
}

export function analyzeLayout(events: readonly LabEvent[]): LayoutAnalysis {
  const result: LayoutAnalysis = {
    padTouches: 0,
    twoFingerTouches: 0,
    padBlurs: 0,
    keyTaps: 0,
    keyBlurs: 0,
    untestedKeys: [],
    openButton: null,
    keyboardOpens: 0,
    keyboardCloses: 0,
    padHeights: [],
    changesDuringTouch: 0,
    viewportHeights: [],
  }
  let focused = false
  let fingers = 0
  let touchWhileTyping = false
  let touchCountedTwo = false
  let lastPad = -Infinity
  let lastKey = -Infinity
  let lastClose = -Infinity
  let openAt = -Infinity
  const tapped = new Set<string>()

  for (const event of events) {
    switch (event.type) {
      case 'focus':
        if (!focused) result.keyboardOpens += 1
        focused = true
        if (event.t - openAt <= BLUR_ATTRIBUTION_MS) result.openButton = 'opened'
        break
      case 'blur': {
        if (focused) result.keyboardCloses += 1
        focused = false
        const sincePad = event.t - lastPad
        const sinceKey = event.t - lastKey
        const sinceClose = event.t - lastClose
        // A blur right after ⌄ is the one asked for, whatever came before it.
        if (sinceClose <= BLUR_ATTRIBUTION_MS && sinceClose <= sincePad && sinceClose <= sinceKey) break
        if (sincePad <= BLUR_ATTRIBUTION_MS && sincePad <= sinceKey) result.padBlurs += 1
        else if (sinceKey <= BLUR_ATTRIBUTION_MS) result.keyBlurs += 1
        break
      }
      case 'pad': {
        const pointers = typeof event.pointers === 'number' ? event.pointers : event.phase === 'down' ? fingers + 1 : Math.max(0, fingers - 1)
        if (event.phase === 'down' && fingers === 0) {
          touchWhileTyping = focused
          touchCountedTwo = false
          if (focused) result.padTouches += 1
        }
        if (touchWhileTyping && pointers >= 2 && !touchCountedTwo) {
          touchCountedTwo = true
          result.twoFingerTouches += 1
        }
        fingers = pointers
        if (touchWhileTyping) lastPad = event.t
        break
      }
      case 'strip': {
        const name = String(event.name)
        if (name === 'open') {
          openAt = event.t
          if (result.openButton === null) result.openButton = 'failed'
        } else if (name === 'close') {
          // ⌄ blurs the field on purpose; the other keys must not.
          lastClose = event.t
        } else if (focused) {
          result.keyTaps += 1
          tapped.add(name)
          lastKey = event.t
        }
        break
      }
      case 'layout':
        if (fingers > 0) result.changesDuringTouch += 1
        if (event.mode === 'typing' && typeof event.pad === 'number' && !result.padHeights.includes(event.pad)) result.padHeights.push(event.pad)
        break
    }
  }
  result.untestedKeys = STRIP_KEYS.filter((key) => !tapped.has(key.name)).map((key) => key.label)
  result.viewportHeights = analyze({ events: [...events], final: { value: '', selectionStart: 0, selectionEnd: 0 } }).viewportHeights
  return result
}

/** Plain-language findings for the phone screen. */
export function layoutFindings(analysis: LayoutAnalysis): string[] {
  const lines: string[] = []
  if (analysis.padTouches === 0) lines.push('Touchpad: not touched while typing.')
  else {
    lines.push(
      `Touchpad: ${analysis.padTouches} touch(es) while typing (${analysis.twoFingerTouches} with two fingers); ` +
        (analysis.padBlurs === 0 ? 'the keyboard stayed open every time.' : `the keyboard closed right after ${analysis.padBlurs} of them.`),
    )
  }
  if (analysis.keyTaps === 0) lines.push('Keys: none tapped while typing.')
  else {
    lines.push(
      `Keys: ${analysis.keyTaps} tap(s) while typing; ` +
        (analysis.keyBlurs === 0 ? 'the keyboard stayed open every time.' : `the keyboard closed right after ${analysis.keyBlurs} of them.`),
    )
  }
  lines.push(analysis.untestedKeys.length === 0 ? 'Every key was tapped.' : `Not tapped while typing: ${analysis.untestedKeys.join(' ')}.`)
  lines.push(
    analysis.openButton === 'opened'
      ? '⌨ Open keyboard gave the field the focus.'
      : analysis.openButton === 'failed'
        ? '⌨ Open keyboard did not give the field the focus.'
        : '⌨ Open keyboard was not tapped.',
  )
  lines.push(`The keyboard opened ${analysis.keyboardOpens} time(s) and closed ${analysis.keyboardCloses} time(s).`)
  const shown = analysis.padHeights.filter((h) => h > 0)
  if (analysis.padHeights.length > 0) {
    lines.push(`Touchpad heights while typing: ${shown.length > 0 ? `${shown.join(', ')} px` : 'none'}${analysis.padHeights.includes(0) ? ' (hidden when too short)' : ''}.`)
  }
  if (analysis.changesDuringTouch > 0) lines.push(`${analysis.changesDuringTouch} layout change(s) happened during a touch (there should be none).`)
  if (analysis.viewportHeights.length > 1) lines.push(`Visible heights seen: ${analysis.viewportHeights.join(', ')} px.`)
  return lines
}

export interface LayoutRecording extends Omit<LabRecording, 'field' | 'observations'> {
  field: {
    element: 'textarea'
    /** Not set on the field: the iPhone's own keyboard settings apply (owner decision). */
    autocorrect: 'device'
    spellcheck: 'device'
    autocapitalize: 'off'
    sentinel: 'zwsp'
    enterkeyhint: 'enter'
    dir: 'auto'
    autocomplete: 'off'
  }
  observations: LayoutObservations
}

export interface LayoutRecordingContext {
  recordedAt: Date
  durationMs: number
  device: LabRecording['device']
  observations: LayoutObservations
  final: FieldState
}

export function buildLayoutRecording(log: { events: LabEvent[]; dropped: number }, context: LayoutRecordingContext): LayoutRecording {
  return {
    kind: LAB_KIND,
    version: LAB_VERSION,
    scenario: LAYOUT_SCENARIO,
    recordedAt: context.recordedAt.toISOString(),
    durationMs: Math.round(context.durationMs),
    device: context.device,
    field: {
      element: 'textarea',
      autocorrect: 'device',
      spellcheck: 'device',
      autocapitalize: 'off',
      sentinel: 'zwsp',
      enterkeyhint: 'enter',
      dir: 'auto',
      autocomplete: 'off',
    },
    observations: context.observations,
    events: log.events,
    final: { ...context.final, value: clip(context.final.value) },
    dropped: log.dropped,
  }
}
