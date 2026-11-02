import { describe, expect, it } from 'vitest'
import { DEFAULT_GESTURE_CONFIG, TouchpadGestures, type Gesture, type GestureConfig } from './gestures'

const WINDOW = DEFAULT_GESTURE_CONFIG.doubleTapWindowMs
const click = { type: 'tap', fingers: 1, count: 1 } as const
const doubleClick = { type: 'tap', fingers: 1, count: 2 } as const
const rightClick = { type: 'tap', fingers: 2, count: 1 } as const

// Most tests pin the "exact" mode (clicks held back); instant mode and the scroll zone have their own blocks.
const EXACT: GestureConfig = { ...DEFAULT_GESTURE_CONFIG, deferClicks: true }
const INSTANT: GestureConfig = { ...DEFAULT_GESTURE_CONFIG, deferClicks: false }

function recognizer(config: GestureConfig = EXACT) {
  const gestures: Gesture[] = []
  const pad = new TouchpadGestures((g) => gestures.push(g), config)
  return { pad, gestures }
}

describe('one finger', () => {
  it('a quick touch is a click, sent once the double-tap window has passed', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 120)
    expect(gestures).toEqual([])
    expect(pad.deadline).toBe(120 + WINDOW)

    pad.tick(120 + WINDOW - 1)
    expect(gestures).toEqual([])
    pad.tick(120 + WINDOW)
    expect(gestures).toEqual([click])
    expect(pad.deadline).toBeNull()
  })

  it('with double-tap-to-drag off, a tap clicks immediately', () => {
    const { pad, gestures } = recognizer({ ...EXACT, doubleTapWindowMs: 0 })
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 120)
    expect(gestures).toEqual([click])
    expect(pad.deadline).toBeNull()
  })

  it('a wobble within the tap slop does not nudge the pointer before the click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.move(1, 103, 102, 40)
    pad.up(1, 104, 102, 90)
    pad.tick(90 + WINDOW)
    expect(gestures).toEqual([click])
  })

  it('leaving the tap slop sends the buffered motion, then live motion', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.move(1, 5, 0, 10)
    pad.move(1, 12, 0, 20)
    pad.move(1, 20, 0, 30)
    pad.up(1, 20, 0, 40)
    pad.tick(1000)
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
    pad.tick(1000)
    expect(gestures).toEqual([
      { type: 'move', dx: 5, dy: 0, dtMs: 300 },
      { type: 'move', dx: 1, dy: 0, dtMs: 20 },
    ])
  })

  it('a long press without movement is neither a click nor motion', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 50, 50, 0)
    pad.up(1, 50, 50, 600)
    pad.tick(5000)
    expect(gestures).toEqual([])
  })

  it('cancel discards the touch', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.cancel()
    pad.up(1, 0, 0, 50)
    pad.move(1, 40, 0, 60)
    pad.tick(5000)
    expect(gestures).toEqual([])
  })

  it('losing pointer capture for a tracked finger cancels; for an already lifted one it is ignored', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.up(1, 0, 0, 50)
    pad.lost(1)
    pad.tick(50 + WINDOW)
    pad.down(2, 0, 0, 1000)
    pad.lost(2)
    pad.up(2, 0, 0, 1050)
    pad.tick(5000)
    expect(gestures).toEqual([click])
  })
})

