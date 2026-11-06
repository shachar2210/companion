import { describe, expect, it } from 'vitest'
import profilesJson from '../../shared/actions/profiles-v1.json'
import { catalogEntry } from './actions'
import {
  DEFAULT_PREFS,
  PROFILES,
  ROW_LIMIT,
  activeProfile,
  addItem,
  candidates,
  keysFor,
  loadPrefs,
  moveItem,
  profileById,
  profilePage,
  rememberVersion,
  removeItem,
  resetProfile,
  rowIds,
  rowItems,
  sanitizePrefs,
  savePrefs,
  setKeys,
  setRowVisible,
  setSelection,
  versionFor,
  type WorkspacePrefs,
} from './profiles'

const METRONOME = 'ableton-metronome'
const TAP = 'ableton-tap-tempo'
const MY_KEY = { kind: 'keys', chords: [['shift', 'KeyO']] } as const

class MemoryStorage {
  data = new Map<string, string>()
  getItem(key: string) {
    return this.data.get(key) ?? null
  }
  setItem(key: string, value: string) {
    this.data.set(key, value)
  }
}

describe('built-in profiles (M1.5)', () => {
  it('are General plus one per known app, each with a useful default row', () => {
    expect(PROFILES.map((p) => p.id)).toEqual(['general', 'vscode', 'chrome', 'ableton'])
    expect(rowIds(DEFAULT_PREFS, 'general')).toEqual(['copy', 'paste', 'undo', 'switch-app', 'show-desktop'])
    expect(rowItems(DEFAULT_PREFS, 'vscode', undefined).map((i) => i.label)).toEqual(['Terminal', 'Commands', 'Go to file', 'Source', 'Debug'])
    expect(rowItems(DEFAULT_PREFS, 'chrome', undefined).map((i) => i.label)).toEqual(['←', '→', '↻', 'Next tab', 'New tab', 'Close tab', 'Address', 'Find'])
    expect(rowItems(DEFAULT_PREFS, 'ableton', 12).map((i) => i.label)).toEqual(['Play/Stop', 'Record', 'Metronome', 'Undo', 'Redo', 'View'])
  })

  it('never put another app’s action in a row, and keep labels short enough for the row', () => {
    for (const profile of PROFILES) {
      for (const item of rowItems(DEFAULT_PREFS, profile.id, 12)) {
        expect(item.app === undefined || item.app === profile.app, item.id).toBe(true)
        expect(item.label.length, item.id).toBeLessThanOrEqual(12)
      }
      expect(profile.defaults.length).toBeLessThanOrEqual(ROW_LIMIT)
    }
    expect(ROW_LIMIT).toBe(profilesJson.rowLimit)
  })

  it('make app actions carry their app, so the PC checks it', () => {
    expect(rowItems(DEFAULT_PREFS, 'chrome', undefined)[0]).toMatchObject({ id: 'chrome-back', app: 'chrome', action: { kind: 'keys', chords: [['alt', 'ArrowLeft']] } })
    expect(rowItems(DEFAULT_PREFS, 'general', undefined)[0]).not.toHaveProperty('app')
  })
})

describe('automatic and locked profiles', () => {
  it('follows the app in front, and General for anything else or before the PC says', () => {
    expect(activeProfile(DEFAULT_PREFS, { app: 'vscode' })).toEqual({ profile: profileById('vscode'), locked: false, inFront: 'vscode', away: false })
    expect(activeProfile(DEFAULT_PREFS, { app: null }).profile.id).toBe('general')
    expect(activeProfile(DEFAULT_PREFS, null).profile.id).toBe('general')
  })

  it('keeps a locked profile whatever is in front, and says when its app is away', () => {
    const locked = setSelection(DEFAULT_PREFS, 'ableton')
    expect(activeProfile(locked, { app: 'chrome' })).toEqual({ profile: profileById('ableton'), locked: true, inFront: 'chrome', away: true })
    expect(activeProfile(locked, { app: 'ableton', version: 12 }).away).toBe(false)
    expect(activeProfile(setSelection(DEFAULT_PREFS, 'general'), { app: 'chrome' })).toMatchObject({ locked: true, away: false })
    // Back to automatic.
    expect(activeProfile(setSelection(locked, 'auto'), { app: 'chrome' }).profile.id).toBe('chrome')
  })

  it('ignore selections that aren’t profiles', () => {
    expect(setSelection(DEFAULT_PREFS, 'notepad' as 'general')).toBe(DEFAULT_PREFS)
  })
})

