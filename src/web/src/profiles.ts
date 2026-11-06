// Contextual profiles (M1.5): the action row above the dock follows the app in front on the PC, or a
// profile the user picked and locked. Kept apart from React so every rule is tested.
//
// - A profile is data: a name, the app it belongs to (none for General) and a default row of catalog
//   ids (src/shared/actions/profiles-v1.json). Buttons are views of catalog actions; the action is
//   what runs, and the PC validates it again (and checks its app).
// - The user's changes live on this phone only (localStorage), per profile: the row's order and
//   contents, the keys of configurable actions, whether the row shows, auto or a locked profile.
//   Nothing here is sent to the PC except the action being run.
// - Later (floating buttons, layouts, more apps) these become more data, not new rules.

import profilesJson from '../../shared/actions/profiles-v1.json'
import { appEntries, catalogEntry, generalEntries, type CatalogEntry } from './actions'
import { appName, type Foreground } from './apps'
import { actionItem, shortLabel, type ActionSet } from './keyboardUi'
import { isAction, type ActionDefinition } from './keys'
import { isAppId, type AppId } from './protocol'

export type ProfileId = 'general' | AppId

export interface Profile {
  id: ProfileId
  name: string
  /** The app whose actions it holds; null for General. */
  app: AppId | null
  /** The row a new user sees. */
  defaults: readonly string[]
}

/** The most buttons a row holds; more scroll sideways. */
export const ROW_LIMIT: number = profilesJson.rowLimit

export const PROFILES: readonly Profile[] = profilesJson.profiles.map((p) => ({
  id: p.id as ProfileId,
  name: p.name,
  app: p.app === null ? null : (p.app as AppId),
  defaults: p.row,
}))

export function isProfileId(value: unknown): value is ProfileId {
  return PROFILES.some((p) => p.id === value)
}

export function profileById(id: ProfileId): Profile {
  return PROFILES.find((p) => p.id === id) ?? PROFILES[0]!
}

export interface WorkspacePrefs {
  /** The action row shows above the dock. */
  row: boolean
  /** 'auto' follows the app in front; a profile id is the user's choice, kept until they pick auto again. */
  selection: 'auto' | ProfileId
  /** Rows the user changed, by profile; a profile not listed shows its defaults. */
  rows: Partial<Record<ProfileId, readonly string[]>>
  /** The user's own keys for configurable actions, by action id. */
  keys: Readonly<Record<string, ActionDefinition>>
  /** The last major version seen per app (Ableton Live), for its keys while it isn't in front. */
  versions: Partial<Record<AppId, number>>
}

export const DEFAULT_PREFS: WorkspacePrefs = { row: true, selection: 'auto', rows: {}, keys: {}, versions: {} }

const KEY = 'companion.workspace.v1'

/** Whether a catalog action may sit in a profile's row: its own app's, or a general one. Never another app's. */
export function allowedIn(profile: Profile, entry: CatalogEntry): boolean {
  return entry.app === undefined || entry.app === profile.app
}

/** Cleans stored preferences: unknown fields dropped, invalid ids and keys skipped, rows capped. Never throws. */
export function sanitizePrefs(value: unknown): WorkspacePrefs {
  const v = (typeof value === 'object' && value !== null ? value : {}) as Record<string, unknown>
  const rows: Partial<Record<ProfileId, readonly string[]>> = {}
  if (typeof v.rows === 'object' && v.rows !== null) {
    for (const [id, ids] of Object.entries(v.rows as Record<string, unknown>)) {
      if (!isProfileId(id) || !Array.isArray(ids)) continue
      rows[id] = cleanRow(profileById(id), ids)
    }
  }
  const keys: Record<string, ActionDefinition> = {}
  if (typeof v.keys === 'object' && v.keys !== null) {
    for (const [id, action] of Object.entries(v.keys as Record<string, unknown>)) {
      if (catalogEntry(id)?.configurable && isAction(action)) keys[id] = action
    }
  }
  const versions: Partial<Record<AppId, number>> = {}
  if (typeof v.versions === 'object' && v.versions !== null) {
    for (const [app, version] of Object.entries(v.versions as Record<string, unknown>)) {
      if (isAppId(app) && typeof version === 'number' && Number.isInteger(version) && version > 0 && version < 1000) versions[app] = version
    }
  }
  return {
    row: typeof v.row === 'boolean' ? v.row : DEFAULT_PREFS.row,
    selection: v.selection === 'auto' || isProfileId(v.selection) ? (v.selection as WorkspacePrefs['selection']) : 'auto',
    rows,
    keys,
    versions,
  }
}

