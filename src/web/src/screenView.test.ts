import { describe, expect, it } from 'vitest'
import { boxAt, clampView, fitSize, fitView, maxScale, panBy, pictureAt, resizeView, toggleZoom, zoomAt } from './screenView'

const PORTRAIT = { width: 390, height: 700 }
const DESKTOP = { width: 1920, height: 1080 }

describe('Screen Preview zoom and pan (M2.1)', () => {
  it('fits the whole picture, aspect ratio kept, centered', () => {
    expect(fitSize(PORTRAIT, DESKTOP)).toEqual({ width: 390, height: 219.375 })
    expect(fitView(PORTRAIT, DESKTOP)).toEqual({ scale: 1, x: 0, y: (700 - 219.375) / 2 })
    expect(fitSize({ width: 0, height: 0 }, DESKTOP)).toEqual({ width: 1, height: 1 })
  })

  it('a pinch keeps the point under the fingers in place', () => {
    const fit = fitView(PORTRAIT, DESKTOP)
    const at = { x: 100, y: 350 }
    const zoomed = zoomAt(fit, 3, at, PORTRAIT, DESKTOP)
    expect(zoomed.scale).toBe(3)
    // The picture's point that was under (100, 350) is still there.
    const before = { x: (at.x - fit.x) / fit.scale, y: (at.y - fit.y) / fit.scale }
    expect(zoomed.x + before.x * zoomed.scale).toBeCloseTo(at.x)
    expect(zoomed.y + before.y * zoomed.scale).toBeCloseTo(at.y)
  })

  it('never zooms out past the whole picture, and stops where pixels are twice their size', () => {
    const fit = fitView(PORTRAIT, DESKTOP)
    expect(zoomAt(fit, 0.2, { x: 0, y: 0 }, PORTRAIT, DESKTOP)).toEqual(fit)
    const most = maxScale(PORTRAIT, DESKTOP)
    expect(most).toBeCloseTo((2 * 1920) / 390)
    expect(zoomAt(fit, 1000, { x: 10, y: 10 }, PORTRAIT, DESKTOP).scale).toBeCloseTo(most)
    expect(maxScale(PORTRAIT, { width: 200, height: 100 })).toBe(4) // A small picture still zooms 4×.
  })

  it('panning never drags an empty margin into view; a side smaller than the box stays centered', () => {
    const zoomed = zoomAt(fitView(PORTRAIT, DESKTOP), 2, { x: 195, y: 350 }, PORTRAIT, DESKTOP)
    const far = panBy(zoomed, 5000, 5000, PORTRAIT, DESKTOP)
    expect(far.x).toBe(0) // Left edge at the box's left edge.
    expect(far.y).toBe((700 - 219.375 * 2) / 2) // 438.75 high in a 700 box: centered.
    const other = panBy(zoomed, -5000, 0, PORTRAIT, DESKTOP)
    expect(other.x).toBe(390 - 390 * 2)
  })

  it('a double tap zooms in at the tap, and a second one shows the whole picture again', () => {
    const fit = fitView(PORTRAIT, DESKTOP)
    const zoomed = toggleZoom(fit, { x: 300, y: 350 }, PORTRAIT, DESKTOP)
    expect(zoomed.scale).toBe(2.5)
    expect(toggleZoom(zoomed, { x: 0, y: 0 }, PORTRAIT, DESKTOP)).toEqual(fit)
  })

  it('rotating keeps the zoom and the spot in the middle', () => {
    const landscape = { width: 750, height: 340 }
    expect(resizeView(fitView(PORTRAIT, DESKTOP), PORTRAIT, landscape, DESKTOP)).toEqual(fitView(landscape, DESKTOP))
    const zoomed = zoomAt(fitView(PORTRAIT, DESKTOP), 3, { x: 195, y: 350 }, PORTRAIT, DESKTOP)
    const turned = resizeView(zoomed, PORTRAIT, landscape, DESKTOP)
    expect(turned.scale).toBe(3)
    expect(clampView(turned, landscape, DESKTOP)).toEqual(turned)
  })

  it('ignores numbers that are not numbers', () => {
    expect(clampView({ scale: Number.NaN, x: Number.NaN, y: Infinity }, PORTRAIT, DESKTOP)).toEqual(fitView(PORTRAIT, DESKTOP))
  })
})

