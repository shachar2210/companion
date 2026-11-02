import { describe, expect, it } from 'vitest'
import { TouchpadGestures, type Gesture } from './gestures'

function recognizer() {
  const gestures: Gesture[] = []
  const pad = new TouchpadGestures((g) => gestures.push(g))
  return { pad, gestures }
}

describe('one finger', () => {
  it('a quick touch is a tap', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 120)
    expect(gestures).toEqual([{ type: 'tap', fingers: 1 }])
  })

  it('a wobble within the tap slop does not nudge the pointer before the click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.move(1, 103, 102, 40)
    pad.up(1, 104, 102, 90)
    expect(gestures).toEqual([{ type: 'tap', fingers: 1 }])
  })

  it('leaving the tap slop sends the buffered motion, then live motion', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.move(1, 5, 0, 10)
    pad.move(1, 12, 0, 20)
    pad.move(1, 20, 0, 30)
    pad.up(1, 20, 0, 40)
    expect(gestures).toEqual([
      { type: 'move', dx: 12, dy: 0, dtMs: 20 },
      { type: 'move', dx: 8, dy: 0, dtMs: 10 },
    ])
  })

  it('slow, precise movement inside the slop is not lost once the tap window passes', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.move(1, 3, 0, 100)
    pad.move(1, 5, 0, 300)
    pad.move(1, 6, 0, 320)
    pad.up(1, 6, 0, 340)
    expect(gestures).toEqual([
      { type: 'move', dx: 5, dy: 0, dtMs: 300 },
      { type: 'move', dx: 1, dy: 0, dtMs: 20 },
    ])
  })

  it('a long press without movement is neither a click nor motion', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 50, 50, 0)
    pad.up(1, 50, 50, 600)
    expect(gestures).toEqual([])
  })

  it('cancel discards the gesture, including a pending tap', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.cancel()
    pad.up(1, 0, 0, 50)
    pad.move(1, 40, 0, 60)
    expect(gestures).toEqual([])
  })

  it('losing pointer capture for a tracked finger cancels; for an already lifted one it is ignored', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.up(1, 0, 0, 50)
    pad.lost(1)
    pad.down(2, 0, 0, 100)
    pad.lost(2)
    pad.up(2, 0, 0, 150)
    expect(gestures).toEqual([{ type: 'tap', fingers: 1 }])
  })
})

describe('two fingers', () => {
  it('a quick two-finger tap is a right click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 160, 100, 25)
    pad.up(1, 100, 101, 110)
    pad.up(2, 160, 100, 130)
    expect(gestures).toEqual([{ type: 'tap', fingers: 2 }])
  })

  it('a two-finger drag scrolls along the dominant axis', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 140, 100, 10)
    pad.move(1, 100, 80, 20)
    pad.move(2, 145, 80, 30)
    expect(gestures).toEqual([
      { type: 'scroll', dx: 0, dy: -10 },
      { type: 'scroll', dx: 0, dy: -10 },
    ])
  })

  it('lifting one finger after scrolling does not move the pointer or click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 140, 100, 10)
    pad.move(1, 100, 70, 20)
    pad.up(1, 100, 70, 40)
    pad.move(2, 200, 160, 60)
    pad.up(2, 200, 160, 80)
    expect(gestures.every((g) => g.type === 'scroll')).toBe(true)
  })

  it('adding a second finger while pointing starts a scroll, never a right click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.move(1, 30, 0, 20)
    pad.down(2, 60, 0, 40)
    pad.up(2, 60, 0, 60)
    pad.up(1, 30, 0, 70)
    expect(gestures).toEqual([{ type: 'move', dx: 30, dy: 0, dtMs: 20 }])
  })

  it('three fingers are ignored until all lift', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.down(2, 40, 0, 5)
    pad.down(3, 80, 0, 10)
    pad.move(1, 0, 50, 20)
    pad.up(1, 0, 50, 30)
    pad.up(2, 40, 0, 35)
    pad.up(3, 80, 0, 40)
    expect(gestures).toEqual([])
  })
})
