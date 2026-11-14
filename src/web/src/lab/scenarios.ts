// S2 keyboard lab scenarios: what to do on the iPhone, with fixed dummy phrases so nothing personal
// is ever typed into a recording. Each answers questions from docs/reports/m1-plan.md §4.2–4.3; the full
// instructions are in docs/s2-keyboard-lab.md.

import { DEFAULT_FIELD, type LabFieldConfig } from './recording'

export interface LabScenario {
  id: string
  title: string
  /** What the recording should answer. */
  question: string
  steps: string[]
  /** Field setup for this scenario, on top of DEFAULT_FIELD (the lab applies it when the scenario is picked). */
  setup?: Partial<LabFieldConfig>
  /** Optional scenarios can be skipped. */
  optional?: boolean
}

export const SCENARIOS: readonly LabScenario[] = [
  {
    id: 'english',
    title: 'English typing',
    question: 'What does plain typing deliver: keydown keys, input types, one event per letter?',
    steps: ['Tap Start, then tap the field.', 'Type: The quick brown fox jumps over the lazy dog.', 'Tap Stop.'],
  },
  {
    id: 'autocorrect',
    title: 'Autocorrect on',
    question: 'Does autocorrect arrive as insertReplacementText or as plain inserts? Can a mirror follow it?',
    steps: [
      'Tap Start, then tap the field.',
      'Type: teh  then a space (iOS should change it to "the").',
      'Type: recieve  then a space.',
      'Right after a correction, tap Backspace once if iOS offers the original word back.',
      'Tap Stop.',
    ],
    setup: { autocorrect: true },
  },
  {
    id: 'autocorrect-off',
    title: 'Autocorrect off',
    question: 'With autocorrect off: no corrections? Is the prediction bar still shown?',
    steps: [
      'Tap Start, then tap the field.',
      'Type: teh  then a space.',
      'Type: recieve  then a space.',
      'Note whether the bar above the keyboard shows suggestions.',
      'Tap Stop.',
    ],
    setup: { autocorrect: false, spellcheck: false },
  },
  {
    id: 'predictions',
    title: 'Predictive text',
    question: 'What does tapping a word in the prediction bar deliver?',
    steps: [
      'Tap Start, then tap the field.',
      'Type: Good mor',
      'Tap "morning" in the bar above the keyboard.',
      'Type: See you to',
      'Tap any suggestion.',
      'Tap Stop.',
    ],
    setup: { autocorrect: true },
  },
  {
    id: 'replace',
    title: 'Selecting and replacing',
    question: 'Selecting and replacing text mid-field: how big is the change, and where?',
    steps: [
      'Tap Start, then tap the field.',
      'Type: red apple pie',
      'Double-tap "apple" to select it, then type: cherry',
      'Double-tap a word, tap Select All in the menu, then tap Backspace.',
      'Tap Stop.',
    ],
  },
  {
    id: 'delete',
    title: 'Backspace and the empty field',
    question: 'Is Backspace on an EMPTY field reported at all, and how?',
    steps: [
      'Tap Start, then tap the field.',
      'Type: delete me please',
      'Tap Backspace 3 times.',
      'Hold Backspace until the field is empty, and keep holding a moment longer.',
      'Tap Backspace 3 more times on the empty field.',
      'Tap Stop.',
    ],
    setup: { sentinel: 'none' },
  },
  {
    id: 'delete-sentinel',
    title: 'Backspace with a sentinel',
    question: 'With an invisible character kept in the field: is Backspace on the "empty" field seen? Any side effects?',
    steps: [
      'Tap Start, then tap the field (it holds one invisible character).',
      'Type: delete me please',
      'Hold Backspace until the field looks empty, and keep holding a moment longer.',
      'Tap Backspace 3 more times.',
      'Type: Again  (check whether the A is capitalized automatically).',
      'Tap Stop.',
    ],
    setup: { sentinel: 'zwsp' },
  },
  {
    id: 'hebrew',
    title: 'Hebrew',
    question: 'Hebrew letters, punctuation, suggestions and Backspace: anything different from English?',
    steps: [
      'Tap Start, then tap the field.',
      'Switch to the Hebrew keyboard (globe key).',
      'Type: שלום עולם, מה שלומך?',
      'If the bar above the keyboard suggests a word, tap one.',
      'Tap Backspace twice.',
      'Tap Stop.',
    ],
  },
  {
    id: 'mixed',
    title: 'Mixed languages',
    question: 'Switching keyboards mid-sentence.',
    steps: ['Tap Start, then tap the field.', 'Type: Hello ', 'Switch to Hebrew and type: שלום ', 'Switch back and type: 123 end', 'Tap Stop.'],
  },
  {
    id: 'emoji',
    title: 'Emoji',
    question: 'Emoji, skin tones and flags: one event each? What does one Backspace remove?',
    steps: [
      'Tap Start, then tap the field.',
      'Open the emoji keyboard.',
      'Insert 👍, then 👋🏽 (hold 👋 to pick a skin tone), then the Israeli flag 🇮🇱.',
      'Tap Backspace once.',
      'Tap Stop.',
    ],
  },
  {
    id: 'swipe',
    title: 'Swipe typing',
    question: 'Does a swiped word arrive as one insert? With or without a space?',
    steps: ['Tap Start, then tap the field.', 'On the English keyboard, swipe (slide without lifting) the word: hello', 'Then swipe: world', 'Tap Stop.'],
  },
  {
    id: 'dictation',
    title: 'Dictation',
    question: 'How does dictated text arrive: composition, one insert, or several updates?',
    steps: [
      'Tap Start, then tap the field.',
      'Tap the microphone key and say: testing one two three',
      'Wait until the text settles, then tap the microphone again (or the keyboard key).',
      'Tap Stop.',
    ],
  },
  {
    id: 'cursor',
    title: 'Moving the cursor',
    question: 'Cursor moves (space-bar trackpad, taps): selection events only, no input?',
    steps: [
      'Tap Start, then tap the field.',
      'Type: one two three',
      'Touch and hold the space bar, slide to put the cursor between "one" and "two", and release.',
      'Type: and ',
      'Tap at the end of the text.',
      'Tap Stop.',
    ],
  },
  {
    id: 'return',
    title: 'Return key',
    question: 'What does Return deliver in a multi-line field?',
    steps: ['Tap Start, then tap the field.', 'Type: line one', 'Tap Return.', 'Type: line two', 'Tap Stop.'],
    setup: { element: 'textarea' },
  },
  {
    id: 'touchpad',
    title: 'Touchpad while typing',
    question: 'Does using the touchpad above close the keyboard or take the focus?',
    steps: [
      'Point the PC mouse at something harmless (an empty area of the desktop).',
      'Tap Start, then tap the field so the keyboard opens.',
      'Move one finger on the touchpad above (the PC pointer moves).',
      'Tap the touchpad once (a click on the PC).',
      'Scroll with two fingers on the touchpad.',
      'Type: after pad',
      'Tap Stop. Note whether the keyboard stayed open.',
    ],
  },
  {
    id: 'strip',
    title: 'Buttons next to the field',
    question: 'Do our own buttons (a future key strip) keep the keyboard open?',
    steps: [
      'Tap Start, then tap the field.',
      'Type: abc',
      'Tap the test buttons Esc, Shift and ← below the field (they send nothing).',
      'Tap Reset field.',
      'Type: def',
      'Tap Stop. Note whether the keyboard stayed open.',
    ],
  },
  {
    id: 'keyboard',
    title: 'Opening and closing the keyboard',
    question: 'How does the visible area change when the keyboard opens and closes?',
    steps: [
      'Tap Start (the keyboard should be closed).',
      'Tap the field: the keyboard opens.',
      'Close it with the ⌄ key or Done in the bar above it.',
      'Tap the field again, rotate the phone to landscape, then back to portrait.',
      'Tap Stop.',
    ],
  },
  {
    id: 'return-input',
    title: 'Return in a single-line field',
    question: 'What does Return deliver in a single-line field?',
    steps: ['Tap Start, then tap the field.', 'Type: single line', 'Tap Return (or Go/Done, whatever the key shows).', 'Tap Stop.'],
    setup: { element: 'input' },
    optional: true,
  },
  {
    id: 'undo',
    title: 'Undo gestures',
    question: 'Do shake-to-undo and the three-finger swipe arrive as historyUndo, and can the page cancel them?',
    steps: [
      'Tap Start, then tap the field.',
      'Type: undo test',
      'Shake the phone and tap Undo (if Shake to Undo is on in Settings › Accessibility › Touch).',
      'Swipe left with three fingers.',
      'Tap Stop.',
    ],
    setup: { blockUndo: true },
    optional: true,
  },
  {
    id: 'composition',
    title: 'Composition (Japanese or Chinese)',
    question: 'Marked text from a Japanese or Chinese keyboard, if one is installed.',
    steps: [
      'Skip this one unless a Japanese or Chinese keyboard is installed.',
      'Tap Start, then tap the field.',
      'Switch to the Japanese (Romaji or Kana) or Chinese (Pinyin) keyboard.',
      'Type: nihon  and pick a candidate.',
      'Tap Stop.',
    ],
    optional: true,
  },
]

/** The field setup a scenario asks for. */
export function scenarioField(scenario: LabScenario): LabFieldConfig {
  return { ...DEFAULT_FIELD, ...scenario.setup }
}

export function scenarioById(id: string): LabScenario | undefined {
  return SCENARIOS.find((s) => s.id === id)
}
