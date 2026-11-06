// The action system's phone side (M1.2): the built-in catalog of typed actions, shared with the host's
// tests (src/shared/actions/catalog-v1.json). The phone sends an entry's definition in action.run and
// the host validates it like any other, so the catalog grants nothing; it only names and groups
// shortcuts for the UI.
//
// M1.5: app actions. An entry with `app` runs only while that app is in front on the PC (action.run
// `app`, checked by the PC at the moment it presses). A `configurable` entry may take the user's own
// keys; one without a default (`action` null) needs them before it can run.

import catalog from '../../shared/actions/catalog-v1.json'
import { isAction, type ActionDefinition } from './keys'
import { isAppId, type AppId } from './protocol'

export interface CatalogGroup {
  id: string
  label: string
}

export interface CatalogEntry {
  id: string
  /** The full name (VoiceOver, lists). */
  label: string
  /** The button label where the full name doesn't fit. */
  short?: string
  group: string
  /** Runs only while this app is in front on the PC. */
  app?: AppId
  /** The default keys; null when there is none and the user must set them. */
  action: ActionDefinition | null
  /** The user may set the keys (their own mapping in the app). */
  configurable: boolean
  /** From this app version on, `action` is the app's documented default; older versions need the user's keys. */
  since?: number
}

export const CATALOG_GROUPS: readonly CatalogGroup[] = catalog.groups

interface RawEntry {
  id: string
  label: string
  short?: string
  group: string
  app?: string
  action: unknown
  configurable?: boolean
  since?: number
}

/**
 * The built-in actions. An entry the host would refuse (an invalid action, an unknown app) is left out
 * rather than offered; so is one without keys that the user can't set either.
 */
export const CATALOG: readonly CatalogEntry[] = (catalog.actions as RawEntry[]).flatMap((entry): CatalogEntry[] => {
  const configurable = entry.configurable === true
  const action = isAction(entry.action) ? entry.action : null
  if (action === null && !(configurable && entry.action === null)) return []
  if (entry.app !== undefined && !isAppId(entry.app)) return []
  return [
    {
      id: entry.id,
      label: entry.label,
      ...(entry.short !== undefined && { short: entry.short }),
      group: entry.group,
      ...(entry.app !== undefined && { app: entry.app }),
      action,
      configurable,
      ...(typeof entry.since === 'number' && { since: entry.since }),
    },
  ]
})

export function catalogEntry(id: string): CatalogEntry | undefined {
  return CATALOG.find((entry) => entry.id === id)
}

export function catalogGroup(group: string): CatalogEntry[] {
  return CATALOG.filter((entry) => entry.group === group)
}

/** The general actions (no app): the library pages and every profile can use them. */
export function generalEntries(): CatalogEntry[] {
  return CATALOG.filter((entry) => entry.app === undefined)
}

/** One app's actions, in catalog order. */
export function appEntries(app: AppId): CatalogEntry[] {
  return CATALOG.filter((entry) => entry.app === app)
}