describe('double tap and double-tap-to-drag', () => {
  it('two quick taps are a double click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 104, 98, 150)
    pad.up(2, 104, 98, 230)
    pad.tick(5000)
    expect(gestures).toEqual([doubleClick])
  })

  it('a slow second touch that lifts without moving is still a double click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 200)
    pad.move(2, 103, 101, 400)
    pad.up(2, 103, 101, 700)
    expect(gestures).toEqual([doubleClick])
  })

  it('tap, then touch and move: a drag with the button held until the finger lifts', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 150)
    pad.move(2, 104, 100, 160)
    pad.move(2, 120, 100, 180)
    pad.move(2, 150, 110, 200)
    pad.up(2, 150, 110, 250)
    pad.tick(5000)
    expect(gestures).toEqual([
      { type: 'dragStart', dx: 20, dy: 0 },
      { type: 'move', dx: 20, dy: 0, dtMs: 30 },
      { type: 'move', dx: 30, dy: 10, dtMs: 20 },
      { type: 'dragEnd' },
    ])
  })

  it('a drag can start after holding still (press, think, then move)', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 150)
    pad.move(2, 100, 120, 2000)
    pad.up(2, 100, 120, 2100)
    expect(gestures.map((g) => g.type)).toEqual(['dragStart', 'move', 'dragEnd'])
  })

  it('extra fingers during a drag are ignored; lifting the dragging finger ends it', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 150)
    pad.move(2, 130, 100, 170)
    pad.down(3, 200, 200, 180)
    pad.move(3, 260, 200, 190)
    pad.move(2, 140, 100, 200)
    pad.up(2, 140, 100, 220)
    pad.move(3, 300, 200, 230)
    pad.up(3, 300, 200, 240)
    expect(gestures).toEqual([
      { type: 'dragStart', dx: 30, dy: 0 },
      { type: 'move', dx: 30, dy: 0, dtMs: 20 },
      { type: 'move', dx: 10, dy: 0, dtMs: 30 },
      { type: 'dragEnd' },
    ])
  })

  it('a cancelled drag still releases the button', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 150)
    pad.move(2, 140, 100, 170)
    pad.cancel()
    pad.up(2, 140, 100, 200)
    expect(gestures.map((g) => g.type)).toEqual(['dragStart', 'move', 'dragEnd'])
  })

  it('a second touch far from the tap is the click, followed by normal pointing', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 300, 300, 150)
    expect(gestures).toEqual([click])
    pad.move(2, 320, 300, 170)
    pad.up(2, 320, 300, 190)
    expect(gestures).toEqual([click, { type: 'move', dx: 20, dy: 0, dtMs: 20 }])
  })

  it('a second touch after the window is a separate click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 80 + WINDOW + 50)
    expect(gestures).toEqual([click])
    pad.up(2, 100, 100, 80 + WINDOW + 120)
    pad.tick(10_000)
    expect(gestures).toEqual([click, click])
  })

  it('a triple tap is a double click followed by a click (Windows sees three clicks)', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 60)
    pad.down(2, 100, 100, 120)
    pad.up(2, 100, 100, 180)
    pad.down(3, 100, 100, 240)
    pad.up(3, 100, 100, 300)
    pad.tick(300 + WINDOW)
    expect(gestures).toEqual([doubleClick, click])
  })

  it('a tap followed by a two-finger scroll: the click comes first, then the scroll', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 150)
    pad.down(3, 160, 100, 160)
    pad.move(2, 100, 70, 180)
    pad.move(3, 160, 70, 190)
    expect(gestures[0]).toEqual(click)
    expect(gestures.slice(1).every((g) => g.type === 'scroll')).toBe(true)
  })

  it('turning double-tap-to-drag off releases a waiting tap immediately', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.configure({ doubleTapWindowMs: 0 })
    expect(gestures).toEqual([click])
    expect(pad.deadline).toBeNull()
  })
})

describe('two fingers: right click, scroll and pinch', () => {
  it('a quick two-finger tap is a right click, without waiting', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 160, 100, 25)
    pad.up(1, 100, 101, 110)
    pad.up(2, 160, 100, 130)
    expect(gestures).toEqual([rightClick])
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

  it('scrolling with slightly converging fingers never zooms', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 200, 0)
    pad.down(2, 160, 200, 10)
    for (let i = 1; i <= 10; i++) {
      pad.move(1, 100 + i * 0.4, 200 - i * 8, 10 + i * 16)
      pad.move(2, 160 - i * 0.4, 200 - i * 8, 18 + i * 16)
    }
    expect(gestures.length).toBeGreaterThan(5)
    expect(gestures.every((g) => g.type === 'scroll')).toBe(true)
  })

  it('spreading the fingers zooms in by whole steps', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 140, 100, 10)
    pad.move(2, 160, 100, 30) // span 40 -> 60: log(1.5)/log(1.2) = 2.2 steps
    pad.move(2, 180, 100, 50) // span 80: 3.8 steps
    expect(gestures).toEqual([
      { type: 'zoom', steps: 2 },
      { type: 'zoom', steps: 1 },
    ])
  })

  it('pinching the fingers together zooms out', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 200, 100, 10)
    pad.move(1, 120, 100, 30)
    pad.move(2, 180, 100, 40) // span 100 -> 60: -2.8 steps
    expect(gestures).toEqual([
      { type: 'zoom', steps: -1 },
      { type: 'zoom', steps: -1 },
    ])
  })

  it('jitter around a step boundary does not flicker the zoom', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 200, 100, 10)
    pad.move(2, 221, 100, 30) // level 1.05
    for (const x of [219, 221, 219, 221]) pad.move(2, x, 100, 40)
    expect(gestures).toEqual([{ type: 'zoom', steps: 1 }])
    pad.move(2, 200, 100, 60) // back to the starting spread: level 0
    expect(gestures).toEqual([
      { type: 'zoom', steps: 1 },
      { type: 'zoom', steps: -1 },
    ])
  })

  it('a pinch never turns into a scroll, even if the fingers then move together', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 140, 100, 10)
    pad.move(2, 170, 100, 30)
    pad.move(1, 100, 40, 40)
    pad.move(2, 170, 40, 50)
    expect(gestures.every((g) => g.type === 'zoom')).toBe(true)
  })

  it('lifting one finger after scrolling does not move the pointer or click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 100, 100, 0)
    pad.down(2, 140, 100, 10)
    pad.move(1, 100, 70, 20)
    pad.up(1, 100, 70, 40)
    pad.move(2, 200, 160, 60)
    pad.up(2, 200, 160, 80)
    pad.tick(5000)
    expect(gestures.every((g) => g.type === 'scroll')).toBe(true)
  })

  it('adding a second finger while pointing starts a scroll, never a right click', () => {
    const { pad, gestures } = recognizer()
    pad.down(1, 0, 0, 0)
    pad.move(1, 30, 0, 20)
    pad.down(2, 60, 0, 40)
    pad.up(2, 60, 0, 60)
    pad.up(1, 30, 0, 70)
    pad.tick(5000)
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
    pad.tick(5000)
    expect(gestures).toEqual([])
  })
})

