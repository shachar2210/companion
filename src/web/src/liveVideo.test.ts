import { describe, expect, it } from 'vitest'
import { LiveVideoClient, avcDescription, codecString, splitAnnexB, toAvcc, type DecodedFrame, type LiveDecoder, type LiveEnvironment } from './liveVideo'
import type { ClientMessage } from './protocol'

const SPS = [0x67, 0x42, 0xc0, 0x1f, 0xda, 0x01, 0x40]
const PPS = [0x68, 0xce, 0x3c, 0x80]
/** A key frame (SPS, PPS, IDR slice) and a delta frame (non-IDR slice), Annex B. */
const KEY = new Uint8Array([0, 0, 0, 1, ...SPS, 0, 0, 0, 1, ...PPS, 0, 0, 1, 0x65, 0x88, 0x84, 0x21])
const DELTA = new Uint8Array([0, 0, 1, 0x41, 0x9a, 0x02, 0x03])

function setup(supported = true) {
  let now = 0
  const sent: ClientMessage[] = []
  const decoders: FakeDecoder[] = []
  const drawn: number[] = []
  const env: LiveEnvironment = {
    supported: () => supported,
    createDecoder: (output, error) => {
      const decoder = new FakeDecoder(output, error)
      decoders.push(decoder)
      return decoder
    },
    now: () => now,
  }
  const live = new LiveVideoClient((m) => sent.push(m), env)
  live.attachDrawer((frame) => drawn.push(frame.timestamp / 1000))
  /** The PC sends frame `seq` (in parts of at most 32 KB). */
  const frame = (seq: number, key: boolean, data = key ? KEY : DELTA) => {
    live.handle({ type: 'live.frame', seq, key, bytes: data.length, parts: 1 })
    live.binary(data.slice().buffer)
  }
  const running = () => live.handle({ type: 'live.state', state: 'running', display: 0, width: 1280, height: 720, quality: '720p', encoder: 'test' })
  return { live, sent, decoders, drawn, frame, running, advance: (ms: number) => void (now += ms), snapshot: () => live.getSnapshot() }
}

class FakeDecoder implements LiveDecoder {
  state = 'unconfigured'
  configs: { codec: string; description: Uint8Array }[] = []
  chunks: { type: 'key' | 'delta'; timestamp: number; data: Uint8Array }[] = []
  private readonly output: (frame: DecodedFrame) => void
  readonly fail: (error: unknown) => void
  constructor(output: (frame: DecodedFrame) => void, fail: (error: unknown) => void) {
    this.output = output
    this.fail = fail
  }
  configure(config: { codec: string; description: Uint8Array }) {
    this.configs.push(config)
    this.state = 'configured'
  }
  decode(chunk: { type: 'key' | 'delta'; timestamp: number; data: Uint8Array }) {
    this.chunks.push(chunk)
  }
  /** The decoder hands over the oldest chunk as a frame. */
  emit() {
    const chunk = this.chunks.shift()!
    let closed = false
    this.output({ timestamp: chunk.timestamp, displayWidth: 1280, displayHeight: 720, close: () => void (closed = true) })
    return () => closed
  }
  close() {
    this.state = 'closed'
  }
}

describe('H.264 for WebCodecs (M2.2)', () => {
  it('splits Annex B into NAL units (3- and 4-byte start codes) and writes them with 4-byte lengths', () => {
    const units = splitAnnexB(KEY)
    expect(units.map((u) => u[0]! & 0x1f)).toEqual([7, 8, 5])
    expect([...units[0]!]).toEqual(SPS)
    const avcc = toAvcc([units[2]!])
    expect([...avcc]).toEqual([0, 0, 0, 4, 0x65, 0x88, 0x84, 0x21])
  })

  it('describes the stream from its SPS and PPS: the avcC record and the codec string', () => {
    expect(codecString(new Uint8Array(SPS))).toBe('avc1.42c01f') // Constrained Baseline, level 3.1.
    const description = avcDescription(new Uint8Array(SPS), new Uint8Array(PPS))
    expect([...description.slice(0, 8)]).toEqual([1, 0x42, 0xc0, 0x1f, 0xff, 0xe1, 0, SPS.length])
    expect([...description.slice(8 + SPS.length)]).toEqual([1, 0, PPS.length, ...PPS])
  })
})

