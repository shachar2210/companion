// Protocol v1 wire format. The contract lives in src/shared/protocol/fixtures/protocol-v1.json and is
// checked from both sides by contract tests; see docs/protocol.md.

import { isButtonIcon } from './buttonIcons'
import type { ActionDefinition, KeyName, Modifier } from './keys'

export const PROTOCOL_VERSION = 1

/** Largest deltas the host accepts per message; larger accumulated motion is split across messages. */
export const MAX_POINTER_DELTA = 4096
export const MAX_SCROLL_DELTA = 12000
export const MAX_ZOOM_STEPS = 10

/** Text transfer limits (protocol fixtures, `transfers`). */
export const MAX_TRANSFER_TEXT_BYTES = 262144
/** Largest JSON-escaped text per part, in UTF-8 bytes; senders split to stay within it. */
export const PART_TEXT_BYTES = 16384
export const MAX_TRANSFER_PARTS = 128
/** Type it limit, in UTF-16 units. */
export const MAX_TYPE_CHARS = 2000
export const MAX_TRANSFER_ID_LENGTH = 32
export const TRANSFER_IDLE_TIMEOUT_MS = 30000

/** Screen Preview (M2.1, fixtures `screen`): a picture is a JPEG of at most this many bytes, in binary parts. */
export const SCREEN_MAX_IMAGE_BYTES = 4194304
export const SCREEN_PART_BYTES = 32768
export const SCREEN_MAX_PARTS = 128
export const SCREEN_MAX_DISPLAYS = 16
/** The phone gives up on a picture after this long (and may ask again). */
export const SCREEN_CAPTURE_TIMEOUT_MS = 15000
/** Auto Refresh's default: a picture at most this often, and only once the previous one arrived and showed. */
export const SCREEN_AUTO_REFRESH_MS = 1000
/** The Auto Refresh rates the owner can choose, in pictures a second (the PC's `screen` budget allows the fastest). */
export const SCREEN_AUTO_REFRESH_RATES = [1, 2, 4] as const
export const SCREEN_ERRORS = ['disabled', 'not_open', 'busy', 'locked', 'no_display', 'too_large', 'failed', 'stopped'] as const
/**
 * Pointing from the picture (M2.1, `screen.point`): the PC uses a picture at most this old, from just before its capture.
 * The phone stops earlier, by its own generous estimate of the age.
 */
export const SCREEN_POINT_MAX_AGE_MS = 5000
/** Why the PC didn't move the pointer (`screen.point_refused`); a newer PC may send another. */
export const SCREEN_POINT_ERRORS = ['disabled', 'not_open', 'stale', 'display_changed', 'locked', 'button_held', 'changed', 'failed'] as const
/** A click from a still picture (M2.2): the PC uses one at most this old (pointing alone: SCREEN_POINT_MAX_AGE_MS). */
export const SCREEN_CLICK_MAX_AGE_MS = 3000

/** Live video (M2.2, fixtures `live`). */
export const LIVE_MAX_FPS = 30
/** The PC never has more than this many frames sent and not yet acknowledged (`live.ack`). */
export const LIVE_MAX_IN_FLIGHT = 3
/** A live frame counts for a click until the desktop changed, then this much longer (the PC decides). */
export const LIVE_SUPERSEDED_GRACE_MS = 1500
export const LIVE_QUALITIES = ['720p', '1080p'] as const
export type LiveQuality = (typeof LIVE_QUALITIES)[number]
export const LIVE_REASONS = ['stopped', 'disabled', 'unavailable', 'locked', 'failed', 'busy'] as const
export const LIVE_STATES = ['running', 'paused', 'stopped'] as const
export type LiveState = (typeof LIVE_STATES)[number]
/** What a tap on the picture does: `move` places the pointer, `click` places it and clicks, `double` double-clicks. */
export const POINT_ACTIONS = ['move', 'click', 'double'] as const
export type PointAction = (typeof POINT_ACTIONS)[number]
export type ScreenError = (typeof SCREEN_ERRORS)[number]
/** 'preview': Auto Refresh, light; 'full': a picture the owner asked for (first picture, Refresh, Save/Share). */
export type ScreenQuality = 'preview' | 'full'

/** One display of the PC, in physical pixels (M2.1). */
export interface ScreenDisplay {
  width: number
  height: number
  primary: boolean
}