describe("instant clicks (default mode)", () => {
  it("a tap clicks immediately, with nothing more when the window passes", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 90)
    expect(gestures).toEqual([click])
    pad.tick(90 + WINDOW)
    expect(gestures).toEqual([click])
  })

  it("a double tap is two immediate clicks", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 103, 101, 150)
    pad.up(2, 103, 101, 220)
    expect(gestures).toEqual([click, click])
  })

  it("tap, then touch and move: the click, then a drag carrying its direction", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 150)
    pad.move(2, 112, 101, 170)
    pad.up(2, 130, 101, 200)
    expect(gestures).toEqual([
      click,
      { type: "dragStart", dx: 12, dy: 1 },
      { type: "move", dx: 12, dy: 1, dtMs: 20 },
      { type: "move", dx: 18, dy: 0, dtMs: 30 },
      { type: "dragEnd" },
    ])
  })

  it("a cancelled drag still releases the button", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.down(2, 100, 100, 150)
    pad.move(2, 120, 100, 170)
    pad.cancel()
    expect(gestures.map((g) => g.type)).toEqual(["tap", "dragStart", "move", "dragEnd"])
  })

  it("switching from exact to instant sends a held-back click and keeps the tap-drag window", () => {
    const { pad, gestures } = recognizer(EXACT)
    pad.down(1, 100, 100, 0)
    pad.up(1, 100, 100, 80)
    pad.configure({ deferClicks: false })
    expect(gestures).toEqual([click])
    pad.down(2, 100, 100, 150)
    pad.up(2, 100, 100, 200)
    expect(gestures).toEqual([click, click])
  })
})

describe("edge scroll zone", () => {
  it("a vertical slide that starts in the zone scrolls and never moves the pointer", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 370, 300, 0, true)
    pad.move(1, 371, 290, 16)
    pad.move(1, 371, 260, 32)
    pad.up(1, 371, 260, 50)
    expect(gestures).toEqual([
      { type: "zoneScroll", dy: -10 },
      { type: "zoneScroll", dy: -30 },
    ])
  })

  it("a tap in the zone is still a click, and a sideways move is still pointing", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 370, 300, 0, true)
    pad.up(1, 370, 300, 80)
    pad.tick(1000)
    pad.down(2, 370, 300, 1000, true)
    pad.move(2, 350, 302, 1020)
    pad.up(2, 350, 302, 1040)
    expect(gestures).toEqual([click, { type: "move", dx: -20, dy: 2, dtMs: 20 }])
  })

  it("a touch that starts outside the zone keeps pointing when it slides into it", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 200, 300, 0, false)
    pad.move(1, 200, 280, 16)
    pad.move(1, 200, 240, 32)
    expect(gestures.every((g) => g.type === "move")).toBe(true)
  })

  it("a second finger turns a zone touch into a normal two-finger scroll; extra fingers during a zone scroll are ignored", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 370, 300, 0, true)
    pad.down(2, 310, 300, 10)
    pad.move(1, 370, 270, 30)
    pad.move(2, 310, 270, 40)
    pad.up(1, 370, 270, 50)
    pad.up(2, 310, 270, 60)
    expect(gestures.every((g) => g.type === "scroll")).toBe(true)

    const second = recognizer(INSTANT)
    second.pad.down(1, 370, 300, 0, true)
    second.pad.move(1, 370, 280, 16)
    second.pad.down(2, 200, 300, 20)
    second.pad.move(2, 250, 300, 30)
    second.pad.move(1, 370, 270, 40)
    second.pad.cancel()
    expect(second.gestures).toEqual([
      { type: "zoneScroll", dy: -20 },
      { type: "zoneScroll", dy: -10 },
    ])
  })

  it("tap-drag takes precedence over the zone", () => {
    const { pad, gestures } = recognizer(INSTANT)
    pad.down(1, 370, 300, 0, true)
    pad.up(1, 370, 300, 80)
    pad.down(2, 370, 300, 150, true)
    pad.move(2, 370, 270, 170)
    pad.up(2, 370, 270, 190)
    expect(gestures.map((g) => g.type)).toEqual(["tap", "dragStart", "move", "dragEnd"])
  })
})
