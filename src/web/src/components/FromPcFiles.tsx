import { useState, useSyncExternalStore } from 'react'
import type { HostConnection } from '../connection'
import { isPicture, isVideo, type IncomingItem } from '../files'
import { savedWords, shareFiles } from '../fileShare'
import { incomingErrorWords, incomingTileWords, inboxHeadline, sizeWords } from '../fileWords'
import { browserShareEnvironment } from '../screenShare'

/**
 * M2.4: what the owner sends from the PC (drag and drop onto Companion's window, Explorer's Send to), in Transfer › From PC.
 * It arrives by itself while the app is open; each item shows as a thumbnail (photos and videos) or its name, and Save
 * opens the share sheet (Save Image, Save Video, Save to Files). Items live in memory only, until cleared or the app
 * closes; nothing is opened in this page.
 */
export function FromPcFiles({ connection }: { connection: HostConnection }) {
  const inbox = useSyncExternalStore(connection.inbox.subscribe, connection.inbox.getSnapshot)
  const [note, setNote] = useState<string | null>(null)
  if (inbox.items.length === 0) return null
  const headline = inboxHeadline(inbox)
  const received = inbox.items.filter((item) => item.status === 'received')
  const unsaved = received.filter((item) => !item.saved)

  // Straight from the tap: iOS opens the share sheet only during it.
  const save = (items: readonly IncomingItem[]) => {
    const files = items.map((item) => connection.inbox.file(item.id)).filter((file): file is File => file !== null)
    setNote(null)
    void shareFiles(files, browserShareEnvironment()).then((outcome) => {
      if (outcome === 'shared' || outcome === 'downloaded') for (const item of items) connection.inbox.markSaved(item.id)
      setNote(savedWords(outcome, files.length))
    })
  }

  return (
    <div className="inbox" aria-label="From your PC">
      {headline && (
        <p className="transfer-status" data-tone={inbox.receiving ? 'busy' : 'ok'} role="status">
          <span>{headline}</span>
        </p>
      )}
      <ul className="inbox-list">
        {inbox.items.map((item) => (
          <IncomingRow key={item.id} item={item} onSave={() => save([item])} onDismiss={() => connection.inbox.dismiss(item.id)} />
        ))}
      </ul>
      {note && (
        <p className="transfer-status" data-tone="warn" role="status">
          <span>{note}</span>
        </p>
      )}
      <div className="transfer-actions">
        {unsaved.length > 1 && (
          <button type="button" className="transfer-button primary" onClick={() => save(unsaved)}>
            Save all ({unsaved.length})
          </button>
        )}
        {inbox.items.some((item) => item.status !== 'receiving') && (
          <button type="button" className="transfer-button subtle" onClick={() => connection.inbox.clear()}>
            Clear
          </button>
        )}
      </div>
    </div>
  )
}

function IncomingRow({ item, onSave, onDismiss }: { item: IncomingItem; onSave: () => void; onDismiss: () => void }) {
  const [broken, setBroken] = useState(false)
  const progress = item.bytes > 0 ? Math.min(1, item.received / item.bytes) : 0
  return (
    <li className="inbox-row" data-status={item.status} aria-label={`${item.name}: ${incomingTileWords(item)}`}>
      <span className="inbox-thumb" aria-hidden="true">
        {item.preview && !broken && isPicture(item) ? (
          <img src={item.preview} alt="" draggable={false} decoding="async" onError={() => setBroken(true)} />
        ) : item.preview && !broken && isVideo(item) ? (
          <video src={`${item.preview}#t=0.1`} muted playsInline preload="metadata" disablePictureInPicture onError={() => setBroken(true)} />
        ) : (
          <span className="inbox-glyph">{item.kind === 'video' ? VIDEO_ICON : item.kind === 'photo' ? PHOTO_ICON : FILE_ICON}</span>
        )}
        {item.status === 'receiving' && (
          <span className="photo-progress">
            <span style={{ transform: `scaleX(${progress})` }} />
          </span>
        )}
      </span>
      <span className="inbox-text">
        <span className="inbox-name" dir="auto">
          {item.name}
        </span>
        <span className="inbox-meta">
          {item.status === 'failed' ? incomingErrorWords(item.error) : item.status === 'receiving' ? `${sizeWords(item.received)} of ${sizeWords(item.bytes)}` : `${sizeWords(item.bytes)}${item.saved ? ' · saved' : ''}`}
        </span>
      </span>
      {item.status === 'received' && (
        <button type="button" className="transfer-button inbox-save" onClick={onSave} aria-label={`Save ${item.name}`}>
          Save
        </button>
      )}
      {item.status !== 'receiving' && (
        <button type="button" className="icon-button inbox-dismiss" onClick={onDismiss} aria-label={`Remove ${item.name}`}>
          ×
        </button>
      )}
    </li>
  )
}

const PHOTO_ICON = (
  <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
    <path fill="currentColor" d="M5 4h14a3 3 0 0 1 3 3v10a3 3 0 0 1-3 3H5a3 3 0 0 1-3-3V7a3 3 0 0 1 3-3zm0 2a1 1 0 0 0-1 1v8.6l3.8-3.8a1.5 1.5 0 0 1 2.1 0l2.6 2.6 1.6-1.6a1.5 1.5 0 0 1 2.1 0L20 16.6V7a1 1 0 0 0-1-1H5zm10.5 2a1.75 1.75 0 1 1 0 3.5 1.75 1.75 0 0 1 0-3.5z" />
  </svg>
)

const VIDEO_ICON = (
  <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
    <path fill="currentColor" d="M4 5h11a2 2 0 0 1 2 2v2.4l3.4-2.3A1 1 0 0 1 22 8v8a1 1 0 0 1-1.6.9L17 14.6V17a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2zm0 2v10h11V7H4zm13 4.8v.4l3 2V9.9l-3 1.9z" />
  </svg>
)

const FILE_ICON = (
  <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true">
    <path fill="currentColor" d="M6 2h8l6 6v12a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2zm0 2v16h12V9h-5V4H6zm9 .8V7h2.2L15 4.8z" />
  </svg>
)
