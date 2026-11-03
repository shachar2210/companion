// Protocol v1 wire format. The contract lives in src/shared/protocol/fixtures/protocol-v1.json and is
// checked from both sides by contract tests; see docs/protocol.md.

export const PROTOCOL_VERSION = 1

/** Largest deltas the host accepts per message; larger accumulated motion is split across messages. */
export const MAX_POINTER_DELTA = 4096
export const MAX_SCROLL_DELTA = 12000
export const MAX_ZOOM_STEPS = 10

export const CloseCode = {
  protocolError: 4000,
  unsupportedVersion: 4001,
  authFailed: 4002,
  pairingInvalid: 4003,
  pairingDenied: 4004,
  pairingTimeout: 4005,
  sessionReplaced: 4006,
  revoked: 4007,
  rateLimited: 4008,
  featureUnavailable: 4009,
} as const

export type MouseButton = 'left' | 'right' | 'middle'
export type ButtonState = 'down' | 'up'

export type ClientMessage =
  | { type: 'pair.request'; token: string; deviceName: string }
  | { type: 'auth.request'; deviceId: string; secret: string }
  | { type: 'ping'; t: number }
  | { type: 'input.pointer.move'; seq: number; dx: number; dy: number }
  | { type: 'input.button'; seq: number; button: MouseButton; state: ButtonState }
  | { type: 'input.scroll'; seq: number; dx: number; dy: number }
  | { type: 'input.zoom'; seq: number; steps: number }
  | { type: 'input.drag_start'; seq: number; dx: number; dy: number }
  | { type: 'input.release_all'; seq: number }

/** Host timing in a pong (host monotonic ms; maxima since the previous pong). See docs/diagnostics.md. */
export interface PongTiming {
  receivedAt: number
  sentAt: number
  maxGapMs: number
  maxStallMs: number
  maxInputMs: number
}

export type HostMessage =
  | { type: 'pair.pending'; code: string; expiresInMs: number }
  | { type: 'pair.approved'; deviceId: string; secret: string }
  | {
      type: 'session.ready'
      sessionId: string
      hostName: string
      heartbeatIntervalMs: number
      idleTimeoutMs: number
      /** The session runs over TLS (HTTPS/WSS). */
      secure: boolean
      /** Optional features the host granted (keyboard, clipboard); empty until they exist. */
      features: string[]
    }
  | ({ type: 'pong'; t: number } & PongTiming)

export type ParseError = 'malformed' | 'unsupported_version' | 'unknown_type' | 'invalid_field'

export type ParseResult = { ok: true; message: HostMessage } | { ok: false; error: ParseError }

export function encodeClientMessage(message: ClientMessage): string {
  return JSON.stringify({ v: PROTOCOL_VERSION, ...message })
}

/** Validates a host-to-client message. Anything unexpected is rejected rather than half-trusted. */
export function parseHostMessage(raw: string): ParseResult {
  let value: unknown
  try {
    value = JSON.parse(raw)
  } catch {
    return fail('malformed')
  }
  if (!isRecord(value)) return fail('malformed')
  if (typeof value.v !== 'number' || !Number.isInteger(value.v)) return fail('invalid_field')
  if (value.v !== PROTOCOL_VERSION) return fail('unsupported_version')

  switch (value.type) {
    case 'pair.pending': {
      const { code, expiresInMs } = value
      return typeof code === 'string' && /^\d{6}$/.test(code) && isPositiveInteger(expiresInMs)
        ? ok({ type: 'pair.pending', code, expiresInMs })
        : fail('invalid_field')
    }
    case 'pair.approved': {
      const { deviceId, secret } = value
      return isToken(deviceId) && isToken(secret) ? ok({ type: 'pair.approved', deviceId, secret }) : fail('invalid_field')
    }
    case 'session.ready': {
      const { sessionId, hostName, heartbeatIntervalMs, idleTimeoutMs, secure, features } = value
      return typeof sessionId === 'string' &&
        typeof hostName === 'string' &&
        isPositiveInteger(heartbeatIntervalMs) &&
        isPositiveInteger(idleTimeoutMs) &&
        typeof secure === 'boolean' &&
        Array.isArray(features) &&
        features.every((f) => typeof f === 'string')
        ? ok({ type: 'session.ready', sessionId, hostName, heartbeatIntervalMs, idleTimeoutMs, secure, features: features as string[] })
        : fail('invalid_field')
    }
    case 'pong': {
      const { t, receivedAt, sentAt, maxGapMs, maxStallMs, maxInputMs } = value
      return isFiniteNumber(t) &&
        isFiniteNumber(receivedAt) &&
        isFiniteNumber(sentAt) &&
        isFiniteNumber(maxGapMs) &&
        isFiniteNumber(maxStallMs) &&
        isFiniteNumber(maxInputMs)
        ? ok({ type: 'pong', t, receivedAt, sentAt, maxGapMs, maxStallMs, maxInputMs })
        : fail('invalid_field')
    }
    default:
      return typeof value.type === 'string' ? fail('unknown_type') : fail('invalid_field')
  }
}

function ok(message: HostMessage): ParseResult {
  return { ok: true, message }
}

function fail(error: ParseError): ParseResult {
  return { ok: false, error }
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

function isFiniteNumber(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value)
}

function isPositiveInteger(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value > 0
}

function isToken(value: unknown): value is string {
  return typeof value === 'string' && /^[A-Za-z0-9_-]{16,128}$/.test(value)
}
