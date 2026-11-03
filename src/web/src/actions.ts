// The action system's phone side (M1.2): the built-in catalog of typed actions, shared with the host's
// tests (src/shared/actions/catalog-v1.json). The phone sends an entry's definition in action.run and
// the host validates it like any other, so the catalog grants nothing; it only names and groups
// shortcuts for the UI. User-defined actions and gesture triggers come later (docs/m1-plan.md §6.3).

import catalog from '../../shared/actions/catalog-v1.json'
import { isAction, type ActionDefinition } from './keys'

export interface CatalogGroup {
  id: string
  label: string
}

export interface CatalogEntry {
  id: string
  label: string
  group: string
  action: ActionDefinition
}

export const CATALOG_GROUPS: readonly CatalogGroup[] = catalog.groups

/** The built-in actions. An entry the host would refuse is left out rather than offered. */
export const CATALOG: readonly CatalogEntry[] = catalog.actions.flatMap((entry): CatalogEntry[] => (isAction(entry.action) ? [{ ...entry, action: entry.action }] : []))

export function catalogEntry(id: string): CatalogEntry | undefined {
  return CATALOG.find((entry) => entry.id === id)
}

export function catalogGroup(group: string): CatalogEntry[] {
  return CATALOG.filter((entry) => entry.group === group)
}
