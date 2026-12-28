import { describe, expect, it } from 'vitest'
import { FILE_CHUNK_PARTS, FILE_PART_BYTES, type ClientMessage } from './protocol'
import { FileInbox, INBOX_MEMORY_BYTES, MAX_INBOX_ITEMS, isPicture, isVideo, safeType, type InboxEnvironment } from './files'
import { inboxHeadline, incomingErrorWords, whatWords } from './fileWords'

const CHUNK = FILE_PART_BYTES * FILE_CHUNK_PARTS

function setup(features = ['files'], memoryBytes?: number) {
  const sent: ClientMessage[] = []
  const revoked: string[] = []
  const awake: boolean[] = []
  let urls = 0
  const env: InboxEnvironment = {
    now: () => 1_000,
    createUrl: () => `blob:${++urls}`,
    revokeUrl: (url) => revoked.push(url),
    keepAwake: (on) => awake.push(on),
    ...(memoryBytes !== undefined && { memoryBytes }),
  }
  const inbox = new FileInbox({ send: (message) => sent.push(message) }, env)
  inbox.sessionStarted(features)
  return { inbox, sent, revoked, awake, snapshot: () => inbox.getSnapshot(), last: () => sent[sent.length - 1] }
}

/** The bytes of an item: 0, 1, 2… so every chunk can be checked against its place. */
function bytesOf(size: number): Uint8Array<ArrayBuffer> {
  const bytes = new Uint8Array(size)
  for (let i = 0; i < size; i++) bytes[i] = i % 251
  return bytes
}

/** Byte for byte, in a plain loop: `toEqual` on half a megabyte takes seconds (it timed out once in a busy full run). */
function sameBytes(a: Uint8Array, b: Uint8Array): boolean {
  if (a.length !== b.length) return false
  for (let i = 0; i < a.length; i++) if (a[i] !== b[i]) return false
  return true
}

/** Plays the PC for one chunk: its header, then its parts. */
function chunk(t: ReturnType<typeof setup>, id: number, all: Uint8Array<ArrayBuffer>, offset: number) {
  const length = Math.min(CHUNK, all.length - offset)
  const parts = Math.ceil(length / FILE_PART_BYTES)
  t.inbox.handle({ type: 'file.data', id, offset, bytes: length, parts })
  for (let part = 0; part < parts; part++) {
    const start = offset + part * FILE_PART_BYTES
    t.inbox.binary(all.slice(start, Math.min(start + FILE_PART_BYTES, offset + length)).buffer)
  }
  return offset + length
}

describe('in the background, still connected (M2.6)', () => {
  it('the PC keeps what is new; what is on its way finishes, and the screen stays on again in front', () => {
    const t = setup()
    const all = bytesOf(CHUNK + 10)
    t.inbox.handle({ type: 'file.offer', id: 1, name: 'a.jpg', kind: 'photo', mime: 'image/jpeg', bytes: all.length })
    t.sent.length = 0
    t.inbox.hold(true)
    t.inbox.hold(true)
    expect(t.sent).toEqual([{ type: 'file.hold', hold: true }])
    t.inbox.handle({ type: 'file.offer', id: 2, name: 'b.jpg', kind: 'photo', mime: 'image/jpeg', bytes: 10 })
    const next = chunk(t, 1, all, 0)
    expect(t.sent.slice(1)).toEqual([{ type: 'file.ack', id: 1, offset: CHUNK }])
    expect(t.awake).toEqual([true])
    t.inbox.hold(false)
    expect(t.last()).toEqual({ type: 'file.hold', hold: false })
    expect(t.awake).toEqual([true, true])
    chunk(t, 1, all, next)
    expect(t.snapshot().items).toMatchObject([{ id: 1, status: 'received' }])
    t.inbox.hold(true)
    t.inbox.hold(false)
    expect(t.awake).toEqual([true, true, false]) // Nothing on its way: the screen may go off.
  })

  it('says so first in a session that starts there, and nothing to a PC that offers no files', () => {
    const t = setup()
    t.inbox.sessionEnded()
    t.inbox.hold(true)
    expect(t.sent).toEqual([])
    t.inbox.sessionStarted(['files'])
    expect(t.sent).toEqual([{ type: 'file.hold', hold: true }])

    const without = setup([])
    without.inbox.hold(true)
    without.inbox.hold(false)
    expect(without.sent).toEqual([])
  })
})

