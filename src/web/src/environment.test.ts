import { describe, expect, it, vi } from 'vitest'
import { deviceName, deviceNameFromUserAgent, isStandalone, takePairingToken, transport } from './environment'

describe('takePairingToken', () => {
  it('returns the token and removes it from the address bar and history entry', () => {
    const replaceState = vi.fn()
    const token = takePairingToken({ hash: '#pair=q3Jx9Vb2LmT0yKf8Hc1sZw', pathname: '/', search: '' }, { replaceState })
    expect(token).toBe('q3Jx9Vb2LmT0yKf8Hc1sZw')
    expect(replaceState).toHaveBeenCalledWith(null, '', '/')
  })

  it('removes a malformed token without using it', () => {
    const replaceState = vi.fn()
    expect(takePairingToken({ hash: '#pair=<script>', pathname: '/', search: '' }, { replaceState })).toBeNull()
    expect(replaceState).toHaveBeenCalledOnce()
  })

  it('leaves unrelated URLs alone', () => {
    const replaceState = vi.fn()
    expect(takePairingToken({ hash: '', pathname: '/', search: '' }, { replaceState })).toBeNull()
    expect(replaceState).not.toHaveBeenCalled()
  })
})

describe('transport', () => {
  it('labels an HTTPS page as encrypted', () => {
    expect(transport('https:')).toMatchObject({ secure: true, badge: 'HTTPS' })
  })

  it('keeps the development warning for anything else', () => {
    expect(transport('http:')).toMatchObject({ secure: false, badge: 'DEV · HTTP' })
    expect(transport('http:').description).toContain('unencrypted')
  })
})

describe('deviceNameFromUserAgent', () => {
  it('names common phones and tablets', () => {
    expect(deviceNameFromUserAgent('Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X)')).toBe('iPhone')
    expect(deviceNameFromUserAgent('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7)', 5)).toBe('iPad')
    expect(deviceNameFromUserAgent('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7)', 0)).toBe('Mac')
    expect(deviceNameFromUserAgent('Mozilla/5.0 (Linux; Android 16; Pixel 10)')).toBe('Android phone')
  })
})

describe('deviceName', () => {
  const SAFARI = 'Mozilla/5.0 (iPhone; CPU iPhone OS 27_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/27.0 Mobile/15E148 Safari/604.1'
  const HOME = 'Mozilla/5.0 (iPhone; CPU iPhone OS 27_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Mobile/15E148'

  it('says where the app runs, since Safari and the Home Screen app pair separately', () => {
    expect(deviceName(SAFARI, 5, false)).toBe('iPhone · Safari')
    expect(deviceName(HOME, 5, true)).toBe('iPhone · Home Screen')
    expect(deviceName(SAFARI.replace('Version/27.0', 'CriOS/140.0'), 5, false)).toBe('iPhone · Chrome')
  })

  it('fits the PC’s 64-character limit', () => {
    expect(deviceName(HOME, 5, true).length).toBeLessThanOrEqual(64)
  })
})

describe('isStandalone', () => {
  it('recognizes the Home Screen app by navigator.standalone or the display mode', () => {
    const win = (standalone: boolean | undefined, displayMode: boolean) =>
      ({ navigator: { standalone } as Navigator & { standalone?: boolean }, matchMedia: () => ({ matches: displayMode }) as unknown as MediaQueryList })
    expect(isStandalone(win(true, false))).toBe(true)
    expect(isStandalone(win(undefined, true))).toBe(true)
    expect(isStandalone(win(false, false))).toBe(false)
  })
})
