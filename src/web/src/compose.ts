// The compose line's reconciliation (M1.2; design approved in docs/s2-results.md). Pure: it sees the
// field's value after each input event and says what to send and how to fix the field. It never
// interprets Safari's event types for text: S2 showed every change comes with an input event and a
// reliable value, while the types vary (a prediction is a replacement mid-word, an insert after a space).
//
// - `sent` is the text the PC has received in the current edit context; the PC's caret is assumed at
//   its end. A change goes out as Backspace × N (grapheme clusters) + text: the longest common prefix of
//   `sent` and the new text, cut back to a grapheme boundary of both, is kept; the rest is retyped.
//   Mid-text edits therefore retype the tail, and the PC's caret never moves (no arrow keys).
// - A zero-width space (the sentinel) always sits at the start of the field: Backspace on a line that
//   looks empty deletes it, which S2 showed is the only way Safari reports that Backspace at all.
//   That becomes one Backspace on the PC; the sentinel is put back.
// - The line is trimmed to its last words once it grows long, right after a space, so iOS keeps
//   context for corrections and nothing the PC has is touched (the trimmed part stays on the PC).

import { graphemes } from './keys'

export const SENTINEL = String.fromCharCode(0x200b)

/** Trim the line when it passes this many UTF-16 units... */
export const TRIM_ABOVE = 240

/** ...keeping about this much of its end, from a word boundary. */
export const TRIM_KEEP = 80

/** What one input event means. */
export interface ComposeStep {
  /** Send Backspace × back, then text, within the current context. Absent when nothing changed. */
  edit?: { back: number; text: string }
  /** Backspace on the empty line: one Backspace on the PC (a key: it ends the context). */
  backspace?: boolean
  /** Write this value and caret into the field (the sentinel restored, or the line trimmed). */
  field?: { value: string; caret: number }
  /** The edit typed a line break (Return): the line starts over after it. */
  lineBreak?: boolean
}

/** Removes every sentinel, mapping a caret position in `value` to one in the result. */
function strip(value: string, caret: number | null): { text: string; caret: number } {
  let text = ''
  let mapped = 0
  const end = caret ?? value.length
  for (let i = 0; i < value.length; i++) {
    if (value[i] === SENTINEL) continue
    text += value[i]
    if (i < end) mapped = text.length
  }
  return { text, caret: Math.min(mapped, text.length) }
}

/** Length in UTF-16 units of the longest common prefix of a and b ending on a grapheme boundary of both. */
export function commonPrefix(a: string, b: string): number {
  const ga = graphemes(a)
  const gb = graphemes(b)
  let units = 0
  for (let i = 0; i < ga.length && i < gb.length && ga[i] === gb[i]; i++) units += ga[i]!.length
  return units
}

export class Composer {
  /** What the PC has received in this context (provisional until acknowledged). */
  sent = ''

  /** A new context: the line is empty and nothing of it is on the PC. */
  reset(): void {
    this.sent = ''
  }

  /**
   * After an input event outside composition: `value` and `caret` are the field's, `inputType` the
   * event's (used only to recognize Backspace on the empty line).
   */
  input(value: string, caret: number | null, inputType: string): ComposeStep {
    const step: ComposeStep = {}
    const { text, caret: textCaret } = strip(value, caret)
    const sentinelOk = value.startsWith(SENTINEL) && value.indexOf(SENTINEL, 1) === -1

    if (text === '' && this.sent === '' && /^delete\w*Backward$/.test(inputType)) {
      step.backspace = true
    } else if (text !== this.sent) {
      const prefix = commonPrefix(this.sent, text)
      const inserted = text.slice(prefix)
      step.edit = { back: graphemes(this.sent.slice(prefix)).length, text: inserted }
      if (inserted.includes('\n')) step.lineBreak = true
      this.sent = text
    }

    const trimmed = !step.lineBreak && step.edit ? this.trim(text, textCaret) : null
    if (trimmed) {
      step.field = trimmed
    } else if (!sentinelOk) {
      step.field = { value: SENTINEL + text, caret: textCaret + 1 }
    }
    return step
  }

  /** Keeps the line's end after a long run without Return, cutting only right after a space at the caret. */
  private trim(text: string, caret: number): { value: string; caret: number } | null {
    if (text.length <= TRIM_ABOVE || caret !== text.length || !/\s$/.test(text)) return null
    // Cut only after a space (its own grapheme), never inside a word, an emoji or a surrogate pair.
    const space = text.indexOf(' ', text.length - TRIM_KEEP)
    if (space < 0 || space >= text.length - 1) return null
    const kept = text.slice(space + 1)
    this.sent = kept
    return { value: SENTINEL + kept, caret: kept.length + 1 }
  }
}
