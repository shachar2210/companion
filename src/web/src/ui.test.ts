import { describe, expect, it } from 'vitest'
import { CATALOG } from './actions'
import type { ConnectionSnapshot, ConnectionStatus } from './connection'
import { MORE_PAGES, actionsUnavailable, quickActions } from './keyboardUi'
import { DEFAULT_SETTINGS, sanitize } from './settings'
import { BLIP_ATTEMPTS, statusLabel } from './statusTone'

const snapshot = (status: ConnectionStatus): ConnectionSnapshot => ({ status, paired: true, knownHost: 'DESKTOP-1', latency: null, keyboardRefusal: null })

describe('the status label (M1.3)', () => {
  it('says the same as the card over the touchpad: a blip first, then that the PC is unavailable', () => {
    expect(statusLabel(snapshot({ kind: 'reconnecting', attempt: BLIP_ATTEMPTS, retryInMs: 500 }))).toBe('Reconnecting…')
    expect(statusLabel(snapshot({ kind: 'reconnecting', attempt: BLIP_ATTEMPTS + 1, retryInMs: 1000 }))).toBe('PC unavailable')
  })

  it('names the states that need pairing or that someone else caused', () => {
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'revoked' }))).toBe('Access revoked')
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'auth_failed' }))).toBe('Pairing required')
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'replaced' }))).toBe('Another device has control')
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'not_paired' }))).toBe('Not connected')
    expect(statusLabel(snapshot({ kind: 'ready', hostName: 'DESKTOP-1', secure: true, features: [] }))).toBe('Connected · DESKTOP-1')
  })
})

describe('actions (M1.3)', () => {
  it('quick actions are everyday catalog shortcuts with short labels, kept as data for app-specific sets later', () => {
    const quick = quickActions()
    expect(quick.items.map((item) => item.label)).toEqual(['Copy', 'Paste', 'Undo', 'Select all', 'Switch app', 'Desktop'])
    for (const item of quick.items) {
      expect(item.kind).toBe('action')
      if (item.kind === 'action') expect(CATALOG.map((entry) => entry.id)).toContain(item.entry.id)
    }
    expect(quickActions({ app: 'Code.exe' })).toEqual(quick) // One default set until the PC reports the app.
  })

  it('the library stays complete next to the quick page', () => {
    const library = MORE_PAGES.flatMap((page) => page.items.flatMap((item) => (item.kind === 'action' ? [item.entry.id] : [])))
    expect(library.sort()).toEqual(CATALOG.map((entry) => entry.id).sort())
  })

  it('say why they can’t run', () => {
    expect(actionsUnavailable('ready')).toBeNull()
    expect(actionsUnavailable('needs-https')).toContain('HTTPS')
    expect(actionsUnavailable('disconnected')).toContain('Not connected')
  })
})

describe('settings (M1.3)', () => {
  it('put the mouse buttons in the dock and keep latency out of the status bar by default', () => {
    expect(DEFAULT_SETTINGS.mouseButtons).toBe('compact')
    expect(DEFAULT_SETTINGS.latencyInStatusBar).toBe(false)
  })

  it('do not carry over the old latency setting, which was on by default', () => {
    expect(sanitize({ showLatency: true }).latencyInStatusBar).toBe(false)
    expect(sanitize({ latencyInStatusBar: true }).latencyInStatusBar).toBe(true)
  })

  it('accept the three mouse button choices and nothing else', () => {
    for (const choice of ['compact', 'large', 'hidden'] as const) expect(sanitize({ mouseButtons: choice }).mouseButtons).toBe(choice)
    expect(sanitize({ mouseButtons: 'floating' }).mouseButtons).toBe('compact')
  })
})
