import { useEffect, useRef, useState } from 'react'
import { parsePairingLink, type ScanResult } from '../pairing'

type Problem = 'denied' | 'no-camera' | 'failed'
type Rejection = Extract<ScanResult, { ok: false }>['reason']

interface QrScannerProps {
  /** A valid pairing token for this PC was read; the camera is already off. */
  onToken: (token: string) => void
  onCancel: () => void
  onUseCode: () => void
}

/** Decode at most this often: plenty for a still QR code, and light on the battery. */
const SCAN_INTERVAL_MS = 120
/** Frames are scaled down to this many pixels on their long side before decoding. */
const MAX_FRAME = 640

/**
 * Reads the PC's pairing QR code with the camera, inside the app (M1.3), so the Home Screen app pairs
 * itself instead of the iPhone's Camera app opening Safari. The camera runs only while this view is
 * open and stops on success, Cancel, or when the page is hidden. Frames stay on the phone: each is
 * drawn to an in-memory canvas, decoded (jsQR, loaded only here) and overwritten by the next; nothing
 * is stored or sent. Only this PC's own pairing link is accepted (pairing.ts).
 */
export default function QrScanner({ onToken, onCancel, onUseCode }: QrScannerProps) {
  const video = useRef<HTMLVideoElement>(null)
  const callbacks = useRef({ onToken, onCancel })
  const [problem, setProblem] = useState<Problem | null>(null)
  const [rejected, setRejected] = useState<Rejection | null>(null)

  useEffect(() => {
    callbacks.current = { onToken, onCancel }
  })

  useEffect(() => {
    let stream: MediaStream | null = null
    let timer: ReturnType<typeof setTimeout> | null = null
    let stopped = false
    const canvas = document.createElement('canvas')
    const context = canvas.getContext('2d', { willReadFrequently: true })

    const stop = () => {
      stopped = true
      if (timer !== null) clearTimeout(timer)
      for (const track of stream?.getTracks() ?? []) track.stop()
      stream = null
      if (video.current) video.current.srcObject = null
      canvas.width = 0 // Drops the last frame.
      canvas.height = 0
    }
    const hidden = () => {
      if (document.visibilityState !== 'hidden') return
      stop()
      callbacks.current.onCancel()
    }
    document.addEventListener('visibilitychange', hidden)

    void (async () => {
      const decoder = import('jsqr') // Loads while the camera starts.
      try {
        stream = await navigator.mediaDevices.getUserMedia({ video: { facingMode: { ideal: 'environment' } }, audio: false })
      } catch (error) {
        if (!stopped) setProblem(describe(error))
        return
      }
      const element = video.current
      if (stopped || !element) {
        stop()
        return
      }
      element.srcObject = stream
      await element.play().catch(() => undefined)
      let jsQR: (typeof import('jsqr'))['default']
      try {
        jsQR = (await decoder).default
      } catch {
        if (!stopped) setProblem('failed')
        stop()
        return
      }

      const scan = () => {
        timer = null
        if (stopped) return
        if (context && element.readyState >= 2 && element.videoWidth > 0) {
          const scale = Math.min(1, MAX_FRAME / Math.max(element.videoWidth, element.videoHeight))
          canvas.width = Math.round(element.videoWidth * scale)
          canvas.height = Math.round(element.videoHeight * scale)
          context.drawImage(element, 0, 0, canvas.width, canvas.height)
          const image = context.getImageData(0, 0, canvas.width, canvas.height)
          const found = jsQR(image.data, image.width, image.height, { inversionAttempts: 'attemptBoth' })
          if (found?.data) {
            const result = parsePairingLink(found.data, window.location.origin)
            if (result.ok) {
              stop()
              callbacks.current.onToken(result.token)
              return
            }
            setRejected(result.reason)
          }
        }
        timer = setTimeout(scan, SCAN_INTERVAL_MS)
      }
      scan()
    })()

    return () => {
      document.removeEventListener('visibilitychange', hidden)
      stop()
    }
  }, [])

  return (
    <div className="scanner" role="dialog" aria-modal="true" aria-label="Scan the pairing QR code">
      <video ref={video} className="scanner-video" playsInline muted autoPlay aria-hidden="true" />
      {!problem && <div className="scanner-frame" aria-hidden="true" />}
      <div className="scanner-bar">
        <p className="scanner-hint" role="status">
          {problem ? PROBLEMS[problem] : rejected ? REJECTIONS[rejected] : 'Point the camera at the QR code in the Companion window on your PC.'}
        </p>
        <div className="scanner-actions">
          {problem && (
            <button type="button" className="panel-action primary" onClick={onUseCode}>
              Enter code instead
            </button>
          )}
          <button type="button" className="panel-action" onClick={onCancel}>
            Cancel
          </button>
        </div>
      </div>
    </div>
  )
}

const PROBLEMS: Record<Problem, string> = {
  denied: 'Companion can’t use the camera. Allow it in the iPhone’s Settings, or enter the code shown on the PC instead.',
  'no-camera': 'No camera is available. Enter the code shown on the PC instead.',
  failed: 'The camera couldn’t start. Enter the code shown on the PC instead.',
}

const REJECTIONS: Record<Rejection, string> = {
  'not-a-link': 'That isn’t a Companion pairing code. Point the camera at the QR code in the Companion window.',
  'other-pc': 'That QR code belongs to another PC or an old address. Use the one in this PC’s Companion window.',
  'not-pairing': 'That isn’t a pairing QR code. Use the one in the Companion window on your PC.',
}

function describe(error: unknown): Problem {
  const name = error instanceof DOMException || error instanceof Error ? error.name : ''
  if (name === 'NotAllowedError' || name === 'SecurityError') return 'denied'
  if (name === 'NotFoundError' || name === 'OverconstrainedError' || name === 'TypeError') return 'no-camera'
  return 'failed'
}
