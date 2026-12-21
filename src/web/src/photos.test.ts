import { describe, expect, it } from 'vitest'
import { PHOTO_IDLE_TIMEOUT_MS, PHOTO_MAX_BATCH, PHOTO_MAX_BYTES, PHOTO_MAX_IN_FLIGHT, PHOTO_PART_BYTES, type ClientMessage } from './protocol'
import { MAX_PREVIEWS, PHOTO_CONNECT_WAIT_MS, PhotoClient, isPhotoFile, type PhotoEnvironment, type PhotoFile } from './photos'
import { doneWords, errorWords, photosBlocked, problemWords } from './photoWords'

/** A photo in memory: bytes 0, 1, 2… so every part can be checked against its place. */
function photo(name: string, size: number, type = 'image/jpeg'): PhotoFile & { reads: number } {
  const file = {
    name,
    size,
    type,
    reads: 0,
    slice(start: number, end: number) {
      file.reads += 1
      return {
        arrayBuffer: () => {
          const bytes = new Uint8Array(Math.max(0, Math.min(end, size) - start))
          for (let i = 0; i < bytes.length; i++) bytes[i] = (start + i) % 251
          return Promise.resolve(bytes.buffer)
        },
      }
    },
  }
  return file
}

function setup({ features = ['photos'], secure = true, connected = true } = {}) {
  const sent: ClientMessage[] = []
  const parts: Uint8Array[] = []
  const timers = new Map<number, { at: number; callback: () => void }>()
  let clock = 0
  let nextTimer = 1
  let buffered = 0
  const revoked: string[] = []
  const env: PhotoEnvironment = {
    setTimeout: (callback, ms) => {
      const id = nextTimer++
      timers.set(id, { at: clock + ms, callback })
      return id
    },
    clearTimeout: (handle) => {
      timers.delete(handle as number)
    },
    now: () => clock,
    preview: (file) => `blob:${file.name}`,
    revoke: (url) => revoked.push(url),
  }
  const client = new PhotoClient(
    {
      send: (message) => sent.push(message),
      sendBinary: (data) => parts.push(new Uint8Array(data)),
      bufferedAmount: () => buffered,
    },
    env,
  )
  if (connected) client.sessionStarted(features, secure)
  const advance = (ms: number) => {
    clock += ms
    for (const [id, timer] of [...timers].sort((a, b) => a[1].at - b[1].at)) {
      if (timer.at <= clock && timers.has(id)) {
        timers.delete(id)
        timer.callback()
      }
    }
  }
  return {
    client,
    sent,
    parts,
    revoked,
    advance,
    setBuffered: (bytes: number) => {
      buffered = bytes
    },
    snapshot: () => client.getSnapshot(),
    types: () => sent.map((m) => m.type),
    last: () => sent[sent.length - 1]!,
    /** Lets the file reads (promises) finish. */
    settle: async () => {
      for (let i = 0; i < 5; i++) await Promise.resolve()
    },
  }
}

type T = ReturnType<typeof setup>

/** Plays the PC for the photo on its way: accepts it, acknowledges every part, then saves it. */
async function deliver(t: T, format = 'jpeg') {
  const offer = t.last() as Extract<ClientMessage, { type: 'photo.offer' }>
  expect(offer.type).toBe('photo.offer')
  t.client.handle({ type: 'photo.accept', id: offer.id })
  await t.settle()
  const total = Math.ceil(offer.bytes / PHOTO_PART_BYTES)
  for (let part = 0; part < total; part++) {
    await t.settle()
    expect(t.parts.length).toBeGreaterThan(part)
    t.client.handle({ type: 'photo.ack', id: offer.id, part })
  }
  await t.settle()
  t.client.handle({ type: 'photo.result', id: offer.id, ok: true, format })
  return offer
}

