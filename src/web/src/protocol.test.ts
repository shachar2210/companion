import { describe, expect, it } from 'vitest'
import fixtures from '../../shared/protocol/fixtures/protocol-v1.json'
import { CloseCode, MAX_POINTER_DELTA, MAX_SCROLL_DELTA, PROTOCOL_VERSION, encodeClientMessage, parseHostMessage, type ClientMessage } from './protocol'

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

  it('agrees on the per-message limits the host enforces', () => {
    const limitMove = fixtures.clientToHost.valid.find((c) => c.name === 'pointer move at the range limit')
    expect(Math.abs(Number(limitMove?.message.dy))).toBe(MAX_POINTER_DELTA)
    expect(MAX_SCROLL_DELTA).toBe(12000)
  })

  it('lists every client message type this page sends in the host message table', () => {
    const sent = new Set(fixtures.clientToHost.valid.map((c) => c.message.type))
    expect([...sent].sort()).toEqual(Object.keys(fixtures.clientMessageTypes).filter((k) => k !== '$comment').sort())
  })

  it('keeps every current message within 1 KB, ungated, and grants no features yet', () => {
    for (const [type, rule] of Object.entries(fixtures.clientMessageTypes)) {
      if (type === '$comment' || typeof rule === 'string') continue
      expect(rule.maxBytes, type).toBeLessThanOrEqual(fixtures.limits.preAuthFrameBytes)
      expect(rule.feature, type).toBeNull()
    }
    expect(fixtures.features.implemented).toEqual([])
    for (const { message } of fixtures.hostToClient.valid.filter((c) => c.message.type === 'session.ready')) {
      expect((message as { features: unknown[] }).features).toEqual([])
    }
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
