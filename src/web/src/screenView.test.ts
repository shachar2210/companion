import { describe, expect, it } from 'vitest'
import { clampView, fitSize, fitView, maxScale, panBy, resizeView, toggleZoom, zoomAt } from './screenView'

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