function cleanRow(profile: Profile, ids: readonly unknown[]): string[] {
  const out: string[] = []
  for (const id of ids) {
    if (typeof id !== 'string' || out.includes(id) || out.length >= ROW_LIMIT) continue
    const entry = catalogEntry(id)
    if (entry && allowedIn(profile, entry)) out.push(id)
  }
  return out
}

export function loadPrefs(storage: Pick<Storage, 'getItem'> | null = safeStorage()): WorkspacePrefs {
  try {
    const raw = storage?.getItem(KEY)
    return raw ? sanitizePrefs(JSON.parse(raw)) : DEFAULT_PREFS
  } catch {
    return DEFAULT_PREFS
  }
}

export function savePrefs(prefs: WorkspacePrefs, storage: Pick<Storage, 'setItem'> | null = safeStorage()): void {
  try {
    storage?.setItem(KEY, JSON.stringify(prefs))
  } catch {
    // Not kept; it still applies until the app closes.
  }
}

function safeStorage(): Storage | null {
  try {
    return globalThis.localStorage ?? null
  } catch {
    return null
  }
}

export interface ActiveProfile {
  profile: Profile
  /** Picked by hand and kept, rather than following the PC. */
  locked: boolean
  /** The known app in front, as the PC last said; null for none or no information. */
  inFront: AppId | null
  /** The profile belongs to an app that isn't in front: its app actions would be refused, so the row says so. */
  away: boolean
}

/**
 * The profile the row shows. Automatic: the app in front, or General for anything else (and while the
 * PC hasn't said). Locked: the user's choice, whatever is in front; its app actions still run only while
 * its app is in front (the PC checks), so a locked row never sends a shortcut to another app.
 */
export function activeProfile(prefs: WorkspacePrefs, foreground: Foreground | null): ActiveProfile {
  const inFront = foreground?.app ?? null
  const locked = prefs.selection !== 'auto'
  const profile = locked ? profileById(prefs.selection as ProfileId) : inFront ? profileById(inFront) : profileById('general')
  return { profile, locked, inFront, away: profile.app !== null && profile.app !== inFront }
}

/** The app's version for its keys: what is in front now, else the last one seen. */
export function versionFor(app: AppId | null, prefs: WorkspacePrefs, foreground: Foreground | null): number | undefined {
  if (app === null) return undefined
  return foreground?.app === app && foreground.version !== undefined ? foreground.version : prefs.versions[app]
}

/**
 * The keys an action presses: the user's own for a configurable one, else its default when that applies
 * to this app version (`since`), else null (the user must set keys first). An unknown version doesn't
 * count as new enough: the default is used only where the app documents it.
 */
export function keysFor(entry: CatalogEntry, prefs: WorkspacePrefs, version: number | undefined): ActionDefinition | null {
  if (entry.configurable && prefs.keys[entry.id]) return prefs.keys[entry.id]!
  if (entry.since !== undefined && (version === undefined || version < entry.since)) return null
  return entry.action
}

export interface RowItem {
  id: string
  entry: CatalogEntry
  /** The button's label (short). */
  label: string
  /** What it presses; null while it needs the user's keys. */
  action: ActionDefinition | null
  /** For an app action: the app it is meant for. */
  app?: AppId
}

/** A profile's row ids: the user's, or the defaults. */
export function rowIds(prefs: WorkspacePrefs, id: ProfileId): readonly string[] {
  return prefs.rows[id] ?? cleanRow(profileById(id), profileById(id).defaults)
}

export function rowItems(prefs: WorkspacePrefs, id: ProfileId, version: number | undefined): RowItem[] {
  return rowIds(prefs, id).flatMap((actionId): RowItem[] => {
    const entry = catalogEntry(actionId)
    if (!entry) return []
    return [{ id: actionId, entry, label: shortLabel(entry), action: keysFor(entry, prefs, version), ...(entry.app !== undefined && { app: entry.app }) }]
  })
}

