import { useRef, useState, useSyncExternalStore, type ReactNode } from 'react'
import type { HostConnection } from '../connection'
import type { PhotoItem, PhotoSnapshot } from '../photos'
import { doneWords, photosBlocked, problemWords, tileWords } from '../photoWords'

/**
 * Photos and videos to the PC (M2.3; videos M2.4), the Transfer panel's third tab. The iPhone's own picker (the photo
 * library, or the camera) chooses them; dragging them from the Photos app onto Companion does the same (App). Each shows
 * its progress, then a tick; the PC saves them and, when the send is over, shows them as the owner chose there. A lost
 * connection doesn't start a video over: it goes on from what the PC kept. Nothing is kept on this iPhone: the list lives
 * in memory only.
 */
export function PhotosPanel({ connection }: { connection: HostConnection }) {
  const photos = useSyncExternalStore(connection.photos.subscribe, connection.photos.getSnapshot)
  const input = useRef<HTMLInputElement>(null)
  const { items, send } = photos
  const busy = send.kind === 'waiting' || send.kind === 'sending' || send.kind === 'finishing'
  const blocked = photosBlocked(photos)
  // Not while connected without photos (HTTP, or a PC without them): choosing would only fail. While the connection is
  // coming back, choosing works: the photos wait for it.
  const canChoose = !(photos.connected && !photos.available) && photos.enabled !== false

  const chosen = (files: FileList | null) => {
    if (files && files.length > 0) connection.photos.choose([...files])
    if (input.current) input.current.value = '' // Choosing the same photos again is a new choice.
  }

  return (
    <div className="transfer-body photos-body">
      {blocked && (
        <p className="transfer-banner" role="status">
          {blocked}
        </p>
      )}
      {/* A label, not a button that clicks the input: Safari opens its picker only for the user's own tap on it. */}
      <label className="transfer-button primary photo-pick" data-disabled={canChoose ? undefined : 'true'}>
        {PHOTO_ICON}
        <span>{items.length > 0 ? 'Choose more' : 'Choose photos and videos'}</span>
        <input ref={input} type="file" accept={photos.videos === false ? 'image/*' : 'image/*,video/*'} multiple disabled={!canChoose} aria-label="Choose photos and videos to send to the PC" onChange={(e) => chosen(e.target.files)} />
      </label>
      {items.length === 0 ? (
        <p className="transfer-placeholder">
          Choose photos or videos, or drag them here from the Photos app. Your PC saves them and opens them, as set in Companion on the PC (Settings › Photos and videos).
        </p>
      ) : (
        <>
          <ul className="photo-grid" aria-label="Photos and videos for the PC">
            {items.map((item) => (
              <PhotoTile key={item.key} item={item} />
            ))}
          </ul>
          <PhotosStatus
            snapshot={photos}
            busy={busy}
            canRetry={!busy && connection.photos.canRetry}
            onCancel={() => connection.photos.cancel()}
            onRetry={() => connection.photos.retry()}
            onClear={() => connection.photos.clear()}
          />
        </>
      )}
    </div>
  )
}

function PhotoTile({ item }: { item: PhotoItem }) {
  const progress = item.bytes > 0 ? Math.min(1, item.sent / item.bytes) : 0
  // A file this browser can't show as a picture gets the photo glyph, never a broken image.
  const [broken, setBroken] = useState(false)
  return (
    <li className="photo-tile" data-status={item.status} aria-label={`${item.name}: ${tileWords(item)}`}>
      {item.preview && !broken && item.video ? (
        // The first frame, from the file itself (never played): metadata only, muted, inline.
        <video src={`${item.preview}#t=0.1`} muted playsInline preload="metadata" disablePictureInPicture onError={() => setBroken(true)} />
      ) : item.preview && !broken ? (
        <img src={item.preview} alt="" draggable={false} loading="lazy" decoding="async" onError={() => setBroken(true)} />
      ) : (
        <span className="photo-glyph" aria-hidden="true">
          {item.video ? VIDEO_ICON : PHOTO_ICON}
        </span>
      )}
      {item.video && item.preview && !broken && (
        <span className="photo-video" aria-hidden="true">
          {VIDEO_ICON}
        </span>
      )}
      {item.status === 'sending' && (
        <span className="photo-progress" aria-hidden="true">
          <span style={{ transform: `scaleX(${progress})` }} />
        </span>
      )}
      {(item.status === 'saving' || (item.status === 'sending' && progress === 0)) && <span className="photo-spinner" aria-hidden="true" />}
      {item.status === 'saved' && (
        <span className="photo-badge" data-tone="ok" aria-hidden="true">
          {TICK}
        </span>
      )}
      {(item.status === 'failed' || item.status === 'skipped') && (
        <span className="photo-badge" data-tone="bad" aria-hidden="true">
          !
        </span>
      )}
    </li>
  )
}

