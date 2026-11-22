import { describe, expect, it } from 'vitest'
import { CATALOG, generalEntries } from './actions'
import type { ConnectionSnapshot, ConnectionStatus } from './connection'
import { homeScreenFirst, usesDns, usesLocalName } from './environment'
import { ACTION_LABELS, HOME_SCREEN_STEPS, connectionCard } from './connectionView'
import type { PairingRefusal } from './protocol'
import { MORE_PAGES, actionsUnavailable, quickActions, shortcutHint } from './keyboardUi'
import { DEFAULT_SETTINGS, sanitize } from './settings'
import { BLIP_ATTEMPTS, phase, statusLabel, tone } from './statusTone'

const snapshot = (status: ConnectionStatus, extra: Partial<ConnectionSnapshot> = {}): ConnectionSnapshot => ({
  status,
  paired: true,
  knownHost: 'DESKTOP-1',
  latency: null,
  keyboardRefusal: null,
  pairing: null,
  stops: 0,
  foreground: null,
  heldPairing: false,
  ...extra,
})
const retrying = (attempt: number, lost: boolean, timedOut = false): ConnectionStatus => ({ kind: 'reconnecting', attempt, retryInMs: 500, lost, timedOut })

describe('the connection phase and status label (M1.4)', () => {
  it('tells a blip after a working session from a start that can’t connect', () => {
    expect(statusLabel(snapshot(retrying(BLIP_ATTEMPTS, true)))).toBe('Reconnecting…')
    expect(statusLabel(snapshot(retrying(BLIP_ATTEMPTS, false)))).toBe('Connecting…')
    expect(statusLabel(snapshot(retrying(BLIP_ATTEMPTS + 1, true)))).toBe('Can’t reach PC')
    expect(statusLabel(snapshot(retrying(BLIP_ATTEMPTS + 1, false)))).toBe('Can’t reach PC')
  })

  it('calls a try that got no answer at all unreachable at once', () => {
    expect(phase(retrying(1, false, true))).toBe('unreachable')
    expect(phase(retrying(1, true, true))).toBe('unreachable')
    expect(tone(retrying(1, false, true))).toBe('bad')
    expect(tone(retrying(1, true))).toBe('busy')
  })

  it('shows red only for what went wrong, gray while simply not paired', () => {
    expect(tone({ kind: 'stopped', reason: 'not_paired' })).toBe('idle')
    expect(tone({ kind: 'stopped', reason: 'pairing_requested' })).toBe('idle')
    expect(tone({ kind: 'stopped', reason: 'revoked' })).toBe('bad')
    expect(tone({ kind: 'stopped', reason: 'code_invalid', refusal: 'expired' })).toBe('bad')
  })

  it('offers the DNS advice only when the page was reached by name', () => {
    expect(usesDns('pc-example.dynv6.net')).toBe(true)
    expect(usesDns('192.168.1.21')).toBe(false)
    expect(usesDns('127.0.0.1')).toBe(false)
    expect(usesDns('localhost')).toBe(false)
    expect(usesDns('[fe80::1]')).toBe(false)
  })

  it('guides only an iPhone or iPad in a browser over HTTPS to the Home Screen app first (M1.9)', () => {
    const SAFARI = 'Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1'
    const IPAD = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15'
    expect(homeScreenFirst('https:', SAFARI, 5, false)).toBe(true)
    expect(homeScreenFirst('https:', IPAD, 5, false)).toBe(true)
    expect(homeScreenFirst('https:', SAFARI, 5, true)).toBe(false) // Already the Home Screen app.
    expect(homeScreenFirst('http:', SAFARI, 5, false)).toBe(false) // The development transport.
    expect(homeScreenFirst('https:', 'Mozilla/5.0 (Linux; Android 16; Pixel 10) Chrome/140.0 Mobile', 5, false)).toBe(false)
    expect(homeScreenFirst('https:', IPAD, 0, false)).toBe(false) // A Mac.
  })

  it('the Home Screen card gives short steps, keeps Safari as a choice, and says when a scanned code is still unused', () => {
    const held = connectionCard(snapshot({ kind: 'stopped', reason: 'add_to_home_screen' }, { paired: false, heldPairing: true }))!
    expect(held.title).toBe('Add Companion to your Home Screen')
    expect(held.steps).toEqual(HOME_SCREEN_STEPS)
    expect(held.steps!.length).toBeLessThanOrEqual(3)
    expect(held.actions).toEqual(['use-browser'])
    expect(ACTION_LABELS['use-browser']).toBe('Use in Safari instead')
    expect(held.text).toContain('hasn’t been used')
    expect(held.pair).toBeUndefined() // No pairing from this card: Safari isn't paired unless chosen.

    const plain = connectionCard(snapshot({ kind: 'stopped', reason: 'add_to_home_screen' }, { paired: false }))!
    expect(plain.text).not.toContain('scanned')
    // No promise that Safari's pairing or settings carry over to the Home Screen app.
    expect([held.text, plain.text, ...HOME_SCREEN_STEPS].join(' ')).not.toMatch(/reconnect|carry over|automatically/i)
  })

  it('treats a .local name as found on the Wi-Fi, with no DNS advice (Local HTTPS, M1.9)', () => {
    expect(usesDns('companion-k7m2xq.local')).toBe(false)
    expect(usesLocalName('companion-k7m2xq.local')).toBe(true)
    expect(usesLocalName('pc-example.dynv6.net')).toBe(false)
    expect(usesLocalName('companion.local.example.com')).toBe(false)
    expect(usesLocalName('192.168.1.21')).toBe(false)
  })

  it('names the states that need pairing or that someone else caused', () => {
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'revoked' }))).toBe('Access revoked')
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'auth_failed' }))).toBe('Pairing required')
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'replaced' }))).toBe('Another device has control')
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'not_paired' }))).toBe('Not paired')
    expect(statusLabel(snapshot({ kind: 'stopped', reason: 'pairing_unreachable' }))).toBe('Can’t reach PC')
    expect(statusLabel(snapshot({ kind: 'connecting' }, { pairing: 'code' }))).toBe('Pairing…')
    expect(statusLabel(snapshot({ kind: 'ready', hostName: 'DESKTOP-1', secure: true, features: [] }))).toBe('Connected · DESKTOP-1')
  })
})

