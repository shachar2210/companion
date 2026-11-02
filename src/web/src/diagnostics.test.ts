import { describe, expect, it } from 'vitest'
import { Diagnostics, type PongSample } from './diagnostics'

function setup() {
  let wall = 1_000_000
  const diagnostics = new Diagnostics({ wallClock: () => wall, notifyDelayMs: 0 })
  diagnostics.setEnabled(true)
  return {
    diagnostics,
    advance: (ms: number) => {
      wall += ms
    },
    snapshot: () => diagnostics.getSnapshot(),
  }
}

/** A pong whose ping left the phone at `sentAt` and spent `up`/`down` ms in the network (host clock offset 50 000 ms). */
function pong(sentAt: number, up: number, down: number, extra: Partial<PongSample> = {}): PongSample {
  const hostReceived = 50_000 + sentAt + up
  return {
    pingSentAt: sentAt,
    receivedAt: hostReceived,
    sentAt: hostReceived + 0.05,
    pongReceivedAt: sentAt + up + 0.05 + down,
    maxGapMs: 250,
    maxStallMs: 0,
    maxInputMs: 0.03,
    ...extra,
  }
}

describe('Diagnostics', () => {
  it('separates network delay by direction despite the unknown clock offset', () => {
    const t = setup()
    t.diagnostics.recordPong(pong(0, 5, 5))
    t.diagnostics.recordPong(pong(250, 6, 4))
    t.advance(500)
    t.diagnostics.recordPong(pong(500, 605, 5)) // The ping was stuck on its way to the PC.
    t.advance(500)
    t.diagnostics.recordPong(pong(1500, 5, 400)) // The pong was stuck on its way back.

    const s = t.snapshot()
    expect(s.counts['phone-to-pc']).toBe(1)
    expect(s.counts['pc-to-phone']).toBe(1)
    expect(s.recent.map((e) => [e.source, Math.round(e.ms)])).toEqual([
      ['pc-to-phone', 396],
      ['phone-to-pc', 600],
    ])
    expect(s.networkRtt?.maxMs).toBeCloseTo(610, 0)
    expect(s.networkRtt?.medianMs).toBeCloseTo(10, 0)
  })

  it('reports silence at the PC, host stalls and slow Windows input from the pong maxima', () => {
    const t = setup()
    t.diagnostics.recordPong(pong(0, 5, 5, { maxGapMs: 1400, maxStallMs: 180, maxInputMs: 45 }))

    const s = t.snapshot()
    expect(s.counts['no-traffic']).toBe(1)
    expect(s.counts['pc-host']).toBe(1)
    expect(s.counts['windows-input']).toBe(1)
    expect(s.total).toBe(3)
  })

  it('records phone page stalls and send backlogs, ignoring small ones', () => {
    const t = setup()
    t.diagnostics.recordFrameGap(17)
    t.diagnostics.recordInputDelay(30)
    t.diagnostics.recordBacklog(40)
    expect(t.snapshot().total).toBe(0)

    t.diagnostics.recordFrameGap(900)
    t.advance(5000)
    t.diagnostics.recordInputDelay(300)
    t.diagnostics.recordBacklog(1200)
    expect(t.snapshot().counts['phone-browser']).toBe(2)
    expect(t.snapshot().counts['send-backlog']).toBe(1)
  })

  it('merges one long freeze seen in consecutive samples into one event', () => {
    const t = setup()
    t.diagnostics.recordPong(pong(0, 5, 5))
    for (const [sentAt, up] of [[250, 1300], [500, 1050], [750, 800]] as const) {
      t.advance(100)
      t.diagnostics.recordPong(pong(sentAt, up, 5))
    }
    const s = t.snapshot()
    expect(s.counts['phone-to-pc']).toBe(1)
    expect(s.recent[0]?.ms).toBe(1295)
  })

  it('records nothing while disabled, and turning it off clears the data', () => {
    const t = setup()
    t.diagnostics.recordFrameGap(900)
    t.diagnostics.setEnabled(false)
    expect(t.snapshot()).toMatchObject({ enabled: false, total: 0, samples: 0 })
    t.diagnostics.recordFrameGap(900)
    t.diagnostics.recordPong(pong(0, 5, 5))
    expect(t.snapshot()).toMatchObject({ total: 0, samples: 0 })
  })

  it('never stores anything but timings', () => {
    const t = setup()
    t.diagnostics.recordPong(pong(0, 5, 5))
    t.diagnostics.recordFrameGap(900)
    expect(t.diagnostics.report()).toMatch(/^Companion diagnostics \(1 pings\)/)
    expect(JSON.stringify(t.snapshot())).not.toMatch(/dx|dy|x"|y"/)
  })
})
