import { useMemo, useState, useSyncExternalStore } from 'react'
import { createPortal } from 'react-dom'
import type { KeyboardController } from '../keyboardController'
import { MORE_PAGES, noticeText, type ActionSet, type MoreItem, type MorePage } from '../keyboardUi'
import { MoreButton, Press } from './Press'

interface ActionLibraryProps {
  keyboard: KeyboardController
  disabled: boolean
  /** The first page, open by default (the Actions panel's quick actions); keyboard mode has its key strip instead. */
  quick?: ActionSet
  /** Show the keys under the first page's actions (Copy · Ctrl+C); off where rows are too short (keyboard mode). */
  hints?: boolean
  /** A close button after the tabs (keyboard mode's sheet over the touchpad). */
  onClose?: () => void
}

const itemKey = (item: MoreItem) => (item.kind === 'key' ? item.key : item.entry.id)

/**
 * The complete action library (M1.2's More sheet): Shortcuts, Keys, F1–F12 and Media, with an
 * optional set of quick actions above it. Every button acts on touch-down without taking the focus, so
 * in keyboard mode the iPhone keyboard stays open.
 */
export function ActionLibrary({ keyboard, disabled, quick, hints = true, onClose }: ActionLibraryProps) {
  // The quick actions are the first page, open by default: one tap away, and never shown twice.
  const pages = useMemo<readonly MorePage[]>(() => (quick ? [{ id: quick.id, label: quick.label, columns: 3, items: quick.items }, ...MORE_PAGES] : MORE_PAGES), [quick])
  const [pageId, setPageId] = useState(pages[0]!.id)
  const page = pages.find((p) => p.id === pageId) ?? pages[0]!
  return (
    <>
      <div className="keyboard-more-tabs" role="tablist">
        {pages.map((p) => (
          <Press key={p.id} className="keyboard-more-tab" label={p.label} role="tab" selected={p.id === page.id} onDown={() => setPageId(p.id)}>
            {p.label}
          </Press>
        ))}
        {onClose && (
          <Press className="keyboard-more-close" label="Close" onDown={onClose}>
            <svg viewBox="0 0 24 24" width="18" height="18" aria-hidden="true">
              <path d="M6 6l12 12M18 6L6 18" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" />
            </svg>
          </Press>
        )}
      </div>
      <div className="keyboard-more-grid" data-page={page.id} style={{ gridTemplateColumns: `repeat(${page.columns}, minmax(0, 1fr))` }} role="tabpanel">
        {page.items.map((item) => (
          <MoreButton key={itemKey(item)} item={item} keyboard={keyboard} disabled={disabled} hint={hints && quick !== undefined && page.id === quick.id} />
        ))}
      </div>
    </>
  )
}

/** The keyboard's latest notice (a refusal, a paste hint), over the bottom of the touchpad; never the text. */
export function KeyboardNotice({ keyboard, padArea }: { keyboard: KeyboardController; padArea: HTMLElement | null }) {
  const state = useSyncExternalStore(keyboard.subscribe, keyboard.getSnapshot)
  if (!padArea || !state.notice) return null
  return createPortal(
    <p key={state.notice.id} className="keyboard-notice" role="status">
      {noticeText(state.notice.notice)}
    </p>,
    padArea,
  )
}