describe('Live video on the phone (M2.2)', () => {
  it('starts, configures the decoder from the first key frame, draws each decoded frame and acknowledges it', () => {
    const t = setup()
    t.live.start(1, '1080p')
    expect(t.sent).toEqual([{ type: 'live.start', display: 1, quality: '1080p' }])
    expect(t.snapshot()).toMatchObject({ state: 'starting', display: 1, quality: '1080p' })
    t.running()
    expect(t.snapshot()).toMatchObject({ state: 'running', width: 1280, height: 720, encoder: 'test' })

    t.frame(1, true)
    const decoder = t.decoders[0]!
    expect(decoder.configs[0]!.codec).toBe('avc1.42c01f')
    // Parameter sets travel in the description; the chunk holds the slice, length-prefixed.
    expect(decoder.chunks[0]).toMatchObject({ type: 'key', timestamp: 1000 })
    expect([...decoder.chunks[0]!.data]).toEqual([0, 0, 0, 4, 0x65, 0x88, 0x84, 0x21])
    t.advance(12)
    const closed = decoder.emit()
    expect(closed()).toBe(true) // Drawn, then let go at once.
    expect(t.drawn).toEqual([1])
    expect(t.sent.at(-1)).toEqual({ type: 'live.ack', seq: 1 })
    expect(t.snapshot()).toMatchObject({ shownSeq: 1, decodeMs: 12 })

    t.frame(2, false)
    expect(decoder.chunks[0]).toMatchObject({ type: 'delta', timestamp: 2000 })
    decoder.emit()
    expect(t.snapshot().shownSeq).toBe(2)
    expect(t.sent.at(-1)).toEqual({ type: 'live.ack', seq: 2 })
  })

  it('a frame it cannot decode yet (no key frame) is acknowledged, dropped, and a key frame is asked for once', () => {
    const t = setup()
    t.live.start(0, '720p')
    t.running()
    t.frame(1, false)
    t.frame(2, false)
    expect(t.sent.filter((m) => m.type === 'live.key')).toHaveLength(1)
    expect(t.sent.filter((m) => m.type === 'live.ack').map((m) => (m as { seq: number }).seq)).toEqual([1, 2])
    expect(t.drawn).toEqual([])
    t.frame(3, true)
    t.decoders[0]!.emit()
    expect(t.drawn).toEqual([3])
  })

  it('a decoder error starts over from the next key frame', () => {
    const t = setup()
    t.live.start(0, '720p')
    t.running()
    t.frame(1, true)
    t.decoders[0]!.fail(new Error('decode'))
    expect(t.decoders[0]!.state).toBe('closed')
    expect(t.sent.at(-1)).toEqual({ type: 'live.key' })
    t.frame(2, false) // Still no key frame: acknowledged and dropped.
    expect(t.decoders).toHaveLength(1)
    t.frame(3, true)
    expect(t.decoders).toHaveLength(2)
    t.decoders[1]!.emit()
    expect(t.snapshot().shownSeq).toBe(3)
  })

  it('a part of the wrong size, or parts that do not add up, ask for a key frame and decode nothing', () => {
    const t = setup()
    t.live.start(0, '720p')
    t.running()
    t.live.handle({ type: 'live.frame', seq: 1, key: true, bytes: 10, parts: 1 })
    t.live.binary(new ArrayBuffer(9))
    expect(t.decoders).toHaveLength(0)
    expect(t.sent.at(-1)).toEqual({ type: 'live.key' })
  })

  it('stopping, the background and a disconnection end it at once; late frames and answers change nothing', () => {
    for (const end of ['stop', 'hidden', 'disconnect'] as const) {
      const t = setup()
      t.live.start(0, '720p')
      t.running()
      t.frame(1, true)
      const decoder = t.decoders[0]!
      if (end === 'stop') t.live.stop()
      if (end === 'hidden') t.live.pageHidden()
      if (end === 'disconnect') t.live.sessionEnded()
      expect(decoder.state).toBe('closed')
      if (end !== 'disconnect') expect(t.sent.at(-1)).toEqual({ type: 'live.stop' })
      expect(t.snapshot().state).toBe(end === 'disconnect' ? 'stopped' : 'off')
      expect(t.snapshot().reason).toBe(end === 'hidden' ? 'background' : end === 'disconnect' ? 'disconnected' : null)
      expect(t.live.active).toBe(false)
      const count = t.sent.length
      t.frame(2, true)
      t.live.handle({ type: 'live.state', state: 'running', display: 0, width: 1280, height: 720, quality: '720p' })
      expect(t.decoders).toHaveLength(1)
      expect(t.sent).toHaveLength(count)
    }
  })

  it('paused while the PC is locked, then running again from a key frame; stopped by the PC says why', () => {
    const t = setup()
    t.live.start(0, '720p')
    t.running()
    t.frame(1, true)
    t.live.handle({ type: 'live.state', state: 'paused', display: 0, width: 0, height: 0, quality: '720p', reason: 'locked' })
    expect(t.snapshot()).toMatchObject({ state: 'paused', reason: 'locked' })
    expect(t.decoders[0]!.state).toBe('closed')
    t.running()
    t.frame(2, false)
    expect(t.decoders).toHaveLength(1) // Waits for the key frame.
    t.frame(3, true)
    expect(t.decoders).toHaveLength(2)
    t.live.handle({ type: 'live.state', state: 'stopped', display: 0, width: 0, height: 0, quality: '720p', reason: 'disabled' })
    expect(t.snapshot()).toMatchObject({ state: 'stopped', reason: 'disabled' })
    expect(t.live.active).toBe(false)
  })

  it('without WebCodecs it says so and asks the PC for nothing', () => {
    const t = setup(false)
    expect(t.live.supported).toBe(false)
    t.live.start(0, '720p')
    expect(t.sent).toEqual([])
    expect(t.snapshot()).toMatchObject({ state: 'stopped', reason: 'unsupported' })
  })

  it('measures the frames drawn a second', () => {
    const t = setup()
    t.live.start(0, '720p')
    t.running()
    for (let seq = 1; seq <= 31; seq++) {
      t.frame(seq, seq === 1)
      t.decoders[0]!.emit()
      t.advance(33)
    }
    expect(t.snapshot().fps).toBeGreaterThan(28)
    expect(t.snapshot().fps).toBeLessThan(32)
  })
})
