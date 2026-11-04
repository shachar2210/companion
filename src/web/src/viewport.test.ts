import { describe, expect, it } from 'vitest'
import { LayoutStore, TYPING_METRICS, typingLayout, watchPadGestures, type FrameScheduler, type VisibleArea } from './viewport'

const area = (height: number, offsetTop = 0, width = 393): VisibleArea => ({ width, height, offsetTop })

/** visualViewport stand-in: change it, and it fires the events Safari would. */
class FakeViewport extends EventTarget {
  width = 393
  height = 695
  offsetTop = 0
  resize(next: Partial<VisibleArea>): void {
    Object.assign(this, next)
    this.dispatchEvent(new Event('resize'))
  }
  scroll(offsetTop: number): void {
    this.offsetTop = offsetTop
    this.dispatchEvent(new Event('scroll'))
  }
}

/** Frames run only when the test says so. */
class ManualFrames implements FrameScheduler {
  private next = 1
  readonly queue = new Map<number, () => void>()
  request = (callback: () => void): number => {
    const id = this.next++
    this.queue.set(id, callback)
    return id
  }
  cancel = (id: number): void => {
    this.queue.delete(id)
  }
  flush(): void {
    const callbacks = [...this.queue.values()]
    this.queue.clear()
    for (const callback of callbacks) callback()
  }
}

function setup() {
  const viewport = new FakeViewport()
  const frames = new ManualFrames()
  const store = new LayoutStore(viewport, frames)
  let notified = 0
  store.subscribe(() => (notified += 1))
  store.start()
  return { viewport, frames, store, notified: () => notified }
}

describe('typing layout', () => {
  it('gives the touchpad all the height the compose row and the strip leave', () => {
    // Heights seen in S2 on the owner's iPhone: keyboard open (two variants) and the emoji keyboard.
    expect(typingLayout(area(365, 330))).toEqual({ top: 330, height: 365, pad: 253, strip: true })
    expect(typingLayout(area(392, 200)).pad).toBe(280)
    expect(typingLayout(area(305, 330)).pad).toBe(193)
    expect(typingLayout(area(312, 330)).pad).toBe(200)
    const overhead = 2 * TYPING_METRICS.padding + TYPING_METRICS.composeRow + TYPING_METRICS.strip + 2 * TYPING_METRICS.gap
    for (const height of [232, 300, 365, 500, 695]) expect(typingLayout(area(height)).pad + overhead).toBe(height)
  })

  it('hides a touchpad too short to use, then the strip, but always keeps the compose row', () => {
    expect(typingLayout(area(232)).pad).toBe(TYPING_METRICS.minPad)
    expect(typingLayout(area(231))).toMatchObject({ pad: 0, strip: true })
    expect(typingLayout(area(106))).toMatchObject({ pad: 0, strip: true })
    expect(typingLayout(area(105))).toMatchObject({ pad: 0, strip: false })
    // Landscape with the keyboard open: S2 saw only 69 px.
    expect(typingLayout(area(69, 0, 852))).toEqual({ top: 0, height: 69, pad: 0, strip: false })
  })

  it('rounds Safari’s fractional values and never goes negative', () => {
    expect(typingLayout(area(364.6, 295.7))).toMatchObject({ top: 296, height: 365, pad: 253 })
    expect(typingLayout(area(0, -5))).toEqual({ top: 0, height: 0, pad: 0, strip: false })
    expect(typingLayout(area(Number.NaN)).pad).toBe(0)
  })

  it('follows other metrics', () => {
    expect(typingLayout(area(400), { padding: 0, gap: 0, composeRow: 50, strip: 50, minPad: 10 }).pad).toBe(300)
  })
})

