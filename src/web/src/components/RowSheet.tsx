import { useState } from 'react'
import { catalogEntry, type CatalogEntry } from '../actions'
import { appName, type Foreground } from '../apps'
import { shortcutHint } from '../keyboardUi'
import { KEY_NAMES, isModifier, orderModifiers, type ActionDefinition, type KeyName, type Modifier } from '../keys'
import {
  PROFILES,
  activeProfile,
  addItem,
  candidates,
  keysFor,
  moveItem,
  profileById,
  removeItem,
  resetProfile,
  rowIds,
  setKeys,
  setRowVisible,
  setSelection,
  versionFor,
  type ProfileId,
  type WorkspacePrefs,
} from '../profiles'

interface RowSheetProps {
  prefs: WorkspacePrefs
  /** What the PC says is in front; null while it can't say (not connected, or over HTTP). */
  foreground: Foreground | null
  /** Open at this action's keys (an action that needs them). */
  focus?: string
  onChange: (prefs: WorkspacePrefs) => void
  onClose: () => void
}

const SHORT_NAMES: Readonly<Record<ProfileId, string>> = { general: 'General', vscode: 'VS Code', chrome: 'Chrome', ableton: 'Live' }

/**
 * The action row's sheet (M1.5): which profile the row shows (automatic, or one the user locks), and
 * the buttons of each profile: reorder, remove, add from the action library, set keys where the app
 * needs the user's own, reset. No drag and drop: arrows are dependable on a phone and never compete
 * with the touchpad. Changes apply at once and are kept on this phone.
 */
export function RowSheet({ prefs, foreground, focus, onChange, onClose }: RowSheetProps) {
  const active = activeProfile(prefs, foreground)
  const focusApp = focus ? catalogEntry(focus)?.app : undefined
  const [editing, setEditing] = useState<ProfileId>(focusApp ?? active.profile.id)
  const [keysOpen, setKeysOpen] = useState<string | null>(focus ?? null)
  const [confirmReset, setConfirmReset] = useState(false)
  const profile = profileById(editing)
  const version = versionFor(profile.app, prefs, foreground)
  const row = rowIds(prefs, editing).flatMap((id) => {
    const entry = catalogEntry(id)
    return entry ? [entry] : []
  })
  const offer = candidates(prefs, editing)
  const now = foreground === null ? 'not connected' : foreground.app ? appName(foreground.app) : 'no known app'

  const choose = (selection: 'auto' | ProfileId) => {
    onChange(setSelection(prefs, selection))
    if (selection !== 'auto') setEditing(selection)
  }

  return (
    <div className="sheet-backdrop" onClick={onClose}>
      <section className="sheet row-sheet" role="dialog" aria-modal="true" aria-label="Actions row" onClick={(e) => e.stopPropagation()}>
        <header className="sheet-header">
          <h2>Actions row</h2>
          <button type="button" className="text-button" onClick={onClose}>
            Done
          </button>
        </header>

        <label className="toggle">
          <span>
            Show the row
            <small>A few actions for the app in front on the PC, above the bottom bar.</small>
          </span>
          <input type="checkbox" checked={prefs.row} onChange={(e) => onChange(setRowVisible(prefs, e.target.checked))} />
        </label>

        <h3 className="sheet-section">Profile</h3>
        <div className="profile-options" role="radiogroup" aria-label="Profile">
          <ProfileOption checked={!active.locked} title="Automatic" note={`Follows the app in front on the PC · now: ${now}`} onSelect={() => choose('auto')} />
          {PROFILES.map((p) => (
            <ProfileOption key={p.id} checked={active.locked && active.profile.id === p.id} title={p.name} note={p.app ? 'Locked: stays until you pick Automatic' : 'Locked: general actions only'} onSelect={() => choose(p.id)} />
          ))}
        </div>
        {active.locked && active.profile.app && (
          <p className="sheet-note">
            The row stays on {active.profile.name}, but its {appName(active.profile.app)} actions still run only while {appName(active.profile.app)} is in front
            on the PC.
          </p>
        )}

        <h3 className="sheet-section">Buttons</h3>
        <div className="segmented edit-profiles" role="radiogroup" aria-label="Profile to edit">
          {PROFILES.map((p) => (
            <button
              key={p.id}
              type="button"
              role="radio"
              aria-checked={p.id === editing}
              onClick={() => {
                setEditing(p.id)
                setKeysOpen(null)
                setConfirmReset(false)
              }}
            >
              {SHORT_NAMES[p.id]}
            </button>
          ))}
        </div>

        <ol className="row-list" aria-label={`${profile.name} row`}>
          {row.map((entry, index) => {
            const keys = keysFor(entry, prefs, version)
            return (
              <li key={entry.id}>
                <div className="row-list-item">
                  <span className="row-list-name">
                    {entry.label}
                    <small data-missing={keys === null || undefined}>{keys ? shortcutHint(keys) ?? 'Media key' : 'Needs a key'}</small>
                  </span>
                  {entry.configurable && (
                    <button type="button" className="mini-button" aria-expanded={keysOpen === entry.id} onClick={() => setKeysOpen(keysOpen === entry.id ? null : entry.id)}>
                      Key
                    </button>
                  )}
                  <button type="button" className="mini-button" aria-label={`Move ${entry.label} left`} disabled={index === 0} onClick={() => onChange(moveItem(prefs, editing, entry.id, -1))}>
                    ↑
                  </button>
                  <button type="button" className="mini-button" aria-label={`Move ${entry.label} right`} disabled={index === row.length - 1} onClick={() => onChange(moveItem(prefs, editing, entry.id, 1))}>
                    ↓
                  </button>
                  <button type="button" className="mini-button remove" aria-label={`Remove ${entry.label}`} onClick={() => onChange(removeItem(prefs, editing, entry.id))}>
                    −
                  </button>
                </div>
                {keysOpen === entry.id && (
                  <KeysEditor
                    key={entry.id}
                    entry={entry}
                    current={prefs.keys[entry.id] ?? null}
                    version={version}
                    onSave={(action) => {
                      onChange(setKeys(prefs, entry.id, action))
                      setKeysOpen(null)
                    }}
                  />
                )}
              </li>
            )
          })}
          {row.length === 0 && <li className="sheet-note">No buttons yet: add some below.</li>}
        </ol>

        {offer.app.length > 0 && <AddGroup title={`Add ${profile.name} actions`} entries={offer.app} onAdd={(id) => onChange(addItem(prefs, editing, id))} />}
        <AddGroup title="Add general actions" entries={offer.general} onAdd={(id) => onChange(addItem(prefs, editing, id))} />

        {confirmReset ? (
          <button
            type="button"
            className="danger-button"
            onClick={() => {
              onChange(resetProfile(prefs, editing))
              setConfirmReset(false)
              setKeysOpen(null)
            }}
          >
            Tap again to reset {profile.name}
          </button>
        ) : (
          <button type="button" className="danger-button subtle" onClick={() => setConfirmReset(true)}>
            Reset {profile.name} to its defaults
          </button>
        )}
        <p className="sheet-note">Kept on this iPhone. The PC checks every action, and runs an app’s actions only while that app is in front.</p>
      </section>
    </div>
  )
}

