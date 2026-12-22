import { useRef, useState, useSyncExternalStore, type ReactNode } from 'react'
import type { HostConnection } from '../connection'
import { MAX_TYPE_CHARS, type TransferDelivery } from '../protocol'
import { httpUrl, utf8Length, type Incoming, type Outgoing, type TransferSnapshot } from '../transfer'
import { FromPcFiles } from './FromPcFiles'
import { PhotosPanel } from './PhotosPanel'

/** The Transfer panel's tabs: from the PC (text, and M2.4 what the PC sends), text to it, and photos and videos to it (M2.3). */
export type TransferTab = 'from-pc' | 'to-pc' | 'photos'

interface TransferSheetProps {
  connection: HostConnection
  tab: TransferTab
  onTabChange: (tab: TransferTab) => void
  /** Text typed or pasted for the PC; kept by the app while the panel is closed, never stored. */
  draft: string
  onDraftChange: (draft: string) => void
  onClose: () => void
}

/**
 * Transfer, in a panel below the touchpad (the pad stays usable above it): text both ways, and photos to the PC
 * (M2.3). Every transfer starts with a tap (or, for photos, a drop): nothing is sent or read in the background.
 * Received text is shown as plain text, never as HTML, and lives only in memory.
 */
export function TransferSheet({ connection, tab, onTabChange, draft, onDraftChange, onClose }: TransferSheetProps) {
  const transfers = useSyncExternalStore(connection.transfers.subscribe, connection.transfers.getSnapshot)

  return (
    <section className="transfer-sheet" aria-label="Transfer text and photos">
      <header className="transfer-header">
        <h2 className="visually-hidden">Transfer</h2>
        <div className="segmented" role="tablist" aria-label="What to transfer">
          {(
            [
              ['from-pc', 'From PC'],
              ['to-pc', 'To PC'],
              ['photos', 'Photos'],
            ] as const
          ).map(([value, label]) => (
            <button key={value} type="button" role="tab" aria-selected={tab === value} onClick={() => onTabChange(value)}>
              {label}
            </button>
          ))}
        </div>
        <button type="button" className="text-button" onClick={onClose}>
          Done
        </button>
      </header>

      {tab === 'photos' ? (
        <PhotosPanel connection={connection} />
      ) : (
        <>
          {tab === 'from-pc' && <FromPcFiles connection={connection} />}
          <Availability transfers={transfers} />
          {tab === 'from-pc' ? (
            <FromPc connection={connection} transfers={transfers} />
          ) : (
            <ToPc connection={connection} transfers={transfers} draft={draft} onDraftChange={onDraftChange} />
          )}
        </>
      )}
      <p className="transfer-note">
        {tab === 'photos'
          ? 'Sent only when you choose or drop them. Nothing is kept on this iPhone.'
          : tab === 'from-pc'
            ? 'Files come only when you send them from the PC; text only when you tap. They stay in memory until you save or clear them.'
            : 'Sent only when you tap. Nothing is kept on this iPhone or in Windows clipboard history.'}
      </p>
    </section>
  )
}

function Availability({ transfers }: { transfers: TransferSnapshot }) {
  if (transfers.available) return null
  const text = !transfers.connected
    ? 'Not connected to your PC. Text transfer is available once the connection is back.'
    : !transfers.secure
      ? 'Text transfer needs the secure HTTPS connection. This development connection is unencrypted, so the PC refuses it.'
      : 'Your PC does not allow text transfer on this connection.'
  return (
    <p className="transfer-banner" role="status">
      {text}
    </p>
  )
}