function PhotosStatus({ snapshot, busy, canRetry, onCancel, onRetry, onClear }: {
  snapshot: PhotoSnapshot
  busy: boolean
  canRetry: boolean
  onCancel: () => void
  onRetry: () => void
  onClear: () => void
}) {
  const { items, send } = snapshot
  const problem = items.find((item) => item.status === 'failed' || item.status === 'skipped')
  let line: ReactNode
  let tone: 'busy' | 'ok' | 'warn' | 'bad'
  switch (send.kind) {
    case 'waiting':
      line = 'Waiting for the connection to your PC…'
      tone = 'busy'
      break
    case 'sending': {
      const total = items.filter((item) => item.status === 'waiting' || item.status === 'sending' || item.status === 'saving' || item.status === 'saved').length
      const done = items.filter((item) => item.status === 'saved').length
      const current = items.find((item) => item.status === 'sending' || item.status === 'saving')
      const percent = current && current.bytes > 0 ? ` · ${Math.round((current.sent / current.bytes) * 100)}%` : ''
      line = total === 1 ? `Sending ${items.find((item) => item.status !== 'skipped')?.video ? 'the video' : 'the photo'}${percent}` : `Sending ${Math.min(done + 1, total)} of ${total}${percent}`
      tone = 'busy'
      break
    }
    case 'finishing':
      line = 'Showing them on your PC…'
      tone = 'busy'
      break
    case 'done':
      ;[line, tone] = doneWords(send.saved, send.shown, send.cancelled, Math.min(send.saved, items.filter((item) => item.status === 'saved' && item.video).length))
      break
    default:
      line = null
      tone = 'ok'
  }

  return (
    <>
      {line && (
        <p className="transfer-status" data-tone={tone} role="status">
          <span>{line}</span>
          {busy && send.kind !== 'finishing' && (
            <button type="button" className="text-button" onClick={onCancel}>
              Cancel
            </button>
          )}
        </p>
      )}
      {problem && !busy && (
        <p className="transfer-status" data-tone={problem.status === 'skipped' ? 'warn' : 'bad'}>
          <span>{problemWords(problem, items)}</span>
        </p>
      )}
      {!busy && (
        <div className="transfer-actions">
          {canRetry && (
            <button type="button" className="transfer-button primary" onClick={onRetry}>
              Try again
            </button>
          )}
          <button type="button" className="transfer-button subtle" onClick={onClear}>
            Clear
          </button>
        </div>
      )}
    </>
  )
}

const PHOTO_ICON = (
  <svg viewBox="0 0 24 24" width="20" height="20" aria-hidden="true">
    <path
      fill="currentColor"
      d="M5 4h14a3 3 0 0 1 3 3v10a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3V7a3 3 0 0 1 3-3zm0 2a1 1 0 0 0-1 1v8.6l3.8-3.8a1.5 1.5 0 0 1 2.1 0l2.6 2.6 1.6-1.6a1.5 1.5 0 0 1 2.1 0L20 16.6V7a1 1 0 0 0-1-1H5zm10.5 2a1.75 1.75 0 1 1 0 3.5 1.75 1.75 0 0 1 0-3.5z"
    />
  </svg>
)

const VIDEO_ICON = (
  <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true">
    <path fill="currentColor" d="M4 5h11a2 2 0 0 1 2 2v2.4l3.4-2.3A1 1 0 0 1 22 8v8a1 1 0 0 1-1.6.9L17 14.6V17a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zm0 2v10h11V7H4zm13 4.8v.4l3 2V9.9l-3 1.9z" />
  </svg>
)

const TICK = (
  <svg viewBox="0 0 16 16" width="12" height="12" aria-hidden="true">
    <path fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" d="m3.5 8.5 3 3 6-7" />
  </svg>
)
