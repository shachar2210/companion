import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import fixtures from '../../shared/protocol/fixtures/protocol-v1.json'
import { MAX_TRANSFER_TEXT_BYTES, PART_TEXT_BYTES, type ClientMessage, type HostMessage } from './protocol'
import { TransferClient, cleanText, escapedLength, httpUrl, splitText, utf8Length } from './transfer'

const hebrew = 'שלום עולם'
const SURROGATE_HIGH = String.fromCharCode(0xd83d)
const SURROGATE_LOW = String.fromCharCode(0xdc4b)

describe('splitting text into parts', () => {
  const samples = [
    '',
    'plain ascii',
    hebrew,
    'emoji 👋🏽 family 👨‍👩‍👧 flag 🇮🇱',
    'line one\nline two\r\nline three',
    'quotes " backslash \\ tab \t',
    `controls ${String.fromCharCode(1)}${String.fromCharCode(7)} done`,
  ]

  it.each(samples)('rejoins exactly: %j', (text) => {
    const parts = splitText(text, 7)
    expect(parts.join('')).toBe(text)
    for (const part of parts) expect(part).toBe(cleanText(part)) // No split surrogate pair.
  })

  it('keeps every part within the escaped size limit, measured like JSON.stringify', () => {
    const text = `${hebrew} 👋 "q" \\ x\n${String.fromCharCode(1)}`.repeat(20000)
    const parts = splitText(text)
    expect(parts.length).toBeGreaterThan(16)
    for (const part of parts) {
      const escaped = new TextEncoder().encode(JSON.stringify(part)).length - 2
      expect(escaped).toBeLessThanOrEqual(PART_TEXT_BYTES)
    }
  })

  it('measures escapes exactly as JSON.stringify writes them', () => {
    for (const character of ['"', '\\', '\n', '\t', String.fromCharCode(1), '/', 'a', 'ש', '€', '👋', String.fromCharCode(0x2028)]) {
      const stringified = new TextEncoder().encode(JSON.stringify(character)).length - 2
      expect(escapedLength(character.codePointAt(0)!), JSON.stringify(character)).toBe(stringified)
    }
  })

  it('splits empty text into one empty part', () => {
    expect(splitText('')).toEqual([''])
  })

  it('agrees with the host on the size of the fixture texts', () => {
    for (const { message } of fixtures.clientToHost.valid.filter((c) => c.message.type === 'transfer.text')) {
      const text = (message as { text: string }).text
      expect(utf8Length(text)).toBe(new TextEncoder().encode(text).length)
    }
  })
})

describe('text helpers', () => {
  it('replaces lone surrogates and removes NUL', () => {
    expect(cleanText(`a${SURROGATE_HIGH}b${String.fromCharCode(0)}c`)).toBe(`a${String.fromCharCode(0xfffd)}bc`)
    expect(cleanText(`ok ${SURROGATE_HIGH}${SURROGATE_LOW}`)).toBe('ok 👋')
  })

  it.each([
    ['https://example.com/a?b=1', 'https://example.com/a?b=1'],
    ['  http://example.com  ', 'http://example.com/'],
    ['javascript:alert(1)', null],
    ['data:text/html,hi', null],
    ['https://example.com/a b', null],
    ['see https://example.com', null],
    ['example.com', null],
    ['', null],
  ])('recognizes only a single http(s) URL: %j', (text, expected) => {
    expect(httpUrl(text)).toBe(expected)
  })
})

class FakePort {
  sent: ClientMessage[] = []
  buffered = 0
  send = (message: ClientMessage) => {
    this.sent.push(message)
  }
  bufferedAmount = () => this.buffered
  last<T extends ClientMessage['type']>(type: T): Extract<ClientMessage, { type: T }> {
    return this.sent.filter((m) => m.type === type).at(-1) as Extract<ClientMessage, { type: T }>
  }
}

type TransferMessage = Extract<HostMessage, { type: 'transfer.text' | 'transfer.ack' | 'transfer.result' }>

function setup({ available = true } = {}) {
  const port = new FakePort()
  const frames: (() => void)[] = []
  const client = new TransferClient(port, {
    setTimeout: (callback, ms) => setTimeout(callback, ms),
    clearTimeout: (handle) => clearTimeout(handle as ReturnType<typeof setTimeout>),
    scheduleFrame: (callback) => frames.push(callback),
    now: () => 1000,
  })
  client.sessionStarted(available ? ['clipboard'] : [], available)
  const host = (message: TransferMessage) => client.handle(message)
  const runFrames = () => frames.splice(0).forEach((f) => f())
  return { port, client, host, runFrames, snapshot: () => client.getSnapshot() }
}

beforeEach(() => {
  vi.useFakeTimers()
})

afterEach(() => {
  vi.useRealTimers()
})

