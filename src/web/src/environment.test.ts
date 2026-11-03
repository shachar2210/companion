import { describe, expect, it, vi } from 'vitest'
import { deviceNameFromUserAgent, takePairingToken, transport } from './environment'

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