describe('choosing photos', () => {
  it('takes photos by what the iPhone says they are, never SVG, and lets the PC judge the bytes', () => {
    expect(isPhotoFile({ name: 'IMG_0001.JPG', type: 'image/jpeg' })).toBe(true)
    expect(isPhotoFile({ name: 'IMG_0002.HEIC', type: 'image/heic' })).toBe(true)
    expect(isPhotoFile({ name: 'shot.png', type: '' })).toBe(true)
    expect(isPhotoFile({ name: 'clip.mov', type: 'video/quicktime' })).toBe(false)
    expect(isPhotoFile({ name: 'notes.pdf', type: 'application/pdf' })).toBe(false)
    expect(isPhotoFile({ name: 'logo.svg', type: 'image/svg+xml' })).toBe(false)
    expect(isPhotoFile({ name: 'mystery', type: '' })).toBe(false)
  })

  it('lists videos, empty and oversized files as skipped and sends only the photos', () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 1000), photo('clip.mov', 5000, 'video/quicktime'), photo('empty.jpg', 0), photo('huge.jpg', PHOTO_MAX_BYTES + 1)])

    const items = t.snapshot().items
    expect(items.map((i) => [i.name, i.status, i.error])).toEqual([
      ['a.jpg', 'sending', undefined],
      ['clip.mov', 'skipped', 'not_photo'],
      ['empty.jpg', 'skipped', 'empty'],
      ['huge.jpg', 'skipped', 'too_large'],
    ])
    expect(t.sent).toEqual([{ type: 'photo.offer', id: 1, batch: 1, bytes: 1000 }])
    expect(items[0]!.preview).toBe('blob:a.jpg')
    expect(items[1]!.preview).toBeUndefined() // Thumbnails only for what is sent.
  })

  it('sends at most 50 photos from one choice and makes thumbnails for the first few only', () => {
    const t = setup()
    t.client.choose(Array.from({ length: PHOTO_MAX_BATCH + 3 }, (_, i) => photo(`p${i}.jpg`, 10)))

    const items = t.snapshot().items
    expect(items.filter((i) => i.status === 'skipped' && i.error === 'limit')).toHaveLength(3)
    expect(items.filter((i) => i.preview)).toHaveLength(MAX_PREVIEWS)
    expect(errorWords('limit')).toContain(`${PHOTO_MAX_BATCH}`)
  })
})

describe('sending a photo', () => {
  it('offers it, sends its bytes only after the PC accepts, in order and in whole parts, then ends the send', async () => {
    const t = setup()
    const file = photo('IMG_1.jpg', 3 * PHOTO_PART_BYTES + 100)
    t.client.choose([file])
    expect(t.parts).toHaveLength(0) // Nothing before the accept.

    await deliver(t)

    const joined = new Uint8Array(t.parts.reduce((n, p) => n + p.length, 0))
    let offset = 0
    for (const part of t.parts) {
      joined.set(part, offset)
      offset += part.length
    }
    expect(t.parts.map((p) => p.length)).toEqual([PHOTO_PART_BYTES, PHOTO_PART_BYTES, PHOTO_PART_BYTES, 100])
    expect(joined.length).toBe(file.size)
    expect(joined.every((byte, i) => byte === i % 251)).toBe(true)
    expect(t.snapshot().items[0]).toMatchObject({ status: 'saved', sent: file.size, format: 'jpeg' })
    expect(t.last()).toEqual({ type: 'photo.end', batch: 1 })
    expect(t.snapshot().send).toEqual({ kind: 'finishing' })

    t.client.handle({ type: 'photo.done', batch: 1, saved: 1, shown: 'opened' })
    expect(t.snapshot().send).toEqual({ kind: 'done', saved: 1, failed: 0, shown: 'opened', cancelled: false })
    expect(doneWords(1, 'opened', false)[0]).toBe('The photo is on your PC, and open there now.')
  })

  it('never has more than the window of parts unacknowledged, and waits while the socket is backed up', async () => {
    const t = setup()
    t.client.choose([photo('big.jpg', 20 * PHOTO_PART_BYTES)])
    t.client.handle({ type: 'photo.accept', id: 1 })
    await t.settle()
    await t.settle()
    expect(t.parts).toHaveLength(PHOTO_MAX_IN_FLIGHT)

    t.client.handle({ type: 'photo.ack', id: 1, part: 0 })
    await t.settle()
    expect(t.parts).toHaveLength(PHOTO_MAX_IN_FLIGHT + 1)

    // Backed up: the next part waits, and goes once the socket drained.
    t.setBuffered(PHOTO_PART_BYTES + 1)
    t.client.handle({ type: 'photo.ack', id: 1, part: 1 })
    await t.settle()
    expect(t.parts).toHaveLength(PHOTO_MAX_IN_FLIGHT + 1)
    t.setBuffered(0)
    t.advance(10)
    await t.settle()
    expect(t.parts).toHaveLength(PHOTO_MAX_IN_FLIGHT + 2)

    // An acknowledgement of a part never sent can't open the window wider.
    t.client.handle({ type: 'photo.ack', id: 1, part: 15 })
    await t.settle()
    expect(t.parts.length).toBeLessThanOrEqual(PHOTO_MAX_IN_FLIGHT + 10)
  })

  it('sends several photos one after the other as one send, and the PC says what it showed', async () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 5000), photo('b.png', 70_000, 'image/png'), photo('c.heic', 40_000, 'image/heic')])

    await deliver(t)
    await deliver(t, 'png')
    await deliver(t, 'heic')

    expect(t.sent.filter((m) => m.type === 'photo.offer').map((m) => (m as { id: number; batch: number }).id)).toEqual([1, 2, 3])
    expect(new Set(t.sent.filter((m) => m.type === 'photo.offer').map((m) => (m as { batch: number }).batch))).toEqual(new Set([1]))
    expect(t.last()).toEqual({ type: 'photo.end', batch: 1 })
    t.client.handle({ type: 'photo.done', batch: 1, saved: 3, shown: 'folder' })
    expect(t.snapshot().send).toMatchObject({ kind: 'done', saved: 3, shown: 'folder' })
    expect(doneWords(3, 'folder', false)[0]).toBe('3 photos are on your PC, shown in their folder.')
  })

  it('goes on with the next photo when the PC refuses one, and says why', async () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 5000), photo('b.jpg', 5000)])
    t.client.handle({ type: 'photo.result', id: 1, ok: false, error: 'not_image' })
    await deliver(t)
    t.client.handle({ type: 'photo.done', batch: 1, saved: 1, shown: 'opened' })

    const items = t.snapshot().items
    expect(items.map((i) => i.status)).toEqual(['failed', 'saved'])
    expect(t.snapshot().send).toMatchObject({ kind: 'done', saved: 1, failed: 1 })
    expect(problemWords(items[0]!, items)).toBe(errorWords('not_image'))
    expect(t.client.canRetry).toBe(false) // Not a photo: a second try won't change that.
  })

  it('stops offering once the PC turned photos off', async () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 5000), photo('b.jpg', 5000), photo('c.jpg', 5000)])
    t.client.handle({ type: 'photo.state', enabled: false })
    t.client.handle({ type: 'photo.result', id: 1, ok: false, error: 'disabled' })

    expect(t.snapshot().items.map((i) => i.error)).toEqual(['disabled', 'disabled', 'disabled'])
    expect(t.types().filter((type) => type === 'photo.offer')).toHaveLength(1)
    expect(t.last()).toEqual({ type: 'photo.end', batch: 1 })
    expect(photosBlocked(t.snapshot())).toContain('turned off on your PC')
  })
})