describe('layout store', () => {
  it('starts from the current visible area, not typing', () => {
    const { store } = setup()
    expect(store.getSnapshot()).toEqual({ typing: false, area: area(695) })
  })

  it('reads viewport changes once per frame and notifies once', () => {
    const { viewport, frames, store, notified } = setup()
    viewport.resize({ height: 365 })
    viewport.scroll(330)
    viewport.resize({ height: 365 })
    expect(store.getSnapshot().area).toEqual(area(695))
    expect(frames.queue.size).toBe(1)
    frames.flush()
    expect(store.getSnapshot().area).toEqual(area(365, 330))
    expect(notified()).toBe(1)
  })

  it('keeps the same snapshot when nothing changed', () => {
    const { viewport, frames, store, notified } = setup()
    const before = store.getSnapshot()
    viewport.resize({})
    frames.flush()
    expect(store.getSnapshot()).toBe(before)
    expect(notified()).toBe(0)
  })

  it('switches typing on and off right away', () => {
    const { store, notified } = setup()
    store.setTyping(true)
    store.setTyping(true)
    expect(store.getSnapshot().typing).toBe(true)
    store.setTyping(false)
    expect(store.getSnapshot().typing).toBe(false)
    expect(notified()).toBe(2)
  })

  it('changes nothing while held (a finger on the pad), then applies the latest state once', () => {
    const { viewport, frames, store, notified } = setup()
    store.setTyping(true)
    viewport.resize({ height: 365 })
    viewport.scroll(330)
    frames.flush()
    expect(notified()).toBe(2)

    store.hold(true)
    viewport.resize({ height: 305 })
    frames.flush()
    store.setTyping(false)
    expect(store.getSnapshot()).toEqual({ typing: true, area: area(365, 330) })
    expect(notified()).toBe(2)

    store.hold(false)
    expect(store.getSnapshot()).toEqual({ typing: false, area: area(305, 330) })
    expect(notified()).toBe(3)
  })

  it('releasing a hold with nothing pending changes nothing', () => {
    const { store, notified } = setup()
    store.hold(true)
    store.hold(false)
    expect(notified()).toBe(0)
    expect(store.isHeld).toBe(false)
  })

  it('with requireKeyboard, pins only while the keyboard is open, and lets go when iOS hides it without a blur', () => {
    const viewport = new FakeViewport()
    const frames = new ManualFrames()
    const store = new LayoutStore(viewport, frames, { requireKeyboard: true })
    store.start()
    const typing = () => store.getSnapshot().typing

    store.setTyping(true)
    expect(typing()).toBe(false) // Focused, but the keyboard isn't up yet: the full layout stays.
    viewport.resize({ height: 392 })
    viewport.scroll(303)
    frames.flush()
    expect(typing()).toBe(true)
    expect(store.keyboardOpen()).toBe(true)
    viewport.resize({ height: 305 }) // The emoji keyboard.
    frames.flush()
    expect(typing()).toBe(true)

    // Back from the background: the keyboard is gone, the field still has the focus.
    viewport.resize({ height: 695, offsetTop: 0 })
    frames.flush()
    expect(typing()).toBe(false)
    viewport.resize({ height: 392, offsetTop: 303 }) // A tap on the field brings it back.
    frames.flush()
    expect(typing()).toBe(true)
    store.setTyping(false)
    expect(typing()).toBe(false)
  })

  it('ignores a small change (a hardware keyboard’s shortcut bar) and a width first seen with the keyboard open', () => {
    const viewport = new FakeViewport()
    const frames = new ManualFrames()
    const store = new LayoutStore(viewport, frames, { requireKeyboard: true })
    store.start()
    store.setTyping(true)
    viewport.resize({ height: 695 - 60 })
    frames.flush()
    expect(store.getSnapshot().typing).toBe(false)

    // Rotated with the keyboard open: no tallest height for this width yet, so the full layout.
    viewport.resize({ width: 852, height: 69 })
    frames.flush()
    expect(store.getSnapshot().typing).toBe(false)
    viewport.resize({ height: 330 }) // The keyboard closed once in landscape...
    frames.flush()
    viewport.resize({ height: 69 }) // ...so now it is recognized.
    frames.flush()
    expect(store.getSnapshot().typing).toBe(true)
  })

  it('stops listening and drops a pending frame', () => {
    const { viewport, frames, store, notified } = setup()
    viewport.resize({ height: 365 })
    store.stop()
    expect(frames.queue.size).toBe(0)
    viewport.resize({ height: 300 })
    frames.flush()
    expect(notified()).toBe(0)
  })
})

describe('touchpad gesture watch', () => {
  const pointer = (type: string, pointerId: number, onPad = true) => Object.assign(new Event(type), { pointerId, onPad })
  const isPad = (event: Event) => (event as Event & { onPad?: boolean }).onPad === true

  function watch() {
    const doc = new EventTarget()
    const win = new EventTarget()
    const calls: boolean[] = []
    const detach = watchPadGestures(doc, isPad, (active) => calls.push(active), win)
    return { doc, win, calls, detach }
  }

  it('reports the first finger down and the last finger up, through two-finger gestures', () => {
    const { doc, calls } = watch()
    doc.dispatchEvent(pointer('pointerdown', 1))
    doc.dispatchEvent(pointer('pointerdown', 2))
    doc.dispatchEvent(pointer('pointerup', 1))
    expect(calls).toEqual([true])
    doc.dispatchEvent(pointer('pointerup', 2))
    expect(calls).toEqual([true, false])
  })

  it('ignores touches elsewhere and ends on cancel or lost capture', () => {
    const { doc, calls } = watch()
    doc.dispatchEvent(pointer('pointerdown', 1, false))
    doc.dispatchEvent(pointer('pointerup', 1, false))
    expect(calls).toEqual([])
    doc.dispatchEvent(pointer('pointerdown', 3))
    doc.dispatchEvent(pointer('pointercancel', 3))
    doc.dispatchEvent(pointer('pointerdown', 4))
    doc.dispatchEvent(pointer('lostpointercapture', 4))
    doc.dispatchEvent(pointer('pointerup', 4))
    expect(calls).toEqual([true, false, true, false])
  })

  it('clears a stuck touch when the window loses the focus, and detaches completely', () => {
    const { doc, win, calls, detach } = watch()
    doc.dispatchEvent(pointer('pointerdown', 1))
    win.dispatchEvent(new Event('blur'))
    expect(calls).toEqual([true, false])
    detach()
    doc.dispatchEvent(pointer('pointerdown', 2))
    win.dispatchEvent(new Event('blur'))
    expect(calls).toEqual([true, false])
  })

  it('clears a touch whose pointerup never comes because the page was hidden', () => {
    const { doc, win, calls } = watch()
    doc.dispatchEvent(pointer('pointerdown', 1))
    doc.dispatchEvent(new Event('visibilitychange'))
    doc.dispatchEvent(pointer('pointerdown', 2))
    win.dispatchEvent(new Event('pagehide'))
    expect(calls).toEqual([true, false, true, false])
  })
})