/** Photos from this phone to the PC (M2.3, fixtures `photos`). */
export const PHOTO_MAX_BYTES = 67108864
/** M2.4: the largest video the PC takes (8 GiB), and the largest size an offer may name. */
export const VIDEO_MAX_BYTES = 8589934592
/** M2.4: how long the PC keeps what arrived of an interrupted upload for this phone to go on with. */
export const PHOTO_RESUME_GRACE_MS = 900000
export const PHOTO_RESUME_KEY_CHARS = 22
/** A photo travels in binary messages of at most this many bytes, after the PC accepted it. */
export const PHOTO_PART_BYTES = 32768
/** Never more parts than this sent and not yet acknowledged by the PC. */
export const PHOTO_MAX_IN_FLIGHT = 8
/** The most photos one send carries. */
export const PHOTO_MAX_BATCH = 50
export const PHOTO_IDLE_TIMEOUT_MS = 30000
/** What the PC keeps, judged by the bytes themselves. */
export const PHOTO_FORMATS = ['jpeg', 'png', 'heic', 'gif', 'webp', 'mov', 'mp4'] as const
/** M2.4: which of PHOTO_FORMATS are videos. */
export const VIDEO_FORMATS = ['mov', 'mp4'] as const
export const PHOTO_ERRORS = ['busy', 'duplicate', 'disabled', 'too_large', 'not_image', 'no_space', 'write_failed', 'cancelled', 'timeout'] as const
/** What the PC did when a send was over: opened the one photo, opened their folder (selected), or nothing. */
export const PHOTO_SHOWN = ['opened', 'folder', 'none'] as const
export type PhotoShown = (typeof PHOTO_SHOWN)[number]

/** From the PC to this phone (M2.4, fixtures `files`). */
export const FILE_MAX_BYTES = 268435456
export const FILE_PART_BYTES = 32768
/** A chunk is at most this many parts after one file.data header; this phone acknowledges each whole chunk. */
export const FILE_CHUNK_PARTS = 8
/** The PC never runs more than this many chunks ahead of this phone's acknowledgements. */
export const FILE_MAX_IN_FLIGHT = 4
export const FILE_MAX_NAME_LENGTH = 128
export const FILE_IDLE_TIMEOUT_MS = 30000
export const FILE_KINDS = ['photo', 'video', 'file'] as const
export type FileKind = (typeof FILE_KINDS)[number]
export const FILE_DECLINE_ERRORS = ['too_large', 'no_room', 'dismissed', 'failed'] as const
export type FileDeclineError = (typeof FILE_DECLINE_ERRORS)[number]
export const FILE_CANCEL_ERRORS = ['cancelled', 'unreadable', 'changed'] as const

/** Notifications (M2.4, fixtures `notifications`): Web Push to the Home Screen app. */
export const PUSH_KEY_LENGTH = 87
export const PUSH_AUTH_LENGTH = 22
export const PUSH_MAX_ENDPOINT_LENGTH = 1024
/** The PC sends a test notification at most this often. */
export const PUSH_TEST_INTERVAL_MS = 30000
export const PUSH_ERRORS = ['unsupported_service', 'failed'] as const

/** The owner's buttons (M2.5, fixtures `buttons`): made and kept on the PC; this phone presses one by its id. */
export const BUTTONS_MAX = 24
export const BUTTON_MAX_LABEL_LENGTH = 32
export const BUTTON_MAX_HINT_LENGTH = 40
export const BUTTON_ID_CHARS = 8
export const BUTTON_IMAGE_PIXELS = 96
export const BUTTON_MAX_IMAGE_CHARS = 16384
export const BUTTON_KINDS = ['app', 'folder', 'website', 'text', 'keys'] as const
export type ButtonKind = (typeof BUTTON_KINDS)[number]
export const BUTTON_COLORS = ['blue', 'purple', 'pink', 'red', 'orange', 'yellow', 'green', 'teal', 'gray'] as const
export type ButtonColor = (typeof BUTTON_COLORS)[number]
export const BUTTON_ERRORS = ['unknown', 'missing', 'failed', 'busy', 'modifier_held', 'elevated_target', 'no_target', 'input_failed'] as const

/** Now Playing (M2.5, fixtures `media`): what plays on the PC and its volume, asked for while the Media page is open. */
export const MEDIA_MAX_TEXT_LENGTH = 200
export const MEDIA_MAX_POSITION_MS = 86400000
export const MEDIA_ART_PIXELS = 300
export const MEDIA_MAX_ART_CHARS = 65536
export const MEDIA_STATUSES = ['playing', 'paused', 'stopped', 'changing'] as const
export type MediaStatus = (typeof MEDIA_STATUSES)[number]
export const MEDIA_ACTIONS = ['play', 'pause', 'toggle', 'next', 'previous', 'seek'] as const
export type MediaAction = (typeof MEDIA_ACTIONS)[number]
export const MEDIA_ERRORS = ['disabled', 'unavailable'] as const

/** Power (M2.5, fixtures `power`): lock, screen off, sleep or hibernate, restart and shut down. */
export const POWER_ACTIONS = ['lock', 'screen_off', 'sleep', 'hibernate', 'restart', 'shutdown'] as const
export type PowerAction = (typeof POWER_ACTIONS)[number]
/** Restart and shutdown wait this long on the PC (Windows counts down), and can be cancelled meanwhile. */
export const POWER_GRACE_SECONDS = 30
export const POWER_ERRORS = ['disabled', 'unsupported', 'failed', 'not_pending'] as const

/** Pairing (fixtures, `pairing`): the code typed from the PC screen, and how many wrong ones withdraw it. */
export const PAIRING_CODE_DIGITS = 8
export const MAX_PAIRING_CODE_ATTEMPTS = 5

