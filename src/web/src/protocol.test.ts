import { describe, expect, it } from 'vitest'
import fixtures from '../../shared/protocol/fixtures/protocol-v1.json'
import {
  BUTTONS_MAX,
  BUTTON_COLORS,
  BUTTON_ERRORS,
  BUTTON_ID_CHARS,
  BUTTON_IMAGE_PIXELS,
  BUTTON_KINDS,
  BUTTON_MAX_EMOJI_LENGTH,
  BUTTON_MAX_HINT_LENGTH,
  BUTTON_MAX_IMAGE_CHARS,
  BUTTON_MAX_LABEL_LENGTH,
  MEDIA_ACTIONS,
  MEDIA_ART_PIXELS,
  MEDIA_ERRORS,
  MEDIA_MAX_ART_CHARS,
  MEDIA_MAX_POSITION_MS,
  MEDIA_MAX_TEXT_LENGTH,
  MEDIA_STATUSES,
  POWER_ACTIONS,
  POWER_ERRORS,
  POWER_GRACE_SECONDS,
  CloseCode,
  MAX_POINTER_DELTA,
  MAX_SCROLL_DELTA,
  MAX_TRANSFER_ID_LENGTH,
  MAX_TRANSFER_PARTS,
  MAX_TRANSFER_TEXT_BYTES,
  MAX_TYPE_CHARS,
  MAX_PAIRING_CODE_ATTEMPTS,
  PAIRING_CODE_DIGITS,
  PAIRING_REFUSALS,
  PART_TEXT_BYTES,
  PHOTO_ERRORS,
  PHOTO_FORMATS,
  PHOTO_IDLE_TIMEOUT_MS,
  PHOTO_MAX_BATCH,
  PHOTO_MAX_BYTES,
  PHOTO_MAX_IN_FLIGHT,
  PHOTO_PART_BYTES,
  PHOTO_SHOWN,
  PROTOCOL_VERSION,
  SCREEN_AUTO_REFRESH_MS,
  SCREEN_AUTO_REFRESH_RATES,
  SCREEN_CAPTURE_TIMEOUT_MS,
  SCREEN_ERRORS,
  SCREEN_POINT_ERRORS,
  SCREEN_CLICK_MAX_AGE_MS,
  POINT_ACTIONS,
  LIVE_MAX_FPS,
  LIVE_MAX_IN_FLIGHT,
  LIVE_SUPERSEDED_GRACE_MS,
  LIVE_QUALITIES,
  LIVE_REASONS,
  SCREEN_POINT_MAX_AGE_MS,
  SCREEN_MAX_DISPLAYS,
  SCREEN_MAX_IMAGE_BYTES,
  SCREEN_MAX_PARTS,
  SCREEN_PART_BYTES,
  TRANSFER_IDLE_TIMEOUT_MS,
  encodeClientMessage,
  pairingRefusal,
  parseHostMessage,
  type ClientMessage,
} from './protocol'

function withoutVersion(message: Record<string, unknown>): Record<string, unknown> {
  const copy = { ...message }
  delete copy.v
  return copy
}

