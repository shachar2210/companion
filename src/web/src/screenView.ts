// Screen Preview's zoom and pan (M2.1): pure math for showing a picture in a box. The picture is laid out at its
// "fit" size (whole, aspect ratio kept, centered), then scaled by `scale` around its top-left corner and moved by
// (x, y): CSS `transform: translate(x, y) scale(scale)` with `transform-origin: 0 0`.

export interface Size {
  width: number
  height: number
}

export interface Point {
  x: number
  y: number
}

/** How the picture sits in the box: its top-left corner (box pixels) and its zoom (1 = the whole picture fits). */
export interface View {
  scale: number
  x: number
  y: number
}

/** The picture's size when it fits the box whole (never 0). */
export function fitSize(box: Size, picture: Size): Size {
  if (box.width <= 0 || box.height <= 0 || picture.width <= 0 || picture.height <= 0) return { width: 1, height: 1 }
  const ratio = Math.min(box.width / picture.width, box.height / picture.height)
  return { width: Math.max(1, picture.width * ratio), height: Math.max(1, picture.height * ratio) }
}

/** The most zoom: at least 4×, and enough to see the picture's own pixels at twice their size. */
export function maxScale(box: Size, picture: Size): number {
  const fit = fitSize(box, picture)
  return Math.max(4, (2 * picture.width) / fit.width)
}

/** The whole picture, centered. */
export function fitView(box: Size, picture: Size): View {
  return clampView({ scale: 1, x: 0, y: 0 }, box, picture)
}

/**
 * Keeps the picture where it makes sense: zoom between 1 and {@link maxScale}; a side smaller than the box is centered,
 * a larger one always covers the box (no empty margin can be dragged in).
 */
export function clampView(view: View, box: Size, picture: Size): View {
  const fit = fitSize(box, picture)
  const scale = Math.min(Math.max(Number.isFinite(view.scale) ? view.scale : 1, 1), maxScale(box, picture))
  return { scale, x: clampAxis(view.x, box.width, fit.width * scale), y: clampAxis(view.y, box.height, fit.height * scale) }
}

function clampAxis(position: number, box: number, size: number): number {
  if (size <= box) return (box - size) / 2
  return Math.min(0, Math.max(box - size, Number.isFinite(position) ? position : 0))
}

/** Zooms by `factor` keeping the picture's point under `at` (box pixels) where it is: what a pinch feels like. */
export function zoomAt(view: View, factor: number, at: Point, box: Size, picture: Size): View {
  const scale = Math.min(Math.max(view.scale * factor, 1), maxScale(box, picture))
  const k = scale / view.scale
  return clampView({ scale, x: at.x - (at.x - view.x) * k, y: at.y - (at.y - view.y) * k }, box, picture)
}

export function panBy(view: View, dx: number, dy: number, box: Size, picture: Size): View {
  return clampView({ ...view, x: view.x + dx, y: view.y + dy }, box, picture)
}

/** Double tap: zoomed out, zoom in 2.5× at the tap; zoomed in, back to the whole picture. */
export function toggleZoom(view: View, at: Point, box: Size, picture: Size): View {
  return view.scale > 1.05 ? fitView(box, picture) : zoomAt(view, 2.5, at, box, picture)
}

/** The same spot of the picture after the box changed size (rotation): zoom kept, the center kept in view. */
export function resizeView(view: View, from: Size, to: Size, picture: Size): View {
  if (view.scale <= 1.001) return fitView(to, picture)
  const before = fitSize(from, picture)
  const after = fitSize(to, picture)
  // The picture's point at the old box's center, as a fraction of the picture.
  const fx = (from.width / 2 - view.x) / (before.width * view.scale)
  const fy = (from.height / 2 - view.y) / (before.height * view.scale)
  return clampView({ scale: view.scale, x: to.width / 2 - fx * after.width * view.scale, y: to.height / 2 - fy * after.height * view.scale }, to, picture)
}