describe('keys per app version', () => {
  const metronome = catalogEntry(METRONOME)!
  const tap = catalogEntry(TAP)!

  it('uses Live 12’s documented metronome key, and none for older or unknown versions', () => {
    expect(keysFor(metronome, DEFAULT_PREFS, 12)).toEqual({ kind: 'keys', chords: [['KeyO']] })
    expect(keysFor(metronome, DEFAULT_PREFS, 13)).toEqual({ kind: 'keys', chords: [['KeyO']] })
    expect(keysFor(metronome, DEFAULT_PREFS, 11)).toBeNull()
    expect(keysFor(metronome, DEFAULT_PREFS, undefined)).toBeNull()
  })

  it('prefers the user’s own keys, and needs them where there is no default', () => {
    const prefs = setKeys(setKeys(DEFAULT_PREFS, METRONOME, MY_KEY), TAP, { kind: 'keys', chords: [['KeyT']] })
    expect(keysFor(metronome, prefs, 11)).toEqual(MY_KEY)
    expect(keysFor(metronome, prefs, 12)).toEqual(MY_KEY)
    expect(keysFor(tap, DEFAULT_PREFS, 12)).toBeNull()
    expect(keysFor(tap, prefs, 12)).toEqual({ kind: 'keys', chords: [['KeyT']] })
    expect(rowItems(DEFAULT_PREFS, 'ableton', 11).find((i) => i.id === METRONOME)!.action).toBeNull()
  })

  it('only configurable actions take the user’s keys, and only valid ones', () => {
    expect(setKeys(DEFAULT_PREFS, 'chrome-back', MY_KEY)).toBe(DEFAULT_PREFS)
    expect(setKeys(DEFAULT_PREFS, METRONOME, { kind: 'keys', chords: [['ctrl', 'NoSuchKey']] } as never)).toBe(DEFAULT_PREFS)
    expect(setKeys(setKeys(DEFAULT_PREFS, METRONOME, MY_KEY), METRONOME, null).keys).toEqual({})
  })

  it('remembers the last Live version seen, for a locked row while Live is in the background', () => {
    const prefs = rememberVersion(DEFAULT_PREFS, { app: 'ableton', version: 11 })
    expect(prefs.versions).toEqual({ ableton: 11 })
    expect(rememberVersion(prefs, { app: 'ableton', version: 11 })).toBe(prefs)
    expect(rememberVersion(prefs, { app: 'chrome' })).toBe(prefs)
    expect(versionFor('ableton', prefs, { app: 'chrome' })).toBe(11)
    expect(versionFor('ableton', prefs, { app: 'ableton', version: 12 })).toBe(12)
    expect(versionFor(null, prefs, null)).toBeUndefined()
  })
})