function FromPc({ connection, transfers }: { connection: HostConnection; transfers: TransferSnapshot }) {
  const { incoming, received, available } = transfers
  const previewRef = useRef<HTMLDivElement>(null)
  // The note belongs to one received text (by its arrival time); a newer text hides it.
  const [note, setNote] = useState<{ at: number; ok: boolean; text: string } | null>(null)
  const copyNote = note && received && note.at === received.at ? note : null
  const busy = incoming.kind === 'requesting' || incoming.kind === 'receiving'
  const url = received ? httpUrl(received.text) : null
  const canShare = typeof navigator.share === 'function'

  const copy = async ({ text, at }: { text: string; at: number }) => {
    // Must start within the tap: Safari allows clipboard writes only during a user gesture.
    try {
      if (!navigator.clipboard?.writeText) throw new Error('unsupported')
      await navigator.clipboard.writeText(text)
      setNote({ at, ok: true, text: 'Copied. You can paste it anywhere on this iPhone.' })
    } catch {
      const preview = previewRef.current
      const selection = window.getSelection()
      if (preview && selection) {
        const range = document.createRange()
        range.selectNodeContents(preview)
        selection.removeAllRanges()
        selection.addRange(range)
      }
      setNote({ at, ok: false, text: "Couldn't copy automatically. Press and hold the text, then tap Copy." })
    }
  }

  return (
    <div className="transfer-body">
      <div className="transfer-row">
        <button
          type="button"
          className="transfer-button primary"
          disabled={!available || busy}
          onClick={() => connection.transfers.requestClipboard()}
        >
          Get from PC
        </button>
        {busy && (
          <button type="button" className="text-button" onClick={() => connection.transfers.cancelIncoming()}>
            Cancel
          </button>
        )}
      </div>
      <IncomingStatus incoming={incoming} />

      {received ? (
        <>
          <div className="transfer-text" dir="auto" ref={previewRef} aria-label="Text from the PC">
            {received.text}
          </div>
          <p className="transfer-meta">
            {received.text.length.toLocaleString()} characters · received {new Date(received.at).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })}
          </p>
          <div className="transfer-actions">
            <button type="button" className="transfer-button primary" onClick={() => void copy(received)}>
              Copy to iPhone
            </button>
            {canShare && (
              <button type="button" className="transfer-button" onClick={() => void navigator.share({ text: received.text }).catch(() => undefined)}>
                Share
              </button>
            )}
            {url && (
              <a className="transfer-button" href={url} target="_blank" rel="noopener noreferrer">
                Open
              </a>
            )}
            <button type="button" className="transfer-button subtle" onClick={() => connection.transfers.clearReceived()}>
              Clear
            </button>
          </div>
          {copyNote && (
            <p className="transfer-status" data-tone={copyNote.ok ? 'ok' : 'warn'} role="status">
              {copyNote.text}
            </p>
          )}
        </>
      ) : (
        <p className="transfer-placeholder">
          Copy text on the PC, then tap Get from PC: it shows here, ready to copy to this iPhone. Photos and files you send from the PC (drag them onto
          Companion there) show here too.
        </p>
      )}
    </div>
  )
}

function IncomingStatus({ incoming }: { incoming: Incoming }) {
  switch (incoming.kind) {
    case 'idle':
      return null
    case 'requesting':
      return <Status tone="busy">Getting the PC’s clipboard…</Status>
    case 'receiving':
      return <Status tone="busy">Receiving… {Math.round((incoming.received / incoming.parts) * 100)}%</Status>
    case 'failed':
      return <Status tone="bad">{incomingError(incoming.error, incoming.bytes)}</Status>
  }
}

function ToPc({ connection, transfers, draft, onDraftChange }: {
  connection: HostConnection
  transfers: TransferSnapshot
  draft: string
  onDraftChange: (draft: string) => void
}) {
  const { outgoing, available } = transfers
  const fieldRef = useRef<HTMLTextAreaElement>(null)
  const [pasteNote, setPasteNote] = useState<string | null>(null)
  const sending = outgoing.kind === 'sending' || outgoing.kind === 'delivering'
  const empty = draft.length === 0
  const tooLongToType = draft.length > MAX_TYPE_CHARS
  const canReadClipboard = typeof navigator.clipboard?.readText === 'function'

  const send = (deliver: TransferDelivery) => {
    connection.transfers.send(draft, deliver)
  }

  const pasteFromPhone = async () => {
    setPasteNote(null)
    try {
      const text = await navigator.clipboard.readText()
      const field = fieldRef.current
      const start = field?.selectionStart ?? draft.length
      const end = field?.selectionEnd ?? draft.length
      onDraftChange(draft.slice(0, start) + text + draft.slice(end))
    } catch {
      setPasteNote('Couldn’t read the iPhone clipboard here. Press and hold in the box, then tap Paste.')
      fieldRef.current?.focus()
    }
  }

  return (
    <div className="transfer-body">
      <textarea
        ref={fieldRef}
        className="transfer-input"
        dir="auto"
        rows={3}
        value={draft}
        placeholder="Write or paste here, then choose how to send it…"
        aria-label="Text for the PC"
        autoComplete="off"
        onChange={(e) => onDraftChange(e.target.value)}
      />
      <div className="transfer-row">
        <span className="transfer-meta">
          {empty ? 'Nothing yet' : `${draft.length.toLocaleString()} characters · ${formatBytes(utf8Length(draft))}`}
        </span>
        {canReadClipboard && (
          <button type="button" className="text-button" onClick={() => void pasteFromPhone()}>
            Paste from iPhone
          </button>
        )}
        {!empty && (
          <button type="button" className="text-button" onClick={() => onDraftChange('')}>
            Clear
          </button>
        )}
      </div>
      {pasteNote && (
        <p className="transfer-status" data-tone="warn" role="status">
          {pasteNote}
        </p>
      )}
      <div className="transfer-actions three">
        <button type="button" className="transfer-button" disabled={!available || empty || sending} onClick={() => send('clipboard')}>
          Copy to PC
        </button>
        <button type="button" className="transfer-button primary" disabled={!available || empty || sending} onClick={() => send('paste')}>
          Paste on PC
        </button>
        <button type="button" className="transfer-button" disabled={!available || empty || sending || tooLongToType} onClick={() => send('type')}>
          Type on PC
        </button>
      </div>
      <OutgoingStatus outgoing={outgoing} onCancel={() => connection.transfers.cancel()} />
      <p className="transfer-hint">
        <b>Paste on PC</b> also presses Ctrl+V in the app in front. <b>Type on PC</b> types up to {MAX_TYPE_CHARS.toLocaleString()} characters there;
        line breaks press Enter, which can send or submit.
      </p>
    </div>
  )
}