describe('the card over the touchpad (M1.4)', () => {
  it('stays out of the way while the touchpad works or the app is hidden', () => {
    expect(connectionCard(snapshot({ kind: 'ready', hostName: 'DESKTOP-1', secure: true, features: [] }))).toBeNull()
    expect(connectionCard(snapshot({ kind: 'suspended' }))).toBeNull()
  })

  it('connects quietly, with no explanation to read', () => {
    expect(connectionCard(snapshot({ kind: 'connecting' }))).toEqual({ title: 'Connecting to DESKTOP-1…', busy: true, actions: [] })
    expect(connectionCard(snapshot(retrying(1, true)))).toEqual({ title: 'Reconnecting…', busy: true, actions: [] })
  })

  it('when the PC can’t be reached, offers Try again, Pair again and the checklist, and keeps trying', () => {
    const card = connectionCard(snapshot(retrying(1, false, true)))!
    expect(card.title).toBe('Can’t reach DESKTOP-1')
    expect(card.actions).toEqual(['retry', 'pair-again'])
    expect(card.help).toBe(true)
    expect(card.busy).toBeUndefined()
    expect(ACTION_LABELS[card.actions[0]!]).toBe('Try again')
  })

  it('says why a code was refused and what to do on the PC', () => {
    const card = (refusal: PairingRefusal, reason: 'code_invalid' | 'pairing_invalid' = 'code_invalid') => connectionCard(snapshot({ kind: 'stopped', reason, refusal }, { paired: false }))!
    expect(card('expired').title).toBe('This code has expired')
    expect(card('expired').text).toContain('Get a new code in the Companion window')
    expect(card('used').title).toBe('This code was already used')
    expect(card('replaced', 'pairing_invalid').title).toBe('That’s an older QR code')
    expect(card('withdrawn').title).toBe('Too many wrong codes')
    expect(card('no_code').text).toContain('Get a new code in the Companion window')
    expect(card('wrong_code').title).toBe('That code doesn’t match')
    // Only a mistyped code is worth correcting; the rest need a new code.
    expect(card('wrong_code').pair).toEqual({ start: 'code', checking: null, clearCode: false })
    expect(card('expired').pair?.clearCode).toBe(true)
    expect(card('replaced', 'pairing_invalid').pair?.start).toBe('choose')
  })

  it('falls back to a general answer when an older PC doesn’t say why', () => {
    expect(connectionCard(snapshot({ kind: 'stopped', reason: 'code_invalid' }, { paired: false }))!.title).toBe('That code didn’t work')
    expect(connectionCard(snapshot({ kind: 'stopped', reason: 'pairing_invalid' }, { paired: false }))!.pair?.clearCode).toBe(false)
  })

  it('shows the check in place while a code is checked, with Cancel', () => {
    const card = connectionCard(snapshot({ kind: 'connecting' }, { pairing: 'code' }))!
    expect(card.title).toBe('Checking the code…')
    expect(card.pair).toEqual({ start: 'code', checking: 'code', clearCode: false })
    expect(card.actions).toEqual(['cancel-pairing'])
    expect(connectionCard(snapshot({ kind: 'awaiting_approval', code: '482913' }, { pairing: 'qr' }))).toMatchObject({ code: '482913', actions: ['cancel-pairing'] })
  })

  it('offers the current pairing back while pairing again, but not when there is none', () => {
    expect(connectionCard(snapshot({ kind: 'stopped', reason: 'pairing_requested' }))!.actions).toEqual(['keep-pairing'])
    expect(connectionCard(snapshot({ kind: 'stopped', reason: 'not_paired' }, { paired: false }))!.actions).toEqual([])
  })

  it('tells a pairing that never reached the PC from one that was interrupted', () => {
    const unreachable = connectionCard(snapshot({ kind: 'stopped', reason: 'pairing_unreachable' }, { paired: false }))!
    expect(unreachable.text).toContain('wasn’t used')
    expect(unreachable.help).toBe(true)
    expect(connectionCard(snapshot({ kind: 'stopped', reason: 'pairing_interrupted' }, { paired: false }))!.text).toContain('Get a new code')
  })

  it('never names a key of the developer console: the Companion app on the PC has buttons, not P and Y (M1.8)', () => {
    const cards = [
      connectionCard(snapshot({ kind: 'awaiting_approval', code: '482913' }, { pairing: 'code' }))!,
      ...(['not_paired', 'pairing_requested', 'pairing_invalid', 'code_invalid', 'pairing_denied', 'pairing_timeout', 'pairing_unreachable', 'pairing_interrupted', 'auth_failed', 'revoked'] as const).map(
        (reason) => connectionCard(snapshot({ kind: 'stopped', reason }, { paired: false }))!,
      ),
      ...(['expired', 'used', 'replaced', 'wrong_code', 'withdrawn', 'no_code'] as const).map((refusal) => connectionCard(snapshot({ kind: 'stopped', reason: 'code_invalid', refusal }, { paired: false }))!),
    ]
    for (const card of cards) expect(`${card.title} ${card.text ?? ''}`).not.toMatch(/\bpress(es|ed)? [A-Z]\b/i)
    expect(cards[0]!.text).toContain('approve the request there')
  })

  it('names revocation, and every stop reason has a card', () => {
    expect(connectionCard(snapshot({ kind: 'stopped', reason: 'revoked' }, { paired: false }))!.title).toBe('Access revoked')
    const reasons = ['not_paired', 'pairing_requested', 'pairing_invalid', 'code_invalid', 'pairing_denied', 'pairing_timeout', 'pairing_unreachable', 'pairing_interrupted', 'auth_failed', 'revoked', 'replaced', 'unsupported_version', 'protocol_error', 'feature_unavailable'] as const
    for (const reason of reasons) {
      const card = connectionCard(snapshot({ kind: 'stopped', reason }))!
      expect(card.title.length).toBeGreaterThan(0)
      expect(card.text?.length ?? 0).toBeLessThan(120) // One short line, not a paragraph.
    }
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

  it('show the keys a quick action presses on the PC, so Copy reads as a PC action (M1.4)', () => {
    const hints = quickActions().items.map((item) => (item.kind === 'action' && item.action ? shortcutHint(item.action) : null))
    expect(hints).toEqual(['Ctrl+C', 'Ctrl+V', 'Ctrl+Z', 'Ctrl+A', 'Alt+Tab', 'Win+D'])
    expect(shortcutHint({ kind: 'keys', chords: [['MediaPlayPause']] })).toBeNull()
    expect(shortcutHint({ kind: 'keys', chords: [['ctrl', 'Backquote']] })).toBe('Ctrl+`')
    expect(shortcutHint({ kind: 'keys', chords: [['ctrl', 'shift', 'KeyP']] })).toBe('Ctrl+Shift+P')
    expect(shortcutHint({ kind: 'keys', chords: [['ctrl', 'KeyK'], ['ctrl', 'KeyS']] })).toBe('Ctrl+K, Ctrl+S')
    expect(shortcutHint({ kind: 'keys', chords: [['win']] })).toBe('Win')
  })

  it('the library stays complete next to the quick page', () => {
    const library = MORE_PAGES.flatMap((page) => page.items.flatMap((item) => (item.kind === 'action' ? [item.entry.id] : [])))
    expect(library.sort()).toEqual(generalEntries().map((entry) => entry.id).sort())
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

  it('keep Screen Preview Auto Refresh at once a second unless 2 or 4 a second was chosen (M2.1)', () => {
    expect(DEFAULT_SETTINGS.screenAutoRate).toBe(1)
    for (const rate of [1, 2, 4] as const) expect(sanitize({ screenAutoRate: rate }).screenAutoRate).toBe(rate)
    for (const wrong of [0, 3, 5, 10, '4', null, -1, 4.5]) expect(sanitize({ screenAutoRate: wrong }).screenAutoRate).toBe(1)
  })
})