describe('customizing a row', () => {
  it('moves, removes and adds actions, keeping each profile’s own changes', () => {
    let prefs: WorkspacePrefs = DEFAULT_PREFS
    prefs = moveItem(prefs, 'vscode', 'vscode-debug', -1)
    prefs = removeItem(prefs, 'vscode', 'vscode-go-to-file')
    prefs = addItem(prefs, 'vscode', 'vscode-stop')
    prefs = addItem(prefs, 'vscode', 'copy') // General actions fit anywhere.
    expect(rowIds(prefs, 'vscode')).toEqual(['vscode-terminal', 'vscode-commands', 'vscode-debug', 'vscode-source-control', 'vscode-stop', 'copy'])
    expect(rowIds(prefs, 'chrome')).toEqual(profileById('chrome').defaults) // Untouched.

    expect(moveItem(prefs, 'vscode', 'vscode-terminal', -1)).toBe(prefs)
    expect(moveItem(prefs, 'vscode', 'copy', 1)).toBe(prefs)
    expect(removeItem(prefs, 'vscode', 'chrome-back')).toBe(prefs)
  })

  it('never adds another app’s action, a duplicate, an unknown id, or past the limit', () => {
    expect(addItem(DEFAULT_PREFS, 'vscode', 'chrome-back')).toBe(DEFAULT_PREFS)
    expect(addItem(DEFAULT_PREFS, 'general', 'ableton-play-stop')).toBe(DEFAULT_PREFS)
    expect(addItem(DEFAULT_PREFS, 'vscode', 'vscode-terminal')).toBe(DEFAULT_PREFS)
    expect(addItem(DEFAULT_PREFS, 'vscode', 'rm -rf')).toBe(DEFAULT_PREFS)
    let full = DEFAULT_PREFS
    for (const entry of candidates(DEFAULT_PREFS, 'vscode').app) full = addItem(full, 'vscode', entry.id)
    expect(rowIds(full, 'vscode')).toHaveLength(ROW_LIMIT)
    expect(addItem(full, 'vscode', 'copy')).toBe(full)
  })

  it('offers its app’s actions first, then general ones, without what is already there', () => {
    const offer = candidates(DEFAULT_PREFS, 'ableton')
    expect(offer.app.map((e) => e.id)).toContain(TAP)
    expect(offer.app.map((e) => e.id)).not.toContain('ableton-play-stop')
    expect(offer.app.every((e) => e.app === 'ableton')).toBe(true)
    expect(offer.general.every((e) => e.app === undefined)).toBe(true)
    expect(candidates(DEFAULT_PREFS, 'general').app).toEqual([])
  })

  it('reset restores the default row and the app’s default keys, nothing else', () => {
    let prefs = removeItem(DEFAULT_PREFS, 'ableton', 'ableton-redo')
    prefs = setKeys(prefs, METRONOME, MY_KEY)
    prefs = removeItem(prefs, 'chrome', 'chrome-find')
    const reset = resetProfile(prefs, 'ableton')
    expect(rowIds(reset, 'ableton')).toEqual(profileById('ableton').defaults)
    expect(reset.keys).toEqual({})
    expect(rowIds(reset, 'chrome')).not.toContain('chrome-find')
  })

  it('hides and shows the row', () => {
    expect(setRowVisible(DEFAULT_PREFS, false).row).toBe(false)
    expect(setRowVisible(DEFAULT_PREFS, true)).toBe(DEFAULT_PREFS)
  })

  it('gives the Actions panel the whole app page, with each action’s keys', () => {
    const page = profilePage(DEFAULT_PREFS, profileById('ableton'), 11)!
    expect(page.label).toBe('Ableton Live')
    const metronome = page.items.find((i) => i.kind === 'action' && i.entry.id === METRONOME)!
    expect(metronome).toMatchObject({ kind: 'action', action: null, app: 'ableton' })
    expect(profilePage(DEFAULT_PREFS, profileById('general'), undefined)).toBeNull()
  })
})

describe('saved on this phone', () => {
  it('survives a restart of the app', () => {
    const storage = new MemoryStorage()
    let prefs = setSelection(DEFAULT_PREFS, 'ableton')
    prefs = setKeys(moveItem(prefs, 'ableton', 'ableton-view', -1), METRONOME, MY_KEY)
    prefs = setRowVisible(rememberVersion(prefs, { app: 'ableton', version: 11 }), false)
    savePrefs(prefs, storage)

    expect(loadPrefs(storage)).toEqual(prefs)
  })

  it('starts from the defaults without storage, with broken JSON, or when storage throws', () => {
    expect(loadPrefs(null)).toEqual(DEFAULT_PREFS)
    const broken = new MemoryStorage()
    broken.setItem('companion.workspace.v1', '{not json')
    expect(loadPrefs(broken)).toEqual(DEFAULT_PREFS)
    expect(loadPrefs({ getItem: () => { throw new Error('blocked') } })).toEqual(DEFAULT_PREFS)
    expect(() => savePrefs(DEFAULT_PREFS, { setItem: () => { throw new Error('full') } })).not.toThrow()
  })

  it('drops anything malformed or not allowed, keeping the rest', () => {
    const prefs = sanitizePrefs({
      row: 'yes',
      selection: 'photoshop',
      rows: {
        vscode: ['vscode-debug', 'vscode-debug', 'chrome-back', 'nope', 42, 'copy'],
        photoshop: ['copy'],
        chrome: 'chrome-back',
        general: Array.from({ length: 30 }, (_, i) => (i % 2 ? 'copy' : 'paste')),
      },
      keys: { [METRONOME]: { kind: 'keys', chords: [['KeyQ']] }, 'chrome-back': MY_KEY, [TAP]: { kind: 'exec', path: 'cmd.exe' } },
      versions: { ableton: 12.5, vscode: 3, notepad: 2 },
      extra: true,
    })
    expect(prefs).toEqual({
      row: true,
      selection: 'auto',
      rows: { vscode: ['vscode-debug', 'copy'], general: ['paste', 'copy'] },
      keys: { [METRONOME]: { kind: 'keys', chords: [['KeyQ']] } },
      versions: { vscode: 3 },
    })
    expect(sanitizePrefs(null)).toEqual(DEFAULT_PREFS)
    expect(sanitizePrefs([1, 2])).toEqual(DEFAULT_PREFS)
  })
})
