import { describe, expect, it } from 'vitest'
import { LatencyTracker } from './latency'
import { pointerDelta, scrollDelta } from './pointerMath'
import { DEFAULT_SETTINGS, sanitize } from './settings'

describe('pointerDelta', () => {
  const settings = { pointerSpeed: 1.5, acceleration: 1 }

  it('maps slow movement linearly for precise aiming', () => {
    expect(pointerDelta(2, 0, 16, settings)).toEqual({ dx: 3, dy: 0 })
  })

  it('accelerates fast movement up to (1 + acceleration)x', () => {
    expect(pointerDelta(40, 0, 16, settings)).toEqual({ dx: 120, dy: 0 })
  })

  it('is linear when acceleration is off', () => {
    expect(pointerDelta(40, -20, 16, { pointerSpeed: 2, acceleration: 0 })).toEqual({ dx: 80, dy: -40 })
  })
})

describe('scrollDelta (positive dy scrolls towards the end of the content)', () => {
  it('with natural scrolling, content follows the fingers', () => {
    expect(scrollDelta(0, -10, { scrollSpeed: 2, naturalScroll: true })).toEqual({ dx: -0, dy: 20 })
  })

  it('with traditional scrolling, the direction is inverted', () => {
    expect(scrollDelta(5, -10, { scrollSpeed: 2, naturalScroll: false })).toEqual({ dx: 10, dy: -20 })
  })
})

describe('LatencyTracker', () => {
  it('reports nearest-rank median and 95th percentile', () => {
    const tracker = new LatencyTracker()
    for (let ms = 100; ms >= 1; ms--) tracker.add(ms)
    expect(tracker.summary()).toEqual({ medianMs: 50, p95Ms: 95, samples: 100 })
  })

  it('keeps only the most recent samples', () => {
    const tracker = new LatencyTracker(3)
    for (const ms of [500, 10, 20, 30, Number.NaN, -1]) tracker.add(ms)
    expect(tracker.summary()).toEqual({ medianMs: 20, p95Ms: 30, samples: 3 })
  })
})

describe('settings', () => {
  it('falls back to defaults and clamps stored values', () => {
    expect(sanitize(null)).toEqual(DEFAULT_SETTINGS)
    expect(sanitize({ pointerSpeed: 99, acceleration: -5, scrollSpeed: 'fast', naturalScroll: false })).toEqual({
      ...DEFAULT_SETTINGS,
      pointerSpeed: 4,
      acceleration: 0,
      naturalScroll: false,
    })
  })
})