/**
 * Why the PC refused a pairing code (M1.4, fixtures `pairing.refusals`): the name before the first
 * ':' of a pairingInvalid close reason. An older host sends only words, which read as null.
 */
export const PAIRING_REFUSALS = ['no_code', 'expired', 'used', 'replaced', 'wrong_code', 'withdrawn'] as const
export type PairingRefusal = (typeof PAIRING_REFUSALS)[number]

export function pairingRefusal(reason: string | undefined): PairingRefusal | null {
  const name = reason?.split(':', 1)[0]?.trim()
  return PAIRING_REFUSALS.find((refusal) => refusal === name) ?? null
}

/** The apps the PC can tell are in front (M1.5, fixtures `context.apps`). */
export const APP_IDS = ['vscode', 'chrome', 'ableton'] as const
export type AppId = (typeof APP_IDS)[number]

export function isAppId(value: unknown): value is AppId {
  return APP_IDS.some((id) => id === value)
}

/** A client's earlier credential, proving that pairing again replaces its own device record. */
export interface DeviceProof {
  deviceId: string
  secret: string
}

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
  | { type: 'pair.request'; token: string; deviceName: string; replaces?: DeviceProof }
  | { type: 'pair.request'; code: string; deviceName: string; replaces?: DeviceProof }
  | { type: 'auth.request'; deviceId: string; secret: string }
  | { type: 'ping'; t: number }
  | { type: 'input.pointer.move'; seq: number; dx: number; dy: number }
  | { type: 'input.button'; seq: number; button: MouseButton; state: ButtonState }
  | { type: 'input.scroll'; seq: number; dx: number; dy: number }
  | { type: 'input.zoom'; seq: number; steps: number }
  | { type: 'input.drag_start'; seq: number; dx: number; dy: number }
  | { type: 'input.release_all'; seq: number }
  | { type: 'transfer.text'; id: string; deliver: TransferDelivery; part: number; parts: number; text: string }
  | { type: 'transfer.ack'; id: string; part: number }
  | { type: 'transfer.cancel'; id: string }
  | { type: 'clipboard.get'; id: string }
  | { type: 'input.text'; seq: number; ctx: number; back: number; text: string }
  | { type: 'input.key'; seq: number; key: KeyName; mods: Modifier[]; repeat: number }
  | { type: 'input.key_hold'; seq: number; key: Modifier; state: ButtonState }
  /** `app` (M1.5): the PC presses it only while that app is in front (else input.refused 'wrong_app'). */
  | { type: 'action.run'; seq: number; action: ActionDefinition; app?: AppId }
  /** Screen Preview (M2.1): open (the PC then shows this phone as viewing), one picture at a time, close. */
  | { type: 'screen.open' }
  | { type: 'screen.capture'; id: number; display: number; quality: ScreenQuality }
  | { type: 'screen.close' }
  /** M2.1: put the PC's pointer where the owner tapped picture `frame`: x, y are fractions of it, in [0, 1). Never clicks. */
  | { type: 'screen.point'; id: number; frame?: number; live?: number; x: number; y: number; action?: PointAction }
  /** M2.2: Live video of `display` at `quality`; again to change either. */
  | { type: 'live.start'; display: number; quality: LiveQuality }
  | { type: 'live.stop' }
  /** M2.2: every live frame up to `seq` is decoded (the PC's flow control). */
  | { type: 'live.ack'; seq: number }
  /** M2.2: a key frame, please (the decoder started over). */
  | { type: 'live.key' }
  /**
   * M2.3: a photo (M2.4: or video) of `bytes` bytes, part of the owner's send `batch`; its bytes follow as binary messages
   * once accepted. `resume` (M2.4): the key of an upload a lost connection interrupted.
   */
  | { type: 'photo.offer'; id: number; batch: number; bytes: number; resume?: string }
  /** M2.3: stop sending photo `id` (nothing partial is kept on the PC). */
  | { type: 'photo.cancel'; id: number }
  /** M2.3: the owner's send is over: the PC shows what it saved, as the owner chose there. */
  | { type: 'photo.end'; batch: number }
  /** M2.4: take item `id` the PC offered, from byte `from` (what this phone still holds of it; 0 for all). */
  | { type: 'file.accept'; id: number; from: number }
  /** M2.4: don't take item `id`. */
  | { type: 'file.decline'; id: number; error: FileDeclineError }
  /** M2.4: this phone now holds `offset` bytes of item `id` (one per chunk). */
  | { type: 'file.ack'; id: number; offset: number }
  /** M2.6: Companion stays connected in the background (its Lock Screen controls): nothing new from the PC until it is in front again. */
  | { type: 'file.hold'; hold: boolean }
  /** M2.4: this device's Web Push subscription, for the PC to notify it. */
  | { type: 'push.subscribe'; endpoint: string; p256dh: string; auth: string }
  | { type: 'push.unsubscribe' }
  /** M2.4: one notification now, please (after a few seconds; at most every 30 s). */
  | { type: 'push.test' }
  /** M2.5: press the owner's button `id`; `req` numbers the press for its answer. Only the id: the rest stays on the PC. */
  | { type: 'buttons.run'; id: string; req: number }
  /** M2.5: what plays on the PC and its volume, please (only while the Media page is open or the Lock Screen controls run, M2.6). */
  | { type: 'media.get' }
  /** M2.5: play, pause, skip or jump (`positionMs`, for `seek` only). */
  | { type: 'media.control'; action: MediaAction; positionMs?: number }
  /** M2.5: the PC's volume (0 to 100), its mute, or both. */
  | { type: 'media.volume'; level?: number; muted?: boolean }
  /** M2.5: lock, turn off the screen, sleep, hibernate, restart or shut down the PC. */
  | { type: 'power.run'; action: PowerAction }
  /** M2.5: stop the restart or shutdown that is counting down. */
  | { type: 'power.cancel' }