function OutgoingStatus({ outgoing, onCancel }: { outgoing: Outgoing; onCancel: () => void }) {
  switch (outgoing.kind) {
    case 'idle':
      return null
    case 'sending':
      return (
        <Status tone="busy" action={{ label: 'Cancel', onClick: onCancel }}>
          Sending… {Math.round((outgoing.sent / outgoing.parts) * 100)}%
        </Status>
      )
    case 'delivering':
      return outgoing.deliver === 'type' ? (
        <Status tone="busy" action={{ label: 'Stop', onClick: onCancel }}>
          Typing on the PC…
        </Status>
      ) : (
        <Status tone="busy">{outgoing.deliver === 'paste' ? 'Pasting on the PC…' : 'Copying to the PC clipboard…'}</Status>
      )
    case 'done':
      return outgoing.warning ? (
        <Status tone="warn">Copied to the PC clipboard, but not pasted: {inputProblem(outgoing.warning)} Paste it on the PC with Ctrl+V.</Status>
      ) : (
        <Status tone="ok">{DONE[outgoing.deliver]}</Status>
      )
    case 'failed':
      return <Status tone="bad">{outgoingError(outgoing.error, outgoing.bytes)}</Status>
  }
}

const DONE: Record<TransferDelivery, string> = {
  clipboard: 'Copied to the PC clipboard.',
  paste: 'Pasted on the PC (and left on its clipboard).',
  type: 'Typed on the PC.',
  lab: 'Saved on the PC.',
}

function Status({ tone, action, children }: { tone: 'busy' | 'ok' | 'warn' | 'bad'; action?: { label: string; onClick: () => void }; children: ReactNode }) {
  return (
    <p className="transfer-status" data-tone={tone} role="status">
      <span>{children}</span>
      {action && (
        <button type="button" className="text-button" onClick={action.onClick}>
          {action.label}
        </button>
      )}
    </p>
  )
}

function incomingError(error: string, bytes?: number): string {
  switch (error) {
    case 'empty':
      return 'The PC clipboard is empty.'
    case 'not_text':
      return 'The PC clipboard holds something other than text (for example an image or files).'
    case 'private':
      return 'The app that copied this marked it as private (password managers often do), so the PC kept it.'
    case 'too_large':
      return `Too large to transfer${bytes ? ` (${formatBytes(bytes)})` : ''}: the limit is 256 KB of text.`
    default:
      return commonError(error)
  }
}

function outgoingError(error: string, bytes?: number): string {
  switch (error) {
    case 'empty':
      return 'Nothing to send.'
    case 'too_large':
      return `Too large to transfer${bytes ? ` (${formatBytes(bytes)})` : ''}: the limit is 256 KB of text.`
    case 'too_long_to_type':
      return `Type on PC works for up to ${MAX_TYPE_CHARS.toLocaleString()} characters. Use Copy to PC or Paste on PC for longer text.`
    case 'modifier_held':
    case 'elevated_target':
    case 'no_target':
    case 'input_failed':
      return `Not typed: ${inputProblem(error)}`
    default:
      return commonError(error)
  }
}

function inputProblem(code: string): string {
  switch (code) {
    case 'modifier_held':
      return 'Ctrl, Alt or the Windows key is held down on the PC.'
    case 'elevated_target':
      return 'the app with the focus runs as administrator, so Windows blocks input into it.'
    case 'no_target':
      return 'no app on the PC has the keyboard focus (is it locked?).'
    default:
      return 'Windows refused the keystrokes.'
  }
}

function commonError(error: string): string {
  switch (error) {
    case 'not_available':
      return 'Text transfer is not available on this connection.'
    case 'disconnected':
      return 'The connection dropped, so nothing was delivered. Your text is still here; try again once connected.'
    case 'timeout':
      return 'The transfer stalled. Try again.'
    case 'cancelled':
      return 'Cancelled. Nothing partial was delivered.'
    case 'busy':
      return 'Another transfer is still running. Try again in a moment.'
    case 'clipboard_busy':
      return 'Another app on the PC is using the clipboard. Try again.'
    case 'clipboard_failed':
      return 'The PC could not use its clipboard.'
    default:
      return 'The transfer failed. Try again.'
  }
}

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(bytes < 10 * 1024 ? 1 : 0)} KB`
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`
}