describe('sending text to the PC', () => {
  it('sends one part at a time, each after the previous acknowledgement, then waits for the result', () => {
    const t = setup()
    const text = 'x'.repeat(PART_TEXT_BYTES * 2 + 10)
    expect(t.client.send(text, 'clipboard')).toBe(true)

    const first = t.port.last('transfer.text')
    expect(first).toMatchObject({ deliver: 'clipboard', part: 0, parts: 3 })
    expect(t.port.sent).toHaveLength(1)
    t.host({ type: 'transfer.ack', id: first.id, part: 0 })
    expect(t.port.last('transfer.text').part).toBe(1)
    expect(t.snapshot().outgoing).toEqual({ kind: 'sending', deliver: 'clipboard', sent: 1, parts: 3 })
    t.host({ type: 'transfer.ack', id: first.id, part: 1 })
    t.host({ type: 'transfer.ack', id: first.id, part: 2 })
    expect(t.snapshot().outgoing).toEqual({ kind: 'delivering', deliver: 'clipboard' })

    t.host({ type: 'transfer.result', id: first.id, ok: true })
    expect(t.snapshot().outgoing).toEqual({ kind: 'done', deliver: 'clipboard', characters: text.length })
    const sentText = t.port.sent.filter((m) => m.type === 'transfer.text').map((m) => (m as { text: string }).text).join('')
    expect(sentText).toBe(text)
  })

  it('ignores acknowledgements that do not match the part in flight', () => {
    const t = setup()
    t.client.send('y'.repeat(PART_TEXT_BYTES + 1), 'paste')
    const id = t.port.last('transfer.text').id
    t.host({ type: 'transfer.ack', id: 'other', part: 0 })
    t.host({ type: 'transfer.ack', id, part: 1 })
    expect(t.port.sent).toHaveLength(1)
  })

  it('waits while the socket is backed up, so pointer motion is not queued behind a part', () => {
    const t = setup()
    t.port.buffered = 20000
    t.client.send('hello', 'clipboard')
    expect(t.port.sent).toHaveLength(0)
    t.runFrames()
    expect(t.port.sent).toHaveLength(0)
    t.port.buffered = 0
    t.runFrames()
    expect(t.port.last('transfer.text').text).toBe('hello')
  })

  it('reports a warning when the PC could not press Ctrl+V', () => {
    const t = setup()
    t.client.send('text', 'paste')
    const id = t.port.last('transfer.text').id
    t.host({ type: 'transfer.ack', id, part: 0 })
    t.host({ type: 'transfer.result', id, ok: true, warning: 'elevated_target' })
    expect(t.snapshot().outgoing).toEqual({ kind: 'done', deliver: 'paste', characters: 4, warning: 'elevated_target' })
  })

  it('reports the host refusal, keeping its code and size', () => {
    const t = setup()
    t.client.send('text', 'clipboard')
    const id = t.port.last('transfer.text').id
    t.host({ type: 'transfer.result', id, ok: false, error: 'clipboard_busy' })
    expect(t.snapshot().outgoing).toEqual({ kind: 'failed', deliver: 'clipboard', error: 'clipboard_busy' })
  })

  it.each([
    ['', 'clipboard', 'empty'],
    ['x'.repeat(2001), 'type', 'too_long_to_type'],
  ] as const)('refuses locally before sending anything: %#', (text, deliver, error) => {
    const t = setup()
    expect(t.client.send(text, deliver)).toBe(false)
    expect(t.snapshot().outgoing).toMatchObject({ kind: 'failed', error })
    expect(t.port.sent).toHaveLength(0)
  })

  it('refuses text over 256 KB with its size', () => {
    const t = setup()
    const text = 'ש'.repeat(MAX_TRANSFER_TEXT_BYTES / 2 + 1)
    expect(t.client.send(text, 'clipboard')).toBe(false)
    expect(t.snapshot().outgoing).toEqual({ kind: 'failed', deliver: 'clipboard', error: 'too_large', bytes: MAX_TRANSFER_TEXT_BYTES + 2 })
  })

  it('sends nothing when the connection has no clipboard feature (HTTP)', () => {
    const t = setup({ available: false })
    expect(t.client.send('text', 'clipboard')).toBe(false)
    expect(t.client.requestClipboard()).toBe(false)
    expect(t.snapshot().outgoing).toMatchObject({ kind: 'failed', error: 'not_available' })
    expect(t.port.sent).toHaveLength(0)
  })

  it('allows one transfer at a time', () => {
    const t = setup()
    t.client.send('first', 'clipboard')
    expect(t.client.send('second', 'clipboard')).toBe(false)
    expect(t.port.sent).toHaveLength(1)
  })

  it('cancels: tells the host and stops sending', () => {
    const t = setup()
    t.client.send('z'.repeat(PART_TEXT_BYTES + 1), 'clipboard')
    const id = t.port.last('transfer.text').id
    t.client.cancel()
    expect(t.port.last('transfer.cancel')).toEqual({ type: 'transfer.cancel', id })
    t.host({ type: 'transfer.ack', id, part: 0 })
    expect(t.port.sent.filter((m) => m.type === 'transfer.text')).toHaveLength(1)
    expect(t.snapshot().outgoing).toMatchObject({ kind: 'failed', error: 'cancelled' })
  })

  it('gives up after 30 s without an acknowledgement and tells the host', () => {
    const t = setup()
    t.client.send('slow', 'clipboard')
    vi.advanceTimersByTime(29_999)
    expect(t.snapshot().outgoing.kind).toBe('sending')
    vi.advanceTimersByTime(1)
    expect(t.snapshot().outgoing).toMatchObject({ kind: 'failed', error: 'timeout' })
    expect(t.port.last('transfer.cancel')).toBeDefined()
  })

  it('a disconnect fails the transfer; nothing is retried automatically', () => {
    const t = setup()
    t.client.send('x'.repeat(PART_TEXT_BYTES + 1), 'paste')
    t.client.sessionEnded()
    expect(t.snapshot().outgoing).toMatchObject({ kind: 'failed', error: 'disconnected' })
    expect(t.snapshot().available).toBe(false)
    vi.advanceTimersByTime(60_000)
    expect(t.port.sent).toHaveLength(1)
  })

  it('uses ids the protocol accepts, different for every transfer', () => {
    const t = setup()
    const ids = new Set<string>()
    for (let i = 0; i < 50; i++) {
      t.client.send('a', 'clipboard')
      const id = t.port.last('transfer.text').id
      t.host({ type: 'transfer.result', id, ok: true })
      ids.add(id)
      expect(id).toMatch(/^[A-Za-z0-9_-]{1,32}$/)
    }
    expect(ids.size).toBe(50)
  })
})