/** What the PC does with text from the phone: put it on its clipboard, also press Ctrl+V, or type it. */
export type TransferDelivery = 'clipboard' | 'paste' | 'type' | 'lab'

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
      /** Optional features the host granted over HTTPS: 'clipboard' (text transfer), 'keyboard' (M1.2). */
      features: string[]
    }
  | ({ type: 'pong'; t: number } & PongTiming)
  | { type: 'transfer.text'; id: string; source: 'clipboard'; part: number; parts: number; text: string }
  | { type: 'transfer.ack'; id: string; part: number }
  | {
      type: 'transfer.result'
      id: string
      ok: boolean
      /** An error code (docs/protocol.md); never text from the transfer. */
      error?: string
      /** On a successful Paste in PC app: why Ctrl+V was not pressed (the text is on the PC clipboard). */
      warning?: string
      /** For too_large: the refused size in UTF-8 bytes. */
      bytes?: number
    }
  /** Keyboard input `seq` was not typed; `error` is a code (modifier_held, elevated_target, no_target, input_failed). */
  | { type: 'input.refused'; seq: number; error: string }
  | { type: 'input.ack'; seq: number }
  /**
   * The known app in front on the PC (M1.5), or null. A newer PC may name an app this page doesn't know:
   * it is kept as sent, and treated as no known app. `version`: Ableton Live's major version.
   */
  | { type: 'context.app'; app: string | null; version?: number }
  /** M2.1: whether the owner allows Screen Preview on the PC, and its displays (only while allowed). */
  | { type: 'screen.state'; enabled: boolean; displays: ScreenDisplay[] }
  /** M2.1: a picture follows in exactly `parts` binary messages, together `bytes` bytes of JPEG. */
  | { type: 'screen.frame'; id: number; display: number; width: number; height: number; format: 'jpeg'; bytes: number; parts: number; displays: ScreenDisplay[] }
  /** M2.1: no picture for capture `id`; `error` is a code (a newer PC may send one this page doesn't know). */
  | { type: 'screen.refused'; id: number; error: string }
  /** M2.1: the pointer is where `screen.point` `id` asked; nothing was clicked. */
  | { type: 'screen.pointed'; id: number }
  /** M2.1: the pointer wasn't moved for `screen.point` `id` (a code; a newer PC may send one this page doesn't know). */
  | { type: 'screen.point_refused'; id: number; error: string }
  /** M2.2: Live's state: `running` (frames follow, `width` × `height`), `paused` (locked), `stopped`; `reason` when not running. */
  | { type: 'live.state'; state: LiveState; display: number; width: number; height: number; quality: string; reason?: string; encoder?: string }
  /** M2.2: one H.264 access unit (Annex B) follows in exactly `parts` binary messages, together `bytes` bytes. */
  | { type: 'live.frame'; seq: number; key: boolean; bytes: number; parts: number }
  /** M2.2: Live's numbers on the PC over the last couple of seconds (diagnostics). */
  | { type: 'live.stats'; fps: number; kbps: number; captureMs: number; encodeMs: number; rttMs: number; skipped: number }
  /** M2.3: whether the owner lets the PC take photos now (after session.ready, and whenever it changes). M2.4: `videos`: it takes videos too. */
  | { type: 'photo.state'; enabled: boolean; videos?: boolean }
  /** M2.3: send photo `id` now, as binary messages. M2.4: `key` resumes it later; `from`: the PC already has that many bytes. */
  | { type: 'photo.accept'; id: number; key?: string; from?: number }
  /** M2.3: part `part` of photo `id` arrived, counted from the start of the file (also when resumed). */
  | { type: 'photo.ack'; id: number; part: number }
  /** M2.3: photo `id` was saved (`format`: what its bytes are) or not (`error`: a code; a newer PC may send another). */
  | { type: 'photo.result'; id: number; ok: boolean; error?: string; format?: string }
  /** M2.3: the send `batch` is over on the PC: `saved` photos, and what it `shown` (a newer PC may send another word). */
  | { type: 'photo.done'; batch: number; saved: number; shown: string }
  /** M2.4: the PC offers item `id` the owner sends to this phone: its name (never a path), kind, type and size. */
  | { type: 'file.offer'; id: number; name: string; kind: string; mime: string; bytes: number }
  /** M2.4: a chunk of item `id`: `bytes` bytes from `offset`, in the `parts` binary messages that follow. */
  | { type: 'file.data'; id: number; offset: number; bytes: number; parts: number }
  /** M2.4: the PC stopped item `id` (a newer PC may send another code). */
  | { type: 'file.cancel'; id: number; error: string }
  /** M2.4: the PC's push key, whether it holds this device's subscription, and why it refused one. */
  | { type: 'push.state'; key: string; subscribed: boolean; error?: string }
  /** M2.5: the owner's buttons, in their order (after session.ready, and whenever the owner changes them). */
  | { type: 'buttons.state'; buttons: ButtonInfo[] }
  /** M2.5: press `req` of button `id` happened, or not (`error`: a code; a newer PC may send another). */
  | { type: 'buttons.result'; req: number; id: string; ok: boolean; error?: string }
  /** M2.5: what plays (null: nothing) and the volume (null: nothing to control); `error` 'disabled' or 'unavailable'. */
  | { type: 'media.state'; session: MediaSession | null; volume: MediaVolume | null; error?: string }
  /** M2.5: artwork `id` as a JPEG (base64), once per session before the state that names it. */
  | { type: 'media.art'; id: string; mime: 'image/jpeg'; data: string }
  /** M2.5: what this phone may do to the PC's power now, and a restart or shutdown counting down. */
  | { type: 'power.state'; enabled: boolean; actions: string[]; pending?: { action: 'restart' | 'shutdown'; remainingMs: number } }
  /** M2.5: the answer to power.run (`action`) or power.cancel (`action` 'cancel'). */
  | { type: 'power.result'; action: string; ok: boolean; error?: string }

