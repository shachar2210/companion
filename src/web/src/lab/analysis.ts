// S2 keyboard lab: what a recording says, computed on the phone right after it stops. Observation
// only: it reports what Safari delivered, without deciding how M1.2 will capture text.

import { SENTINEL_TEXT, type LabEvent, type LabRecording } from './recording'

/** A blur this soon after a touch on the pad or a strip button is counted as caused by it. */
export const BLUR_ATTRIBUTION_MS = 1000

/** One change between two successive field states, as a mirror of the field would see it. */
export interface FieldEdit {
  /** Time of the input event that produced the new state. */
  t: number
  inputType: string
  /** Where the change starts, in UTF-16 units. */
  at: number
  removed: string
  inserted: string
  /** The change ended at the end of the text (plain typing or Backspace at the end), or happened mid-text. */
  atEnd: boolean
}

export interface LabAnalysis {
  counts: Record<string, number>
  inputTypes: Record<string, number>
  /** `key` values of keydown events (iOS may report "Unidentified" for its software keyboard). */
  keydownKeys: Record<string, number>
  /** Backspace while the field was empty or held only the sentinel. */
  emptyBackspace: { beforeinput: number; keydown: number }
  /** keydown events whose key was Backspace, in any state. */
  backspaceKeydowns: number
  /** input events that deleted something (inputType delete…). */
  deletions: number
  /** One input event that both removed and inserted text (autocorrect, prediction, replacing a selection). */
  replacements: number
  compositions: number
  undo: { seen: number; cancelable: number; prevented: number }
  /** Paste or drop attempts, which the lab blocks so no outside text enters a recording. */
  blockedPastes: number
  pad: { touches: number; blurs: number }
  strip: { taps: number; blurs: number }
  /** Blurs not attributed to the pad or the strip. */
  otherBlurs: number
  windowBlurs: number
  /** The caret or selection moved without the text changing. */
  selectionMoves: number
  /** Distinct visual viewport heights (the keyboard opening and closing). */
  viewportHeights: number[]
  edits: FieldEdit[]
  /** Field changes that arrived without an input event (a mirror listening to input events would miss them). */
  missedChanges: number
  sentinelRestores: number
}

function increment(map: Record<string, number>, key: string): void {
  map[key] = (map[key] ?? 0) + 1
}

/** The changed region between two strings: common prefix and suffix removed. */
export function diff(before: string, after: string): { start: number; removed: string; inserted: string } {
  let start = 0
  const max = Math.min(before.length, after.length)
  while (start < max && before[start] === after[start]) start += 1
  let end = 0
  while (end < max - start && before[before.length - 1 - end] === after[after.length - 1 - end]) end += 1
  return {
    start,
    removed: before.slice(start, before.length - end),
    inserted: after.slice(start, after.length - end),
  }
}

export function analyze(
  recording: Pick<LabRecording, 'events' | 'final'> & {
    field?: Pick<LabRecording['field'], 'sentinel'>
  },
): LabAnalysis {
  const analysis: LabAnalysis = {
    counts: {},
    inputTypes: {},
    keydownKeys: {},
    emptyBackspace: { beforeinput: 0, keydown: 0 },
    backspaceKeydowns: 0,
    deletions: 0,
    replacements: 0,
    compositions: 0,
    undo: { seen: 0, cancelable: 0, prevented: 0 },
    blockedPastes: 0,
    pad: { touches: 0, blurs: 0 },
    strip: { taps: 0, blurs: 0 },
    otherBlurs: 0,
    windowBlurs: 0,
    selectionMoves: 0,
    viewportHeights: [],
    edits: [],
    missedChanges: 0,
    sentinelRestores: 0,
  }

  const sentinel = SENTINEL_TEXT[recording.field?.sentinel ?? 'none']
  const isEmpty = (value: string) => value === '' || value === sentinel
  let mirror: string | null = null
  let selection: string | null = null
  let lastPad = -Infinity
  let lastStrip = -Infinity
  const heights = new Set<number>()

  for (const event of recording.events) {
    increment(analysis.counts, event.type)
    switch (event.type) {
      case 'start':
      case 'reset':
      case 'restore':
        mirror = String(event.value ?? '')
        selection = `${event.selStart}:${event.selEnd}`
        if (event.type === 'restore') analysis.sentinelRestores += 1
        break
      case 'keydown': {
        const key = String(event.key)
        increment(analysis.keydownKeys, key)
        if (key === 'Backspace') {
          analysis.backspaceKeydowns += 1
          if (mirror !== null && isEmpty(mirror)) analysis.emptyBackspace.keydown += 1
        }
        break
      }
      case 'beforeinput': {
        const inputType = String(event.inputType)
        const value = String(event.value ?? '')
        if (mirror !== null && value !== mirror) analysis.missedChanges += 1
        mirror = value
        // Held long enough, iOS deletes by word (deleteWordBackward): on an empty field that is still a Backspace.
        if (/^delete\w*Backward$/.test(inputType) && isEmpty(value)) analysis.emptyBackspace.beforeinput += 1
        if (inputType === 'historyUndo' || inputType === 'historyRedo') {
          analysis.undo.seen += 1
          if (event.cancelable === true) analysis.undo.cancelable += 1
          if (event.prevented === true) analysis.undo.prevented += 1
        }
        if (inputType.startsWith('insertFrom') && event.prevented === true) analysis.blockedPastes += 1
        break
      }
      case 'input': {
        const inputType = String(event.inputType)
        increment(analysis.inputTypes, inputType)
        if (inputType.startsWith('delete')) analysis.deletions += 1
        const value = String(event.value ?? '')
        const before: string = mirror ?? ''
        if (value !== before) {
          const change = diff(before, value)
          if (change.removed.length > 0 && change.inserted.length > 0) analysis.replacements += 1
          analysis.edits.push({
            t: event.t,
            inputType,
            at: change.start,
            removed: change.removed,
            inserted: change.inserted,
            atEnd: change.start + change.removed.length === before.length,
          })
        }
        mirror = value
        selection = `${event.selStart}:${event.selEnd}`
        break
      }
      case 'selectionchange':
      case 'select': {
        const now = `${event.selStart}:${event.selEnd}`
        if (now !== selection) analysis.selectionMoves += 1
        selection = now
        break
      }
      case 'compositionend':
        analysis.compositions += 1
        break
      case 'paste':
      case 'drop':
        if (event.prevented === true) analysis.blockedPastes += 1
        break
      case 'pad':
        if (event.phase === 'down') {
          analysis.pad.touches += 1
          lastPad = event.t
        }
        break
      case 'strip':
        analysis.strip.taps += 1
        lastStrip = event.t
        break
      case 'blur': {
        const sincePad = event.t - lastPad
        const sinceStrip = event.t - lastStrip
        if (sincePad <= BLUR_ATTRIBUTION_MS && sincePad <= sinceStrip) analysis.pad.blurs += 1
        else if (sinceStrip <= BLUR_ATTRIBUTION_MS) analysis.strip.blurs += 1
        else analysis.otherBlurs += 1
        break
      }
      case 'window-blur':
        analysis.windowBlurs += 1
        break
      case 'viewport':
        if (typeof event.height === 'number') heights.add(event.height)
        break
    }
  }

  if (mirror !== null && recording.final.value !== mirror) analysis.missedChanges += 1
  analysis.viewportHeights = [...heights].sort((a, b) => a - b)
  return analysis
}