describe('cancel, stalls and the connection', () => {
  it('cancel drops the photo on its way and the rest, and still lets the PC show what it saved', async () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 5000), photo('b.jpg', 100_000), photo('c.jpg', 5000)])
    await deliver(t)
    t.client.handle({ type: 'photo.accept', id: 2 })
    await t.settle()

    t.client.cancel()

    expect(t.sent.slice(-2)).toEqual([{ type: 'photo.cancel', id: 2 }, { type: 'photo.end', batch: 1 }])
    expect(t.snapshot().items.map((i) => i.status)).toEqual(['saved', 'cancelled', 'cancelled'])
    // The PC's answer to the cancelled photo comes late and changes nothing.
    t.client.handle({ type: 'photo.result', id: 2, ok: false, error: 'cancelled' })
    t.client.handle({ type: 'photo.done', batch: 1, saved: 1, shown: 'opened' })
    expect(t.snapshot().send).toMatchObject({ kind: 'done', saved: 1, cancelled: true })
    expect(doneWords(1, 'opened', true)[0]).toMatch(/^Cancelled\. /)
  })

  it('gives up on a photo the PC stops answering, and moves on', async () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 5000), photo('b.jpg', 5000)])
    t.advance(PHOTO_IDLE_TIMEOUT_MS) // No accept.

    expect(t.sent.slice(1, 3)).toEqual([{ type: 'photo.cancel', id: 1 }, { type: 'photo.offer', id: 2, batch: 1, bytes: 5000 }])
    expect(t.snapshot().items[0]).toMatchObject({ status: 'failed', error: 'timeout' })
    await deliver(t)
    t.client.handle({ type: 'photo.done', batch: 1, saved: 1, shown: 'opened' })
    expect(t.client.canRetry).toBe(true)

    // Try again sends only what failed, as a new send.
    t.client.retry()
    expect(t.last()).toEqual({ type: 'photo.offer', id: 3, batch: 2, bytes: 5000 })
  })

  it('a lost connection puts the photo on its way back in line and goes on once connected again', async () => {
    const t = setup()
    const file = photo('a.jpg', 100_000)
    t.client.choose([file, photo('b.jpg', 5000)])
    t.client.handle({ type: 'photo.accept', id: 1 })
    await t.settle()
    t.client.handle({ type: 'photo.ack', id: 1, part: 0 })

    t.client.sessionEnded()
    expect(t.snapshot().items.map((i) => i.status)).toEqual(['waiting', 'waiting'])
    expect(t.snapshot().send).toEqual({ kind: 'waiting' })
    // A message of the old session changes nothing.
    t.client.handle({ type: 'photo.result', id: 1, ok: true, format: 'jpeg' })
    expect(t.snapshot().items[0]!.status).toBe('waiting')

    t.client.sessionStarted(['photos'], true)
    expect(t.last()).toEqual({ type: 'photo.offer', id: 2, batch: 2, bytes: 100_000 }) // A new send in the new session.
    await deliver(t)
    await deliver(t)
    t.client.handle({ type: 'photo.done', batch: 2, saved: 2, shown: 'folder' })
    expect(t.snapshot().send).toMatchObject({ kind: 'done', saved: 2 })
  })

  it('a photo that had all arrived when the connection dropped is never sent twice by itself', async () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 5000)])
    t.client.handle({ type: 'photo.accept', id: 1 })
    await t.settle()
    t.client.handle({ type: 'photo.ack', id: 1, part: 0 })
    expect(t.snapshot().items[0]!.status).toBe('saving')

    t.client.sessionEnded()
    expect(t.snapshot().items[0]).toMatchObject({ status: 'failed', error: 'unconfirmed' })
    t.client.sessionStarted(['photos'], true)
    expect(t.types()).not.toContain('photo.end') // Nothing was offered in the new session: nothing to show.
    expect(t.snapshot().send).toMatchObject({ kind: 'done', saved: 0, failed: 1 })
    expect(errorWords('unconfirmed')).toContain('may be on your PC')
  })

  it('photos dropped while the app reconnects wait for the connection, then go; or fail after a while', () => {
    const t = setup({ connected: false })
    t.client.choose([photo('a.jpg', 5000)])
    expect(t.sent).toEqual([])
    expect(t.snapshot().send).toEqual({ kind: 'waiting' })
    t.client.sessionStarted(['photos'], true)
    expect(t.sent).toEqual([{ type: 'photo.offer', id: 1, batch: 1, bytes: 5000 }])

    const late = setup({ connected: false })
    late.client.choose([photo('a.jpg', 5000)])
    late.advance(PHOTO_CONNECT_WAIT_MS)
    expect(late.snapshot().items[0]).toMatchObject({ status: 'failed', error: 'disconnected' })
    expect(late.snapshot().send).toMatchObject({ kind: 'done', saved: 0 })
  })

  it('over the development transport (no photos feature) nothing is sent and the panel says why', () => {
    const t = setup({ features: [], secure: false })
    t.client.choose([photo('a.jpg', 5000)])

    expect(t.sent).toEqual([])
    expect(t.snapshot().items[0]).toMatchObject({ status: 'failed', error: 'not_available' })
    expect(photosBlocked(t.snapshot())).toContain('HTTPS')
    expect(photosBlocked(setup({ features: [], secure: true }).snapshot())).toContain('doesn’t take photos')
  })

  it('a photo this iPhone cannot read is cancelled on the PC and the next one goes', async () => {
    const t = setup()
    const broken: PhotoFile = { name: 'icloud.jpg', size: 5000, type: 'image/jpeg', slice: () => ({ arrayBuffer: () => Promise.reject(new Error('gone')) }) }
    t.client.choose([broken, photo('b.jpg', 5000)])
    t.client.handle({ type: 'photo.accept', id: 1 })
    await t.settle()

    expect(t.sent.slice(1)).toEqual([{ type: 'photo.cancel', id: 1 }, { type: 'photo.offer', id: 2, batch: 1, bytes: 5000 }])
    expect(t.snapshot().items[0]).toMatchObject({ status: 'failed', error: 'unreadable' })
  })

  it('photos chosen during a send go next as a send of their own; clearing lets go of the thumbnails', async () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 5000)])
    t.client.choose([photo('b.jpg', 5000)])
    expect(t.snapshot().items.map((i) => i.status)).toEqual(['sending', 'waiting'])
    await deliver(t)
    t.client.handle({ type: 'photo.done', batch: 1, saved: 1, shown: 'opened' })
    expect(t.last()).toEqual({ type: 'photo.offer', id: 2, batch: 2, bytes: 5000 })
    await deliver(t)
    t.client.handle({ type: 'photo.done', batch: 2, saved: 1, shown: 'opened' })

    t.client.clear()
    expect(t.snapshot().items).toEqual([])
    expect(t.revoked).toEqual(['blob:a.jpg', 'blob:b.jpg'])
  })

  it('a PC that never says what it showed still ends the send', async () => {
    const t = setup()
    t.client.choose([photo('a.jpg', 5000)])
    await deliver(t)
    t.advance(PHOTO_IDLE_TIMEOUT_MS)
    expect(t.snapshot().send).toEqual({ kind: 'done', saved: 1, failed: 0, shown: null, cancelled: false })
    expect(doneWords(1, null, false)[0]).toBe('The photo is saved on your PC.')
  })
})