describe('Screen Preview: a tap on the picture as fractions of it (M2.1, Interact mode)', () => {
  const LANDSCAPE = { width: 844, height: 300 }

  it('maps the whole fitted picture, and nothing in the empty bands beside it', () => {
    const view = fitView(PORTRAIT, DESKTOP) // 390 × 219.375, centered vertically: bands above and below.
    const top = view.y
    expect(pictureAt({ x: 0, y: top }, PORTRAIT, DESKTOP, view)).toEqual({ x: 0, y: 0 })
    expect(pictureAt({ x: 195, y: top + 219.375 / 2 }, PORTRAIT, DESKTOP, view)).toEqual({ x: 0.5, y: 0.5 })
    expect(pictureAt({ x: 195, y: top - 1 }, PORTRAIT, DESKTOP, view)).toBeNull() // The band above.
    expect(pictureAt({ x: 195, y: top + 219.375 }, PORTRAIT, DESKTOP, view)).toBeNull() // Just past the bottom edge.
    expect(pictureAt({ x: 390, y: top + 10 }, PORTRAIT, DESKTOP, view)).toBeNull() // The right edge itself is outside.

    // Turned: the picture is narrower than the box, with bands left and right.
    const wide = fitView(LANDSCAPE, DESKTOP)
    expect(wide.x).toBeGreaterThan(0)
    expect(pictureAt({ x: wide.x - 1, y: 150 }, LANDSCAPE, DESKTOP, wide)).toBeNull()
    expect(pictureAt({ x: wide.x, y: 0 }, LANDSCAPE, DESKTOP, wide)).toEqual({ x: 0, y: 0 })
  })

  it('follows the zoom and the pan exactly: the spot under the finger is the spot sent', () => {
    const fit = fitView(PORTRAIT, DESKTOP)
    const at = { x: 195, y: 350 }
    const before = pictureAt(at, PORTRAIT, DESKTOP, fit)!
    // Zooming keeps the point under the fingers: still the same fraction there, from where the picture is taller than
    // the box (smaller, it is centered instead) up to the most zoom.
    for (const factor of [4, 6, maxScale(PORTRAIT, DESKTOP)]) {
      const zoomed = zoomAt(fit, factor, at, PORTRAIT, DESKTOP)
      const after = pictureAt(at, PORTRAIT, DESKTOP, zoomed)!
      expect(after.x).toBeCloseTo(before.x, 9)
      expect(after.y).toBeCloseTo(before.y, 9)
    }
    // Panned 50 px to the left: the finger now rests on a spot 50 px (in zoomed picture pixels) further right.
    const zoomed = zoomAt(fit, 4, at, PORTRAIT, DESKTOP)
    const panned = panBy(zoomed, -50, 0, PORTRAIT, DESKTOP)
    const moved = pictureAt(at, PORTRAIT, DESKTOP, panned)!
    expect((moved.x - before.x) * fitSize(PORTRAIT, DESKTOP).width * 4).toBeCloseTo(50, 6)
  })

  it('is the exact inverse of where a mark for that spot is drawn', () => {
    for (const view of [fitView(PORTRAIT, DESKTOP), zoomAt(fitView(PORTRAIT, DESKTOP), 7, { x: 300, y: 400 }, PORTRAIT, DESKTOP)]) {
      for (const spot of [{ x: 0.1, y: 0.2 }, { x: 0.5, y: 0.5 }, { x: 0.93, y: 0.71 }]) {
        const at = boxAt(spot, PORTRAIT, DESKTOP, view)
        const back = pictureAt(at, PORTRAIT, DESKTOP, view)
        // Spots outside the zoomed box's visible part still map back (the box clips the drawing, not the math).
        expect(back?.x).toBeCloseTo(spot.x, 9)
        expect(back?.y).toBeCloseTo(spot.y, 9)
      }
    }
  })

  it('does not depend on the picture resolution: a light and a full picture of the same display give the same spot', () => {
    const light = { width: 1920, height: 1080 }
    const full = { width: 3840, height: 2160 }
    const view = zoomAt(fitView(PORTRAIT, light), 3, { x: 200, y: 350 }, PORTRAIT, light)
    expect(pictureAt({ x: 222, y: 333 }, PORTRAIT, full, view)).toEqual(pictureAt({ x: 222, y: 333 }, PORTRAIT, light, view))
  })

  it('keeps the same spot after rotating while zoomed (the view follows the box)', () => {
    const turned = { width: 844, height: 340 }
    const zoomed = zoomAt(fitView(PORTRAIT, DESKTOP), 4, { x: 195, y: 350 }, PORTRAIT, DESKTOP)
    const middle = pictureAt({ x: 195, y: 350 }, PORTRAIT, DESKTOP, zoomed)!
    const after = resizeView(zoomed, PORTRAIT, turned, DESKTOP)
    const same = pictureAt({ x: 422, y: 170 }, turned, DESKTOP, after)!
    expect(same.x).toBeCloseTo(middle.x, 6)
    expect(same.y).toBeCloseTo(middle.y, 6)
  })

  it('a portrait display (taller than wide) maps its own way round', () => {
    const tall = { width: 1080, height: 1920 }
    const view = fitView(PORTRAIT, tall)
    const fit = fitSize(PORTRAIT, tall)
    expect(pictureAt({ x: view.x + fit.width * 0.25, y: view.y + fit.height * 0.75 }, PORTRAIT, tall, view)).toEqual({ x: 0.25, y: 0.75 })
  })
})
