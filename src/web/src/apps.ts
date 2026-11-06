// The apps the PC can tell are in front (M1.5), with their names, from the shared profiles file.

import profiles from '../../shared/actions/profiles-v1.json'
import { APP_IDS, type AppId } from './protocol'

const NAMES: Readonly<Record<string, string>> = Object.fromEntries(profiles.apps.map((app) => [app.id, app.name]))

/** The app's name for people ("Ableton Live"); every known app has one (ui tests). */
export function appName(app: AppId): string {
  return NAMES[app] ?? app
}

/** Known app ids, in the order the PC lists them. */
export const KNOWN_APPS: readonly AppId[] = APP_IDS

/** What the PC said is in front: a known app (Live with its major version), or none. Null while there is no such information. */
export interface Foreground {
  app: AppId | null
  version?: number
}