describe('getting the PC clipboard', () => {
  it('assembles the parts in order, acknowledging each, and keeps only the latest text', () => {
    const t = setup()
    t.client.requestClipboard()
    const id = t.port.last('clipboard.get').id
    expect(t.snapshot().incoming).toEqual({ kind: 'requesting' })

    t.host({ type: 'transfer.text', id, source: 'clipboard', part: 0, parts: 2, text: `${hebrew}\n` })
    expect(t.port.last('transfer.ack')).toEqual({ type: 'transfer.ack', id, part: 0 })
    expect(t.snapshot().incoming).toEqual({ kind: 'receiving', received: 1, parts: 2 })
    t.host({ type: 'transfer.text', id, source: 'clipboard', part: 1, parts: 2, text: 'https://example.com/ 👋' })

    expect(t.port.last('transfer.ack')).toEqual({ type: 'transfer.ack', id, part: 1 })
    expect(t.snapshot().received).toEqual({ text: `${hebrew}\nhttps://example.com/ 👋`, at: 1000 })
    expect(t.snapshot().incoming).toEqual({ kind: 'idle' })
  })

  it.each(['private', 'empty', 'not_text', 'clipboard_busy'])('shows the refusal %s without text', (error) => {
    const t = setup()
    t.client.requestClipboard()
    const id = t.port.last('clipboard.get').id
    t.host({ type: 'transfer.result', id, ok: false, error })
    expect(t.snapshot().incoming).toEqual({ kind: 'failed', error })
    expect(t.snapshot().received).toBeNull()
  })

  it('a part out of order fails the request and cancels it at the host', () => {
    const t = setup()
    t.client.requestClipboard()
    const id = t.port.last('clipboard.get').id
    t.host({ type: 'transfer.text', id, source: 'clipboard', part: 1, parts: 2, text: 'b' })
    expect(t.snapshot().incoming).toEqual({ kind: 'failed', error: 'out_of_order' })
    expect(t.port.last('transfer.cancel')).toEqual({ type: 'transfer.cancel', id })
    expect(t.snapshot().received).toBeNull()
  })

  it('ignores parts of other transfers', () => {
    const t = setup()
    t.client.requestClipboard()
    t.host({ type: 'transfer.text', id: 'stale', source: 'clipboard', part: 0, parts: 1, text: 'old' })
    expect(t.snapshot().received).toBeNull()
    expect(t.port.sent.filter((m) => m.type === 'transfer.ack')).toHaveLength(0)
  })

  it('times out after 30 s without a part', () => {
    const t = setup()
    t.client.requestClipboard()
    vi.advanceTimersByTime(30_000)
    expect(t.snapshot().incoming).toEqual({ kind: 'failed', error: 'timeout' })
  })

  it('a disconnect mid-transfer keeps the previous text and shows nothing partial', () => {
    const t = setup()
    t.client.requestClipboard()
    let id = t.port.last('clipboard.get').id
    t.host({ type: 'transfer.text', id, source: 'clipboard', part: 0, parts: 1, text: 'first' })
    t.client.requestClipboard()
    id = t.port.last('clipboard.get').id
    t.host({ type: 'transfer.text', id, source: 'clipboard', part: 0, parts: 2, text: 'partial' })
    t.client.sessionEnded()

    expect(t.snapshot().incoming).toEqual({ kind: 'failed', error: 'disconnected' })
    expect(t.snapshot().received?.text).toBe('first')
  })

  it('clears the received text on request', () => {
    const t = setup()
    t.client.requestClipboard()
    const id = t.port.last('clipboard.get').id
    t.host({ type: 'transfer.text', id, source: 'clipboard', part: 0, parts: 1, text: 'secret' })
    t.client.clearReceived()
    expect(t.snapshot().received).toBeNull()
  })
})
