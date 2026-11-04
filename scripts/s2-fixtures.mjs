// Builds the curated, sanitized S2 fixtures from the owner's raw keyboard-lab recordings
// (docs/s2-results.md). The raw recordings stay on the PC that saved them; only this derived file is
// committed. Kept: the scenario, the field setup, the order and content of the events the capture
// design relies on, and the final field state. Dropped: every timestamp (the recording's start, its
// duration and each event's time), the user agent, screen size and other device data, file names,
// keyup events, selection events that repeat the caret an input already reported, the field's value
// at beforeinput (the previous input has it), and viewport details beyond width, height and offset.
//
// Usage: node scripts/s2-fixtures.mjs <recordings dir> [output file]
import { readFileSync, readdirSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'

const LAB_ORDER = ['english', 'autocorrect', 'autocorrect-off', 'predictions', 'replace', 'delete', 'delete-sentinel', 'hebrew', 'mixed', 'emoji', 'swipe', 'cursor', 'return', 'touchpad', 'strip', 'keyboard']
// Recorded but showing nothing useful: the owner skipped dictation (documented as untested).
const SKIPPED = new Set(['dictation'])

const [dir, out = 'src/web/src/lab/fixtures/s2-ios27.json'] = process.argv.slice(2)
if (!dir) {
  console.error('Usage: node scripts/s2-fixtures.mjs <recordings dir> [output file]')
  process.exit(1)
}

const sel = (start, end) => [start ?? null, end ?? null]

/** One recording's events in the fixture's compact form. */
function curate(events) {
  const kept = []
  let caret = null
  let viewport = null
  for (const e of events) {
    const base = e.focused === false ? { unfocused: true } : {}
    switch (e.type) {
      case 'start':
      case 'reset':
      case 'restore':
        caret = `${e.selStart}:${e.selEnd}`
        kept.push({ type: e.type, value: e.value, sel: sel(e.selStart, e.selEnd), ...base })
        break
      case 'keydown':
        kept.push({ type: 'keydown', key: e.key, code: e.code, ...(e.mods ? { mods: e.mods } : {}), ...(e.repeat ? { repeat: true } : {}), ...base })
        break
      case 'keyup':
        break
      case 'beforeinput':
        kept.push({
          type: 'beforeinput',
          inputType: e.inputType,
          data: e.data,
          sel: sel(e.selStart, e.selEnd),
          ...(e.isComposing ? { composing: true } : {}),
          ...(e.prevented ? { prevented: true } : {}),
          ...base,
        })
        break
      case 'input':
        caret = `${e.selStart}:${e.selEnd}`
        kept.push({ type: 'input', inputType: e.inputType, data: e.data, value: e.value, sel: sel(e.selStart, e.selEnd), ...(e.isComposing ? { composing: true } : {}), ...base })
        break
      case 'selectionchange':
      case 'select': {
        const now = `${e.selStart}:${e.selEnd}`
        if (now === caret) break
        caret = now
        kept.push({ type: e.type, sel: sel(e.selStart, e.selEnd), ...base })
        break
      }
      case 'compositionstart':
      case 'compositionupdate':
      case 'compositionend':
        kept.push({ type: e.type, data: e.data, ...base })
        break
      case 'viewport': {
        const now = `${e.width}x${e.height}@${e.offsetTop}`
        if (now === viewport) break
        viewport = now
        kept.push({ type: 'viewport', width: e.width, height: e.height, offsetTop: e.offsetTop, ...base })
        break
      }
      case 'focus':
      case 'blur':
      case 'window-blur':
      case 'window-focus':
        kept.push({ type: e.type, ...base })
        break
      case 'visibility':
        kept.push({ type: 'visibility', state: e.state, ...base })
        break
      case 'pad':
        kept.push({ type: 'pad', phase: e.phase, ...base })
        break
      case 'strip':
        kept.push({ type: 'strip', name: e.name, ...base })
        break
      case 'paste':
      case 'drop':
        kept.push({ type: e.type, prevented: e.prevented === true, ...base })
        break
      default:
        throw new Error(`unknown event type ${e.type}: refusing to guess what it contains`)
    }
  }
  return kept
}

const recordings = readdirSync(dir)
  .filter((name) => /^s2-.+\.json$/.test(name))
  .map((name) => JSON.parse(readFileSync(join(dir, name), 'utf8')))
  .filter((r) => r.kind === 'companion-keyboard-lab' && r.version === 1 && !SKIPPED.has(r.scenario))
  // Recording order within a scenario, without keeping the times themselves.
  .sort((a, b) => LAB_ORDER.indexOf(a.scenario) - LAB_ORDER.indexOf(b.scenario) || a.recordedAt.localeCompare(b.recordedAt))

const seen = new Map()
const scenarios = recordings.map((r) => {
  if (!LAB_ORDER.includes(r.scenario)) throw new Error(`unexpected scenario ${r.scenario}`)
  const n = (seen.get(r.scenario) ?? 0) + 1
  seen.set(r.scenario, n)
  const { element, autocorrect, autocapitalize, spellcheck, sentinel } = r.field
  return {
    id: n === 1 ? r.scenario : `${r.scenario}-${n}`,
    field: { element, autocorrect, autocapitalize, spellcheck, sentinel },
    final: { value: r.final.value, sel: sel(r.final.selectionStart, r.final.selectionEnd) },
    events: curate(r.events),
  }
})

const fixture = {
  kind: 'companion-s2-fixtures',
  version: 1,
  source: "S2 keyboard lab on the owner's iPhone: iOS 27.0, Safari 27, portrait, English and Hebrew keyboards",
  notes: [
    'Curated by scripts/s2-fixtures.mjs from the raw recordings, which stay outside the repository.',
    'No timestamps, device data or identifiers. Event order is exact; keyup events, repeated selection events and the field value at beforeinput are left out.',
    'Dictation and the optional scenarios were not recorded. In "mixed", the phrase was typed without its spaces.',
  ],
  scenarios,
}

// One event per line, so a review of the file reads like the event stream.
const lines = ['{']
for (const key of ['kind', 'version', 'source', 'notes']) lines.push(`  ${JSON.stringify(key)}: ${JSON.stringify(fixture[key])},`)
lines.push('  "scenarios": [')
scenarios.forEach((s, i) => {
  lines.push('    {')
  lines.push(`      "id": ${JSON.stringify(s.id)},`)
  lines.push(`      "field": ${JSON.stringify(s.field)},`)
  lines.push(`      "final": ${JSON.stringify(s.final)},`)
  lines.push('      "events": [')
  s.events.forEach((e, j) => lines.push(`        ${JSON.stringify(e)}${j < s.events.length - 1 ? ',' : ''}`))
  lines.push('      ]')
  lines.push(`    }${i < scenarios.length - 1 ? ',' : ''}`)
})
lines.push('  ]', '}', '')
// Invisible characters (the zero-width sentinel above all) are written as \u escapes, so a reviewer sees them.
const invisible = new RegExp(`[${[0x00a0, 0x200b, 0x200c, 0x200d, 0x200e, 0x200f, 0x2028, 0x2029, 0xfeff].map((c) => String.fromCharCode(c)).join('')}]`, 'g')
const escape = (c) => '\\u' + c.charCodeAt(0).toString(16).padStart(4, '0')
writeFileSync(out, lines.join('\n').replace(invisible, escape))
console.log(`${scenarios.length} scenarios, ${scenarios.reduce((n, s) => n + s.events.length, 0)} events -> ${out}`)
