// M2.3: what a drag over the app carries, and the photos a drop brings (App, components/DropOverlay).

/**
 * Whether a drag may carry photos: files, an image, or (as some browsers show it until the drop) nothing yet. Plain text
 * and links aren't photos, so they show no drop area.
 */
export function isFileDrag(transfer: Pick<DataTransfer, 'types'> | null): boolean {
  const types = [...(transfer?.types ?? [])]
  return types.length === 0 || types.includes('Files') || types.some((type) => type.toLowerCase().startsWith('image/'))
}

/** The files a drop carries: its file list, or the file items when a browser fills only those. */
export function filesOfDrop(transfer: Pick<DataTransfer, 'files' | 'items'> | null): File[] {
  if (!transfer) return []
  const files = [...(transfer.files ?? [])]
  if (files.length > 0) return files
  const fromItems: File[] = []
  for (const item of [...(transfer.items ?? [])]) {
    if (item.kind !== 'file') continue
    const file = item.getAsFile()
    if (file) fromItems.push(file)
  }
  return fromItems
}