function ProfileOption({ checked, title, note, onSelect }: { checked: boolean; title: string; note: string; onSelect: () => void }) {
  return (
    <button type="button" role="radio" aria-checked={checked} className="profile-option" onClick={onSelect}>
      <span className="profile-option-mark" aria-hidden="true" />
      <span>
        {title}
        <small>{note}</small>
      </span>
    </button>
  )
}

function AddGroup({ title, entries, onAdd }: { title: string; entries: CatalogEntry[]; onAdd: (id: string) => void }) {
  if (entries.length === 0) return null
  return (
    <div className="add-group">
      <h4>{title}</h4>
      <div className="add-chips">
        {entries.map((entry) => (
          <button key={entry.id} type="button" className="add-chip" aria-label={`Add ${entry.label}`} onClick={() => onAdd(entry.id)}>
            + {entry.short ?? entry.label}
          </button>
        ))}
      </div>
    </div>
  )
}

/** Keys the editor offers: everything a key action can press except modifiers alone and media keys. */
const EDITOR_KEYS: readonly KeyName[] = KEY_NAMES.filter((k) => !k.startsWith('Media') && !k.startsWith('Audio'))
const EDITOR_MODIFIERS: readonly Modifier[] = ['ctrl', 'alt', 'shift']

/**
 * The user's own key for a configurable action (M1.5): the key they mapped in the app. One chord of
 * modifiers and a key; saved like any action and validated again by the PC.
 */
function KeysEditor({ entry, current, version, onSave }: { entry: CatalogEntry; current: ActionDefinition | null; version: number | undefined; onSave: (action: ActionDefinition | null) => void }) {
  const chord = current?.chords[0] ?? []
  const [mods, setMods] = useState<Modifier[]>(chord.filter(isModifier))
  const [key, setKey] = useState<KeyName | ''>(chord.find((k): k is KeyName => !isModifier(k)) ?? '')
  const preview = key ? shortcutHint({ kind: 'keys', chords: [[...orderModifiers(mods), key]] }) : null
  const fallback = entry.action && entry.since !== undefined ? `${shortcutHint(entry.action)} from ${appName(entry.app!)} ${entry.since}` : entry.action ? shortcutHint(entry.action) : null
  const usesDefault = entry.since === undefined || (version !== undefined && version >= entry.since)

  return (
    <div className="keys-editor">
      {entry.app === 'ableton' && (
        <p className="sheet-note">
          In Live, press Ctrl+K (Key Map Mode), click the control, press a key, then Ctrl+K again. Pick the same key here. With Live’s Computer MIDI
          Keyboard on (M), letter keys play notes instead.
        </p>
      )}
      <div className="keys-editor-row">
        {EDITOR_MODIFIERS.map((m) => (
          <button key={m} type="button" className="mini-button" aria-pressed={mods.includes(m)} onClick={() => setMods(mods.includes(m) ? mods.filter((x) => x !== m) : [...mods, m])}>
            {m === 'ctrl' ? 'Ctrl' : m === 'alt' ? 'Alt' : 'Shift'}
          </button>
        ))}
        <select aria-label="Key" value={key} onChange={(e) => setKey(e.target.value as KeyName | '')}>
          <option value="">Key…</option>
          {EDITOR_KEYS.map((k) => (
            <option key={k} value={k}>
              {shortcutHint({ kind: 'keys', chords: [[k]] })}
            </option>
          ))}
        </select>
      </div>
      <div className="keys-editor-row">
        <button type="button" className="sheet-button primary" disabled={!key} onClick={() => key && onSave({ kind: 'keys', chords: [[...orderModifiers(mods), key]] })}>
          {preview ? `Use ${preview}` : 'Use this key'}
        </button>
        {current && (
          <button type="button" className="sheet-button" onClick={() => onSave(null)}>
            {fallback && usesDefault ? `Back to ${shortcutHint(entry.action!)}` : 'Clear'}
          </button>
        )}
      </div>
      {fallback && <p className="sheet-note">Default: {fallback}{usesDefault ? '' : ' (not in this version: set your own)'}.</p>}
    </div>
  )
}