/** M2.5: one of the owner's buttons as this phone shows it. A newer PC may send a kind or color this page doesn't know. */
export interface ButtonInfo {
  id: string
  label: string
  kind: string
  color: string
  /** One of the shared icons, by its id (buttonIcons.ts). */
  icon?: string
  /** An app's or file's own icon, instead of one from the set: a PNG in base64. */
  image?: string
  /** For keys: the shortcut, as Windows writes it. */
  hint?: string
}

/** M2.5: what plays on the PC. Positions are where playback was when the PC answered. */
export interface MediaSession {
  title: string
  artist?: string
  album?: string
  status: string
  positionMs?: number
  durationMs?: number
  canPlay: boolean
  canPause: boolean
  canNext: boolean
  canPrevious: boolean
  canSeek: boolean
  art?: string
}

export interface MediaVolume {
  level: number
  muted: boolean
}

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
    case 'transfer.text': {
      const { id, source, part, parts, text } = value
      return isTransferId(id) &&
        source === 'clipboard' &&
        isIndex(part) &&
        isPositiveInteger(parts) &&
        parts <= MAX_TRANSFER_PARTS &&
        part < parts &&
        typeof text === 'string'
        ? ok({ type: 'transfer.text', id, source, part, parts, text })
        : fail('invalid_field')
    }
    case 'transfer.ack': {
      const { id, part } = value
      return isTransferId(id) && isIndex(part) ? ok({ type: 'transfer.ack', id, part }) : fail('invalid_field')
    }
    case 'transfer.result': {
      const { id, ok: delivered, error, warning, bytes } = value
      if (!isTransferId(id) || typeof delivered !== 'boolean') return fail('invalid_field')
      if (error !== undefined && typeof error !== 'string') return fail('invalid_field')
      if (warning !== undefined && typeof warning !== 'string') return fail('invalid_field')
      if (bytes !== undefined && !isIndex(bytes)) return fail('invalid_field')
      return ok({
        type: 'transfer.result',
        id,
        ok: delivered,
        ...(error !== undefined && { error }),
        ...(warning !== undefined && { warning }),
        ...(bytes !== undefined && { bytes }),
      })
    }
    case 'input.refused': {
      const { seq, error } = value
      return isPositiveInteger(seq) && typeof error === 'string' ? ok({ type: 'input.refused', seq, error }) : fail('invalid_field')
    }
    case 'input.ack': {
      const { seq } = value
      return isPositiveInteger(seq) ? ok({ type: 'input.ack', seq }) : fail('invalid_field')
    }
    case 'context.app': {
      const { app, version } = value
      if (!('app' in value) || (app !== null && (typeof app !== 'string' || app.length > 64))) return fail('invalid_field')
      if (version !== undefined && !isPositiveInteger(version)) return fail('invalid_field')
      return ok({ type: 'context.app', app, ...(version !== undefined && { version }) })
    }
    case 'screen.state': {
      const { enabled, displays } = value
      return typeof enabled === 'boolean' && isDisplayList(displays) ? ok({ type: 'screen.state', enabled, displays: cleanDisplays(displays) }) : fail('invalid_field')
    }
    case 'screen.frame': {
      const { id, display, width, height, format, bytes, parts, displays } = value
      return isPositiveInteger(id) &&
        isIndex(display) &&
        display < SCREEN_MAX_DISPLAYS &&
        isPositiveInteger(width) &&
        isPositiveInteger(height) &&
        format === 'jpeg' &&
        isPositiveInteger(bytes) &&
        bytes <= SCREEN_MAX_IMAGE_BYTES &&
        isPositiveInteger(parts) &&
        parts <= SCREEN_MAX_PARTS &&
        // Exactly the parts the host splits into: every one full but the last.
        Math.ceil(bytes / SCREEN_PART_BYTES) === parts &&
        isDisplayList(displays)
        ? ok({ type: 'screen.frame', id, display, width, height, format, bytes, parts, displays: cleanDisplays(displays) })
        : fail('invalid_field')
    }
    case 'screen.refused': {
      const { id, error } = value
      return isPositiveInteger(id) && typeof error === 'string' && error.length <= 64 ? ok({ type: 'screen.refused', id, error }) : fail('invalid_field')
    }
    case 'screen.pointed': {
      const { id } = value
      return isPositiveInteger(id) ? ok({ type: 'screen.pointed', id }) : fail('invalid_field')
    }
    case 'screen.point_refused': {
      const { id, error } = value
      return isPositiveInteger(id) && typeof error === 'string' && error.length <= 64 ? ok({ type: 'screen.point_refused', id, error }) : fail('invalid_field')
    }
    case 'live.state': {
      const { state, display, width, height, quality, reason, encoder } = value
      return LIVE_STATES.some((s) => s === state) &&
        isIndex(display) &&
        display < SCREEN_MAX_DISPLAYS &&
        isIndex(width) &&
        isIndex(height) &&
        typeof quality === 'string' &&
        quality.length <= 16 &&
        (reason === undefined || (typeof reason === 'string' && reason.length <= 64)) &&
        (encoder === undefined || (typeof encoder === 'string' && encoder.length <= 200))
        ? ok({ type: 'live.state', state: state as LiveState, display, width, height, quality, ...(reason !== undefined && { reason }), ...(encoder !== undefined && { encoder }) })
        : fail('invalid_field')
    }
    case 'live.frame': {
      const { seq, key, bytes, parts } = value
      return isPositiveInteger(seq) &&
        typeof key === 'boolean' &&
        isPositiveInteger(bytes) &&
        bytes <= SCREEN_MAX_IMAGE_BYTES &&
        isPositiveInteger(parts) &&
        Math.ceil(bytes / SCREEN_PART_BYTES) === parts
        ? ok({ type: 'live.frame', seq, key, bytes, parts })
        : fail('invalid_field')
    }
    case 'live.stats': {
      const { fps, kbps, captureMs, encodeMs, rttMs, skipped } = value
      const numbers = [fps, kbps, captureMs, encodeMs, rttMs, skipped]
      return numbers.every((n) => typeof n === 'number' && Number.isFinite(n) && n >= 0)
        ? ok({ type: 'live.stats', fps: fps as number, kbps: kbps as number, captureMs: captureMs as number, encodeMs: encodeMs as number, rttMs: rttMs as number, skipped: skipped as number })
        : fail('invalid_field')
    }
    case 'photo.state': {
      const { enabled, videos } = value
      if (typeof enabled !== 'boolean' || (videos !== undefined && typeof videos !== 'boolean')) return fail('invalid_field')
      return ok({ type: 'photo.state', enabled, ...(videos !== undefined && { videos }) })
    }
    case 'photo.accept': {
      const { id, key, from } = value
      if (!isPositiveInteger(id)) return fail('invalid_field')
      if (key !== undefined && !(typeof key === 'string' && key.length === PHOTO_RESUME_KEY_CHARS && /^[A-Za-z0-9_-]+$/.test(key))) return fail('invalid_field')
      if (from !== undefined && !(isIndex(from) && from <= VIDEO_MAX_BYTES)) return fail('invalid_field')
      return ok({ type: 'photo.accept', id, ...(key !== undefined && { key }), ...(from !== undefined && { from }) })
    }
    case 'photo.ack': {
      const { id, part } = value
      return isPositiveInteger(id) && isIndex(part) ? ok({ type: 'photo.ack', id, part }) : fail('invalid_field')
    }
    case 'photo.result': {
      const { id, ok: saved, error, format } = value
      if (!isPositiveInteger(id) || typeof saved !== 'boolean') return fail('invalid_field')
      if (error !== undefined && !isShortText(error)) return fail('invalid_field')
      if (format !== undefined && !isShortText(format)) return fail('invalid_field')
      return ok({ type: 'photo.result', id, ok: saved, ...(error !== undefined && { error }), ...(format !== undefined && { format }) })
    }
    case 'photo.done': {
      const { batch, saved, shown } = value
      return isPositiveInteger(batch) && isIndex(saved) && isShortText(shown) ? ok({ type: 'photo.done', batch, saved, shown }) : fail('invalid_field')
    }
    case 'file.offer': {
      const { id, name, kind, mime, bytes } = value
      return isPositiveInteger(id) &&
        isFileName(name) &&
        isShortText(kind) &&
        typeof mime === 'string' &&
        /^[a-z]+\/[a-z0-9.+-]{1,100}$/.test(mime) &&
        isPositiveInteger(bytes) &&
        bytes <= FILE_MAX_BYTES
        ? ok({ type: 'file.offer', id, name, kind, mime, bytes })
        : fail('invalid_field')
    }
    case 'file.data': {
      const { id, offset, bytes, parts } = value
      return isPositiveInteger(id) &&
        isIndex(offset) &&
        isPositiveInteger(bytes) &&
        bytes <= FILE_PART_BYTES * FILE_CHUNK_PARTS &&
        offset + bytes <= FILE_MAX_BYTES &&
        isPositiveInteger(parts) &&
        // Exactly the parts the PC splits into: every one full but the last.
        Math.ceil(bytes / FILE_PART_BYTES) === parts
        ? ok({ type: 'file.data', id, offset, bytes, parts })
        : fail('invalid_field')
    }
    case 'file.cancel': {
      const { id, error } = value
      return isPositiveInteger(id) && isShortText(error) ? ok({ type: 'file.cancel', id, error }) : fail('invalid_field')
    }
    case 'push.state': {
      const { key, subscribed, error } = value
      if (!(typeof key === 'string' && key.length === PUSH_KEY_LENGTH && /^[A-Za-z0-9_-]+$/.test(key)) || typeof subscribed !== 'boolean') return fail('invalid_field')
      if (error !== undefined && !isShortText(error)) return fail('invalid_field')
      return ok({ type: 'push.state', key, subscribed, ...(error !== undefined && { error }) })
    }
    case 'buttons.state': {
      const { buttons } = value
      if (!Array.isArray(buttons) || buttons.length > BUTTONS_MAX) return fail('invalid_field')
      const list: ButtonInfo[] = []
      for (const b of buttons) {
        if (!isRecord(b)) return fail('invalid_field')
        const { id, label, kind, color, icon, image, hint } = b
        if (!isButtonId(id) || !isShownText(label, BUTTON_MAX_LABEL_LENGTH) || !isShortText(kind) || !isShortText(color)) return fail('invalid_field')
        if (icon !== undefined && !isButtonIcon(icon)) return fail('invalid_field')
        if (image !== undefined && !isBase64(image, BUTTON_MAX_IMAGE_CHARS)) return fail('invalid_field')
        if (hint !== undefined && !isShownText(hint, BUTTON_MAX_HINT_LENGTH)) return fail('invalid_field')
        list.push({ id, label, kind, color, ...(icon !== undefined && { icon }), ...(image !== undefined && { image }), ...(hint !== undefined && { hint }) })
      }
      return ok({ type: 'buttons.state', buttons: list })
    }
    case 'buttons.result': {
      const { req, id, ok: done, error } = value
      if (!isPositiveInteger(req) || !isButtonId(id) || typeof done !== 'boolean') return fail('invalid_field')
      if (error !== undefined && !isShortText(error)) return fail('invalid_field')
      return ok({ type: 'buttons.result', req, id, ok: done, ...(error !== undefined && { error }) })
    }
    case 'media.state': {
      const { session, volume, error } = value
      let cleanSession: MediaSession | null = null
      if (session !== null) {
        if (!isRecord(session)) return fail('invalid_field')
        const { title, artist, album, status, positionMs, durationMs, canPlay, canPause, canNext, canPrevious, canSeek, art } = session
        if (!isShownText(title, MEDIA_MAX_TEXT_LENGTH) || !isShortText(status)) return fail('invalid_field')
        if (artist !== undefined && !isShownText(artist, MEDIA_MAX_TEXT_LENGTH)) return fail('invalid_field')
        if (album !== undefined && !isShownText(album, MEDIA_MAX_TEXT_LENGTH)) return fail('invalid_field')
        if (positionMs !== undefined && !(isIndex(positionMs) && positionMs <= MEDIA_MAX_POSITION_MS)) return fail('invalid_field')
        if (durationMs !== undefined && !(isIndex(durationMs) && durationMs <= MEDIA_MAX_POSITION_MS)) return fail('invalid_field')
        if (![canPlay, canPause, canNext, canPrevious, canSeek].every((b) => typeof b === 'boolean')) return fail('invalid_field')
        if (art !== undefined && !isArtId(art)) return fail('invalid_field')
        cleanSession = {
          title,
          ...(artist !== undefined && { artist }),
          ...(album !== undefined && { album }),
          status,
          ...(positionMs !== undefined && { positionMs }),
          ...(durationMs !== undefined && { durationMs }),
          canPlay: canPlay as boolean,
          canPause: canPause as boolean,
          canNext: canNext as boolean,
          canPrevious: canPrevious as boolean,
          canSeek: canSeek as boolean,
          ...(art !== undefined && { art }),
        }
      }
      let cleanVolume: MediaVolume | null = null
      if (volume !== null) {
        if (!isRecord(volume)) return fail('invalid_field')
        const { level, muted } = volume
        if (!(isIndex(level) && level <= 100) || typeof muted !== 'boolean') return fail('invalid_field')
        cleanVolume = { level, muted }
      }
      if (error !== undefined && !isShortText(error)) return fail('invalid_field')
      return ok({ type: 'media.state', session: cleanSession, volume: cleanVolume, ...(error !== undefined && { error }) })
    }
    case 'media.art': {
      const { id, mime, data } = value
      return isArtId(id) && mime === 'image/jpeg' && isBase64(data, MEDIA_MAX_ART_CHARS) ? ok({ type: 'media.art', id, mime, data }) : fail('invalid_field')
    }
    case 'power.state': {
      const { enabled, actions, pending } = value
      if (typeof enabled !== 'boolean' || !Array.isArray(actions) || actions.length > 16 || !actions.every(isShortText)) return fail('invalid_field')
      let cleanPending: { action: 'restart' | 'shutdown'; remainingMs: number } | undefined
      if (pending !== undefined) {
        if (!isRecord(pending) || (pending.action !== 'restart' && pending.action !== 'shutdown') || !isIndex(pending.remainingMs)) return fail('invalid_field')
        cleanPending = { action: pending.action, remainingMs: pending.remainingMs }
      }
      return ok({ type: 'power.state', enabled, actions: [...actions], ...(cleanPending && { pending: cleanPending }) })
    }
    case 'power.result': {
      const { action, ok: done, error } = value
      if (!isShortText(action) || typeof done !== 'boolean') return fail('invalid_field')
      if (error !== undefined && !isShortText(error)) return fail('invalid_field')
      return ok({ type: 'power.result', action, ok: done, ...(error !== undefined && { error }) })
    }
    default:
      return typeof value.type === 'string' ? fail('unknown_type') : fail('invalid_field')
  }
}