/** A few plain-language findings for the phone screen. */
export function findings(analysis: LabAnalysis): string[] {
  const lines: string[] = []
  const keydowns = analysis.counts.keydown ?? 0
  const unidentified = analysis.keydownKeys.Unidentified ?? 0
  lines.push(
    `${analysis.counts.input ?? 0} input events, ${analysis.edits.length} text changes, ${keydowns} keydowns${unidentified ? ` (${unidentified} "Unidentified")` : ''}.`,
  )
  const types = Object.entries(analysis.inputTypes).map(([type, n]) => `${type} ×${n}`)
  if (types.length > 0) lines.push(`Input types: ${types.join(', ')}.`)
  if (analysis.replacements > 0) lines.push(`${analysis.replacements} change(s) replaced text in one step.`)
  const midText = analysis.edits.filter((e) => !e.atEnd).length
  if (midText > 0) lines.push(`${midText} change(s) happened mid-text, not at the end.`)
  if (analysis.backspaceKeydowns > 0 || analysis.deletions > 0) {
    lines.push(`Backspace: ${analysis.backspaceKeydowns} keydown(s), ${analysis.deletions} deleting input event(s).`)
  }
  const empty = analysis.emptyBackspace
  if (empty.beforeinput + empty.keydown > 0) {
    lines.push(`On the empty field: ${empty.keydown} Backspace keydown(s), ${empty.beforeinput} beforeinput delete(s).`)
  }
  if (analysis.sentinelRestores > 0) lines.push(`Sentinel put back ${analysis.sentinelRestores} time(s).`)
  if (analysis.compositions > 0) lines.push(`${analysis.compositions} composition(s).`)
  if (analysis.undo.seen > 0) {
    lines.push(`Undo gestures: ${analysis.undo.seen} seen, ${analysis.undo.cancelable} cancelable, ${analysis.undo.prevented} cancelled.`)
  }
  if (analysis.selectionMoves > 0) lines.push(`The caret or selection moved ${analysis.selectionMoves} time(s).`)
  if (analysis.pad.touches > 0) lines.push(`Touchpad touched ${analysis.pad.touches} time(s); the field lost the focus to it ${analysis.pad.blurs} time(s).`)
  if (analysis.strip.taps > 0)
    lines.push(`Strip buttons tapped ${analysis.strip.taps} time(s); the field lost the focus to them ${analysis.strip.blurs} time(s).`)
  if (analysis.otherBlurs > 0) lines.push(`The field lost the focus ${analysis.otherBlurs} other time(s).`)
  if (analysis.windowBlurs > 0) lines.push(`The page itself lost the focus ${analysis.windowBlurs} time(s).`)
  if (analysis.blockedPastes > 0) lines.push(`${analysis.blockedPastes} paste(s) blocked (not recorded).`)
  if (analysis.viewportHeights.length > 1) lines.push(`Visible heights seen: ${analysis.viewportHeights.join(', ')} px.`)
  lines.push(analysis.missedChanges === 0 ? 'Every change came with an input event.' : `${analysis.missedChanges} change(s) came WITHOUT an input event.`)
  return lines
}

/** Events of one type, for tests and summaries. */
export function ofType(events: readonly LabEvent[], type: string): LabEvent[] {
  return events.filter((e) => e.type === type)
}