describe('protocol v1 contract (src/shared/protocol/fixtures/protocol-v1.json)', () => {
  it('agrees on the version and the close codes', () => {
    expect(PROTOCOL_VERSION).toBe(fixtures.protocolVersion)
    expect(CloseCode).toEqual(fixtures.closeCodes)
  })

  it('agrees on the pairing code', () => {
    expect(PAIRING_CODE_DIGITS).toBe(fixtures.pairing.codeDigits)
    expect(MAX_PAIRING_CODE_ATTEMPTS).toBe(fixtures.pairing.maxCodeAttempts)
  })

  it('reads why a pairing code was refused from the close reason, and nothing from an older host (M1.4)', () => {
    expect([...PAIRING_REFUSALS]).toEqual(fixtures.pairing.refusals.names)
    for (const example of fixtures.pairing.refusals.examples) expect(pairingRefusal(example.reason)).toBe(example.refusal)
    expect(pairingRefusal(undefined)).toBeNull()
    expect(pairingRefusal('__proto__: x')).toBeNull()
  })

  it('agrees on the per-message limits the host enforces', () => {
    const limitMove = fixtures.clientToHost.valid.find((c) => c.name === 'pointer move at the range limit')
    expect(Math.abs(Number(limitMove?.message.dy))).toBe(MAX_POINTER_DELTA)
    expect(MAX_SCROLL_DELTA).toBe(12000)
  })

  it('lists every client message type this page sends in the host message table', () => {
    const sent = new Set(fixtures.clientToHost.valid.map((c) => c.message.type))
    expect([...sent].sort()).toEqual(Object.keys(fixtures.clientMessageTypes).filter((k) => k !== '$comment').sort())
  })

  it('keeps touchpad messages ungated within 1 KB and gates transfer and keyboard messages behind their features', () => {
    const keyboard = ['input.text', 'input.key', 'input.key_hold', 'action.run']
    for (const [type, rule] of Object.entries(fixtures.clientMessageTypes)) {
      if (type === '$comment' || typeof rule === 'string') continue
      if (type.startsWith('transfer.') || type === 'clipboard.get') {
        expect(rule.feature, type).toBe('clipboard')
        expect(rule.budget, type).toBe('transfer')
      } else if (type.startsWith('photo.')) {
        // M2.3: photos need the photos feature and have their own budget; their bytes go as binary parts, not in these.
        expect(rule.feature, type).toBe('photos')
        expect(rule.budget, type).toBe('photo')
        expect(rule.maxBytes, type).toBeLessThanOrEqual(fixtures.limits.preAuthFrameBytes)
      } else if (type.startsWith('file.')) {
        // M2.4: the phone's answers to what the PC sends need the files feature and have their own budget.
        expect(rule.feature, type).toBe('files')
        expect(rule.budget, type).toBe('file')
        expect(rule.maxBytes, type).toBeLessThanOrEqual(fixtures.limits.preAuthFrameBytes)
      } else if (type.startsWith('push.')) {
        // M2.4: notifications need their feature; a subscription (an endpoint URL and two keys) may take up to 2 KB.
        expect(rule.feature, type).toBe('notifications')
        expect(rule.budget, type).toBe('control')
        expect(rule.maxBytes, type).toBeLessThanOrEqual(2048)
      } else if (type.startsWith('buttons.') || type.startsWith('media.') || type.startsWith('power.')) {
        // M2.5: each needs its own feature and draws from its own budget, within 1 KB.
        const feature = type.split('.')[0]
        expect(rule.feature, type).toBe(feature)
        expect(rule.budget, type).toBe(feature)
        expect(rule.maxBytes, type).toBeLessThanOrEqual(fixtures.limits.preAuthFrameBytes)
      } else if (type.startsWith('live.')) {
        // M2.2: Live video needs the screen feature; its acknowledgements have a budget of their own.
        expect(rule.feature, type).toBe('screen')
        expect(rule.budget, type).toBe(type === 'live.ack' ? 'live' : 'screen')
      } else if (type.startsWith('screen.')) {
        // M2.1: Screen Preview's requests need the screen feature and have their own budget.
        expect(rule.feature, type).toBe('screen')
        expect(rule.budget, type).toBe('screen')
        expect(rule.maxBytes, type).toBeLessThanOrEqual(fixtures.limits.preAuthFrameBytes)
      } else if (keyboard.includes(type)) {
        expect(rule.feature, type).toBe('keyboard')
        expect(rule.budget, type).toBe('keyboard')
        expect(rule.maxBytes, type).toBeLessThanOrEqual(fixtures.limits.preAuthFrameBytes)
      } else {
        expect(rule.maxBytes, type).toBeLessThanOrEqual(fixtures.limits.preAuthFrameBytes)
        expect(rule.feature, type).toBeNull()
      }
    }
    expect(fixtures.features.implemented).toEqual(['keyboard', 'clipboard', 'context', 'screen', 'photos', 'files', 'notifications', 'buttons', 'media', 'power'])
  })

  it('agrees on the owner\'s buttons, Now Playing and power (M2.5)', () => {
    expect(BUTTONS_MAX).toBe(fixtures.buttons.maxButtons)
    expect(BUTTON_MAX_LABEL_LENGTH).toBe(fixtures.buttons.maxLabelLength)
    expect(BUTTON_MAX_EMOJI_LENGTH).toBe(fixtures.buttons.maxEmojiLength)
    expect(BUTTON_MAX_HINT_LENGTH).toBe(fixtures.buttons.maxHintLength)
    expect(BUTTON_ID_CHARS).toBe(fixtures.buttons.idChars)
    expect(BUTTON_IMAGE_PIXELS).toBe(fixtures.buttons.imagePixels)
    expect(BUTTON_MAX_IMAGE_CHARS).toBe(fixtures.buttons.maxImageChars)
    expect([...BUTTON_KINDS]).toEqual(fixtures.buttons.kinds)
    expect([...BUTTON_COLORS]).toEqual(fixtures.buttons.colors)
    expect([...BUTTON_ERRORS]).toEqual(fixtures.buttons.errors)
    expect(MEDIA_MAX_TEXT_LENGTH).toBe(fixtures.media.maxTextLength)
    expect(MEDIA_MAX_POSITION_MS).toBe(fixtures.media.maxPositionMs)
    expect(MEDIA_ART_PIXELS).toBe(fixtures.media.artPixels)
    expect(MEDIA_MAX_ART_CHARS).toBe(fixtures.media.maxArtChars)
    expect([...MEDIA_STATUSES]).toEqual(fixtures.media.statuses)
    expect([...MEDIA_ACTIONS]).toEqual(fixtures.media.actions)
    expect([...MEDIA_ERRORS]).toEqual(fixtures.media.errors)
    expect([...POWER_ACTIONS]).toEqual(fixtures.power.actions)
    expect(POWER_GRACE_SECONDS).toBe(fixtures.power.graceSeconds)
    expect([...POWER_ERRORS]).toEqual(fixtures.power.errors)
    // Asking about once a second while the page is open, and a slider at most every 100 ms, stay inside the budget.
    expect(1 + 1000 / 100).toBeLessThanOrEqual(fixtures.budgets.media.perSecond)
  })

  it('agrees on the Screen Preview limits and codes (M2.1)', () => {
    expect(SCREEN_MAX_IMAGE_BYTES).toBe(fixtures.screen.maxImageBytes)
    expect(SCREEN_PART_BYTES).toBe(fixtures.screen.partBytes)
    expect(SCREEN_MAX_PARTS).toBe(fixtures.screen.maxParts)
    expect(SCREEN_MAX_DISPLAYS).toBe(fixtures.screen.maxDisplays)
    expect(SCREEN_CAPTURE_TIMEOUT_MS).toBe(fixtures.screen.captureTimeoutMs)
    expect(SCREEN_AUTO_REFRESH_MS).toBe(fixtures.screen.autoRefreshMs)
    expect([...SCREEN_AUTO_REFRESH_RATES]).toEqual(fixtures.screen.autoRefreshRates)
    // The fastest Auto Refresh stays well inside the PC's budget (it closes the session past it), leaving room for taps.
    expect(Math.max(...SCREEN_AUTO_REFRESH_RATES) * 2).toBeLessThanOrEqual(fixtures.budgets.screen.perSecond)
    expect([...SCREEN_ERRORS]).toEqual(fixtures.screen.errors)
    expect([...SCREEN_POINT_ERRORS]).toEqual(fixtures.screen.pointErrors)
    expect(SCREEN_POINT_MAX_AGE_MS).toBe(fixtures.screen.pointMaxAgeMs)
    expect(SCREEN_CLICK_MAX_AGE_MS).toBe(fixtures.screen.clickMaxAgeMs)
    expect([...POINT_ACTIONS]).toEqual(fixtures.screen.pointActions)
  })

  it('agrees on Live video (M2.2)', () => {
    expect(LIVE_MAX_FPS).toBe(fixtures.live.maxFps)
    expect(LIVE_MAX_IN_FLIGHT).toBe(fixtures.live.maxInFlight)
    expect(LIVE_SUPERSEDED_GRACE_MS).toBe(fixtures.live.supersededGraceMs)
    expect([...LIVE_QUALITIES]).toEqual(Object.keys(fixtures.live.qualities))
    expect([...LIVE_REASONS]).toEqual(fixtures.live.reasons)
    expect(SCREEN_MAX_PARTS * SCREEN_PART_BYTES).toBe(SCREEN_MAX_IMAGE_BYTES)
  })

  it('agrees on the photo limits and codes (M2.3)', () => {
    expect(PHOTO_MAX_BYTES).toBe(fixtures.photos.maxPhotoBytes)
    expect(PHOTO_PART_BYTES).toBe(fixtures.photos.partBytes)
    expect(PHOTO_MAX_IN_FLIGHT).toBe(fixtures.photos.maxInFlight)
    expect(PHOTO_MAX_BATCH).toBe(fixtures.photos.maxBatch)
    expect(PHOTO_IDLE_TIMEOUT_MS).toBe(fixtures.photos.idleTimeoutMs)
    expect([...PHOTO_FORMATS]).toEqual(fixtures.photos.formats)
    expect([...PHOTO_ERRORS]).toEqual(fixtures.photos.errors)
    expect([...PHOTO_SHOWN]).toEqual(fixtures.photos.shown)
    // A part is one frame the PC reads whole; a whole send's offers and its end fit the photo budget.
    expect(PHOTO_PART_BYTES).toBe(fixtures.limits.maxFrameBytes)
    expect(PHOTO_MAX_BATCH + 2).toBeLessThanOrEqual(fixtures.budgets.photo.burst)
  })

  it('agrees on the transfer limits', () => {
    expect(MAX_TRANSFER_TEXT_BYTES).toBe(fixtures.transfers.maxTextBytes)
    expect(PART_TEXT_BYTES).toBe(fixtures.transfers.partTextBytes)
    expect(MAX_TRANSFER_PARTS).toBe(fixtures.transfers.maxParts)
    expect(MAX_TYPE_CHARS).toBe(fixtures.transfers.maxTypeChars)
    expect(MAX_TRANSFER_ID_LENGTH).toBe(fixtures.transfers.maxIdLength)
    expect(TRANSFER_IDLE_TIMEOUT_MS).toBe(fixtures.transfers.idleTimeoutMs)
    // A maximal part plus its envelope fits the host's limit for transfer.text with room to spare.
    expect(PART_TEXT_BYTES + 200).toBeLessThan(fixtures.clientMessageTypes['transfer.text'].maxBytes)
  })

  it.each(fixtures.hostToClient.valid)('accepts host message: $name', ({ message }) => {
    expect(parseHostMessage(JSON.stringify(message))).toEqual({ ok: true, message: withoutVersion(message) })
  })

  it.each(fixtures.hostToClient.invalid)('rejects host message: $name', ({ raw, error }) => {
    expect(parseHostMessage(raw)).toEqual({ ok: false, error })
  })

  it.each(fixtures.clientToHost.valid.filter((c) => !('extraFields' in c)))('encodes client message: $name', ({ message }) => {
    const encoded = encodeClientMessage(withoutVersion(message) as ClientMessage)
    expect(JSON.parse(encoded)).toEqual(message)
    expect(encoded.startsWith('{"v":1,"type":')).toBe(true)
  })
})