describe('receiving from the PC', () => {
  it('takes an offer, acknowledges every whole chunk, and keeps the file whole with its name and type', async () => {
    const t = setup()
    const all = bytesOf(2 * CHUNK + 100)
    t.inbox.handle({ type: 'file.offer', id: 7, name: 'Holiday.jpg', kind: 'photo', mime: 'image/jpeg', bytes: all.length })
    expect(t.sent).toEqual([{ type: 'file.accept', id: 7, from: 0 }])
    expect(t.snapshot()).toMatchObject({ receiving: true, offers: 1 })
    expect(t.awake).toEqual([true])

    let offset = 0
    while (offset < all.length) offset = chunk(t, 7, all, offset)

    expect(t.sent.slice(1)).toEqual([
      { type: 'file.ack', id: 7, offset: CHUNK },
      { type: 'file.ack', id: 7, offset: 2 * CHUNK },
      { type: 'file.ack', id: 7, offset: all.length },
    ])
    const item = t.snapshot().items[0]!
    expect(item).toMatchObject({ id: 7, name: 'Holiday.jpg', kind: 'photo', type: 'image/jpeg', status: 'received', received: all.length, preview: 'blob:1' })
    const file = t.inbox.file(7)!
    expect(file.name).toBe('Holiday.jpg')
    expect(file.type).toBe('image/jpeg')
    expect(sameBytes(new Uint8Array(await file.arrayBuffer()), all)).toBe(true)
    expect(t.snapshot().receiving).toBe(false)
    expect(t.awake).toEqual([true, false])
  })

  it('goes on where it was after a lost connection, and a whole one offered again is answered at once', () => {
    const t = setup()
    const all = bytesOf(3 * CHUNK)
    t.inbox.handle({ type: 'file.offer', id: 3, name: 'clip.mov', kind: 'video', mime: 'video/quicktime', bytes: all.length })
    chunk(t, 3, all, 0)
    // Half a chunk, then the connection drops: only the whole chunk counts.
    t.inbox.handle({ type: 'file.data', id: 3, offset: CHUNK, bytes: CHUNK, parts: FILE_CHUNK_PARTS })
    t.inbox.binary(all.slice(CHUNK, CHUNK + FILE_PART_BYTES).buffer)
    t.inbox.sessionEnded()
    expect(t.snapshot().items[0]).toMatchObject({ status: 'receiving', received: CHUNK })

    t.inbox.sessionStarted(['files'])
    t.inbox.handle({ type: 'file.offer', id: 3, name: 'clip.mov', kind: 'video', mime: 'video/quicktime', bytes: all.length })
    expect(t.last()).toEqual({ type: 'file.accept', id: 3, from: CHUNK })
    chunk(t, 3, all, chunk(t, 3, all, CHUNK))
    expect(t.snapshot().items[0]).toMatchObject({ status: 'received', received: all.length })
    expect(t.snapshot().items).toHaveLength(1)

    t.inbox.handle({ type: 'file.offer', id: 3, name: 'clip.mov', kind: 'video', mime: 'video/quicktime', bytes: all.length })
    expect(t.last()).toEqual({ type: 'file.accept', id: 3, from: all.length })
  })

  it('never keeps a chunk that is not what its header said, or one for an item it is not taking', () => {
    const t = setup()
    const all = bytesOf(CHUNK)
    t.inbox.handle({ type: 'file.offer', id: 1, name: 'a.bin', kind: 'file', mime: 'application/octet-stream', bytes: all.length })
    // A header for another item, and one from the wrong place: their parts are counted and dropped.
    t.inbox.handle({ type: 'file.data', id: 99, offset: 0, bytes: 10, parts: 1 })
    t.inbox.binary(new ArrayBuffer(10))
    t.inbox.handle({ type: 'file.data', id: 1, offset: 5, bytes: 10, parts: 1 })
    t.inbox.binary(new ArrayBuffer(10))
    expect(t.sent).toEqual([{ type: 'file.accept', id: 1, from: 0 }])

    // Parts shorter than the header said: the item fails, nothing is kept.
    t.inbox.handle({ type: 'file.data', id: 1, offset: 0, bytes: CHUNK, parts: FILE_CHUNK_PARTS })
    for (let part = 0; part < FILE_CHUNK_PARTS; part++) t.inbox.binary(new ArrayBuffer(100))
    expect(t.snapshot().items[0]).toMatchObject({ status: 'failed', error: 'failed' })
    expect(t.inbox.file(1)).toBeNull()
  })

  it('the PC stopping an item, or the owner dismissing it, lets go of it; dismissed ones are declined when offered again', () => {
    const t = setup()
    t.inbox.handle({ type: 'file.offer', id: 1, name: 'a.jpg', kind: 'photo', mime: 'image/jpeg', bytes: 10 })
    t.inbox.handle({ type: 'file.cancel', id: 1, error: 'changed' })
    expect(t.snapshot().items[0]).toMatchObject({ status: 'failed', error: 'changed' })
    expect(incomingErrorWords('changed')).toContain('Send it again')

    t.inbox.handle({ type: 'file.offer', id: 2, name: 'b.jpg', kind: 'photo', mime: 'image/jpeg', bytes: 10 })
    t.inbox.dismiss(2)
    expect(t.last()).toEqual({ type: 'file.decline', id: 2, error: 'dismissed' })
    t.inbox.handle({ type: 'file.offer', id: 2, name: 'b.jpg', kind: 'photo', mime: 'image/jpeg', bytes: 10 })
    expect(t.last()).toEqual({ type: 'file.decline', id: 2, error: 'dismissed' })
    expect(t.snapshot().items.map((i) => i.id)).toEqual([1])
  })

  it('declines what wouldn\'t fit in memory with what it holds and what is arriving', () => {
    expect(INBOX_MEMORY_BYTES).toBe(512 * 1024 * 1024)
    const t = setup(['files'], 3 * CHUNK)
    t.inbox.handle({ type: 'file.offer', id: 1, name: 'a.bin', kind: 'file', mime: 'application/zip', bytes: 2 * CHUNK })
    // The first counts at its whole size while it arrives: there is no room for another chunk and a half.
    t.inbox.handle({ type: 'file.offer', id: 2, name: 'b.bin', kind: 'file', mime: 'application/zip', bytes: CHUNK + CHUNK / 2 })
    expect(t.last()).toEqual({ type: 'file.decline', id: 2, error: 'no_room' })
    expect(t.snapshot().items[0]).toMatchObject({ id: 2, status: 'failed', error: 'no_room' })
    expect(incomingErrorWords('no_room')).toContain('save and clear')
    t.inbox.handle({ type: 'file.offer', id: 3, name: 'c.bin', kind: 'file', mime: 'application/zip', bytes: CHUNK })
    expect(t.last()).toEqual({ type: 'file.accept', id: 3, from: 0 })
  })

  it('saves with a safe type only, and shows thumbnails only of photos and videos', () => {
    expect(safeType('image/jpeg')).toBe('image/jpeg')
    expect(safeType('application/pdf')).toBe('application/pdf')
    expect(safeType('text/html')).toBe('application/octet-stream')
    expect(safeType('image/svg+xml')).toBe('application/octet-stream')
    expect(isPicture({ type: 'image/heic' })).toBe(true)
    expect(isPicture({ type: 'image/svg+xml' })).toBe(false)
    expect(isVideo({ type: 'video/quicktime' })).toBe(true)

    const t = setup()
    t.inbox.handle({ type: 'file.offer', id: 1, name: 'page.html', kind: 'file', mime: 'text/html', bytes: 10 })
    t.inbox.handle({ type: 'file.data', id: 1, offset: 0, bytes: 10, parts: 1 })
    t.inbox.binary(new ArrayBuffer(10))
    expect(t.snapshot().items[0]).toMatchObject({ type: 'application/octet-stream', status: 'received' })
    expect(t.snapshot().items[0]!.preview).toBeUndefined()
    expect(t.inbox.file(1)!.type).toBe('application/octet-stream')
  })

  it('a kind it doesn\'t know is a file; nothing arrives without the files feature', () => {
    const t = setup()
    t.inbox.handle({ type: 'file.offer', id: 1, name: 'a.flac', kind: 'audio', mime: 'audio/flac', bytes: 10 })
    expect(t.snapshot().items[0]!.kind).toBe('file')
    expect(setup([]).snapshot().available).toBe(false)
  })

  it('saved items make room for new ones, an unsaved one never goes by itself, and clear lets go of everything finished', () => {
    const t = setup()
    const receive = (id: number) => {
      t.inbox.handle({ type: 'file.offer', id, name: `p${id}.jpg`, kind: 'photo', mime: 'image/jpeg', bytes: 5 })
      t.inbox.handle({ type: 'file.data', id, offset: 0, bytes: 5, parts: 1 })
      t.inbox.binary(new ArrayBuffer(5))
    }
    for (let id = 1; id <= MAX_INBOX_ITEMS; id++) receive(id)
    t.inbox.markSaved(1)
    t.inbox.markSaved(2)
    receive(MAX_INBOX_ITEMS + 1)
    receive(MAX_INBOX_ITEMS + 2)
    expect(t.snapshot().items).toHaveLength(MAX_INBOX_ITEMS)
    expect(t.snapshot().items.some((i) => i.id <= 2)).toBe(false) // The saved ones made room.

    // All unsaved now: the next one is declined rather than anything thrown away.
    t.inbox.handle({ type: 'file.offer', id: 999, name: 'one-more.jpg', kind: 'photo', mime: 'image/jpeg', bytes: 5 })
    expect(t.last()).toEqual({ type: 'file.decline', id: 999, error: 'no_room' })
    expect(t.snapshot().items.filter((i) => i.status === 'received')).toHaveLength(MAX_INBOX_ITEMS)
    expect(t.snapshot().items[0]).toMatchObject({ id: 999, status: 'failed', error: 'no_room' }) // Said, not hidden.

    t.inbox.clear()
    expect(t.snapshot().items).toEqual([])
    expect(t.revoked.length).toBe(MAX_INBOX_ITEMS + 2)
  })

  it('says what is arriving or here in words, counting photos, videos and files', () => {
    const t = setup()
    t.inbox.handle({ type: 'file.offer', id: 1, name: 'a.jpg', kind: 'photo', mime: 'image/jpeg', bytes: CHUNK * 2 })
    chunk(t, 1, bytesOf(CHUNK * 2), 0)
    expect(inboxHeadline(t.snapshot())).toBe('Receiving from your PC… 50%')
    t.inbox.sessionEnded()
    expect(inboxHeadline(t.snapshot())).toContain('Waiting for the connection')
    expect(whatWords([{ kind: 'photo' }, { kind: 'photo' }, { kind: 'file' }])).toBe('2 photos and a file')
    expect(whatWords([{ kind: 'video' }])).toBe('A video')
  })
})