/** M2.5: a button's id: exactly BUTTON_ID_CHARS base64url characters (made by the PC). */
export function isButtonId(value: unknown): value is string {
  return typeof value === 'string' && value.length === BUTTON_ID_CHARS && /^[A-Za-z0-9_-]+$/.test(value)
}

function isArtId(value: unknown): value is string {
  return typeof value === 'string' && /^[A-Za-z0-9_-]{1,64}$/.test(value)
}

function isBase64(value: unknown, max: number): value is string {
  return typeof value === 'string' && value.length >= 4 && value.length <= max && value.length % 4 === 0 && /^[A-Za-z0-9+/]+={0,2}$/.test(value)
}

/**
 * M2.5: words from the PC shown as they are (a label, a title): 1 to `max` characters, without control characters or ones
 * that reorder or hide text (joiners stay, so emoji sequences are whole).
 */
function isShownText(value: unknown, max: number): value is string {
  return (
    typeof value === 'string' &&
    value.length >= 1 &&
    value.length <= max &&
    // eslint-disable-next-line no-control-regex -- control characters are exactly what shown text may not hold.
    !/[\u0000-\u001f\u007f-\u009f\u200b\u200e\u200f\u202a-\u202e\u2066-\u2069\ufeff]/.test(value)
  )
}