/** Actions the user can add to a profile's row: its app's first, then general ones; none already in it. */
export function candidates(prefs: WorkspacePrefs, id: ProfileId): { app: CatalogEntry[]; general: CatalogEntry[] } {
  const profile = profileById(id)
  const taken = new Set(rowIds(prefs, id))
  return {
    app: profile.app ? appEntries(profile.app).filter((e) => !taken.has(e.id)) : [],
    general: generalEntries().filter((e) => !taken.has(e.id)),
  }
}

/** The Actions panel's first page for a profile: all of its app's actions, or General's quick ones. */
export function profilePage(prefs: WorkspacePrefs, profile: Profile, version: number | undefined): ActionSet | null {
  if (profile.app === null) return null
  return { id: 'app', label: appName(profile.app), items: appEntries(profile.app).map((entry) => actionItem(entry, keysFor(entry, prefs, version))) }
}

// Changes: each returns new preferences (the caller saves them), or the same object when nothing changed.

function withRow(prefs: WorkspacePrefs, id: ProfileId, row: readonly string[]): WorkspacePrefs {
  return { ...prefs, rows: { ...prefs.rows, [id]: cleanRow(profileById(id), row) } }
}

export function moveItem(prefs: WorkspacePrefs, id: ProfileId, actionId: string, by: -1 | 1): WorkspacePrefs {
  const row = [...rowIds(prefs, id)]
  const from = row.indexOf(actionId)
  const to = from + by
  if (from < 0 || to < 0 || to >= row.length) return prefs
  row.splice(from, 1)
  row.splice(to, 0, actionId)
  return withRow(prefs, id, row)
}

export function removeItem(prefs: WorkspacePrefs, id: ProfileId, actionId: string): WorkspacePrefs {
  const row = rowIds(prefs, id)
  return row.includes(actionId) ? withRow(prefs, id, row.filter((x) => x !== actionId)) : prefs
}

export function addItem(prefs: WorkspacePrefs, id: ProfileId, actionId: string): WorkspacePrefs {
  const row = rowIds(prefs, id)
  const entry = catalogEntry(actionId)
  if (!entry || !allowedIn(profileById(id), entry) || row.includes(actionId) || row.length >= ROW_LIMIT) return prefs
  return withRow(prefs, id, [...row, actionId])
}

/** The profile's default row again, and its app's actions back on their default keys. */
export function resetProfile(prefs: WorkspacePrefs, id: ProfileId): WorkspacePrefs {
  const app = profileById(id).app
  const rows = { ...prefs.rows }
  delete rows[id]
  const keys = Object.fromEntries(Object.entries(prefs.keys).filter(([actionId]) => app === null || catalogEntry(actionId)?.app !== app))
  return { ...prefs, rows, keys }
}

/** Sets (or with null, clears) the user's own keys for a configurable action. Anything else is ignored. */
export function setKeys(prefs: WorkspacePrefs, actionId: string, action: ActionDefinition | null): WorkspacePrefs {
  if (!catalogEntry(actionId)?.configurable || (action !== null && !isAction(action))) return prefs
  const keys = { ...prefs.keys }
  if (action === null) delete keys[actionId]
  else keys[actionId] = action
  return { ...prefs, keys }
}

export function setSelection(prefs: WorkspacePrefs, selection: 'auto' | ProfileId): WorkspacePrefs {
  return selection === prefs.selection || (selection !== 'auto' && !isProfileId(selection)) ? prefs : { ...prefs, selection }
}

export function setRowVisible(prefs: WorkspacePrefs, row: boolean): WorkspacePrefs {
  return row === prefs.row ? prefs : { ...prefs, row }
}

/** Remembers the major version of an app in front (Ableton Live), for its keys while it is in the background. */
export function rememberVersion(prefs: WorkspacePrefs, foreground: Foreground | null): WorkspacePrefs {
  const app = foreground?.app
  const version = foreground?.version
  if (!app || version === undefined || prefs.versions[app] === version) return prefs
  return { ...prefs, versions: { ...prefs.versions, [app]: version } }
}