/**
 * M2.4: a name for a file from the PC: 1 to FILE_MAX_NAME_LENGTH characters, never a path, a control character or a
 * character that reorders or hides text (bidi controls, zero-width marks).
 */
export function isFileName(value: unknown): value is string {
  return (
    typeof value === 'string' &&
    value.length >= 1 &&
    value.length <= FILE_MAX_NAME_LENGTH &&
    value.trim() === value &&
    // eslint-disable-next-line no-control-regex -- control characters are exactly what a file name may not hold.
    !/[\u0000-\u001f\u007f-\u009f\u200b-\u200f\u202a-\u202e\u2060-\u2069\ufeff/\\]/.test(value) &&
    value !== '.' &&
    value !== '..'
  )
}

/** A code or word from the PC: a string, and short (never shown as anything but our own words for it). */
function isShortText(value: unknown): value is string {
  return typeof value === 'string' && value.length <= 64
}

/** Only the fields this page knows, so nothing else a host sends is kept. */
function cleanDisplays(displays: ScreenDisplay[]): ScreenDisplay[] {
  return displays.map(({ width, height, primary }) => ({ width, height, primary }))
}

function isDisplayList(value: unknown): value is ScreenDisplay[] {
  return (
    Array.isArray(value) &&
    value.length <= SCREEN_MAX_DISPLAYS &&
    value.every((d) => isRecord(d) && isPositiveInteger(d.width) && isPositiveInteger(d.height) && typeof d.primary === 'boolean')
  )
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

function isIndex(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value >= 0
}

export function isTransferId(value: unknown): value is string {
  return typeof value === 'string' && value.length <= MAX_TRANSFER_ID_LENGTH && /^[A-Za-z0-9_-]+$/.test(value)
}
