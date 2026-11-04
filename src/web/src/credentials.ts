export interface DeviceCredential {
  deviceId: string
  secret: string
  pairedAt: number
  /** The PC's name from its last session.ready, for "Connecting to <PC>". Not a secret. */
  hostName?: string
}

export interface CredentialStore {
  load(): DeviceCredential | null
  save(credential: DeviceCredential): void
  /**
   * Forgets the credential. With `deviceId`, only if the stored one is that device: another page of
   * the same app may have paired again meanwhile, and its new credential must survive the old one's
   * refusal.
   */
  clear(deviceId?: string): void
}

const KEY = 'companion.device.v1'

/**
 * Keeps the device credential in localStorage. The storage origin is the host's IP and port, so a
 * new IP means pairing again. If storage is unavailable (private browsing, blocked site data), the
 * credential lives in memory and pairing lasts until the page is closed.
 */
export function createCredentialStore(storage: Storage | null = safeLocalStorage()): CredentialStore {
  let memory: DeviceCredential | null = null
  return {
    load() {
      try {
        const raw = storage?.getItem(KEY)
        if (raw) {
          const value: unknown = JSON.parse(raw)
          if (isCredential(value)) return value
        }
      } catch {
        // Fall through to the in-memory copy.
      }
      return memory
    },
    save(credential) {
      memory = credential
      try {
        storage?.setItem(KEY, JSON.stringify(credential))
      } catch {
        // Memory only.
      }
    },
    clear(deviceId) {
      if (deviceId !== undefined && this.load()?.deviceId !== deviceId) return
      memory = null
      try {
        storage?.removeItem(KEY)
      } catch {
        // Nothing stored.
      }
    },
  }
}

function safeLocalStorage(): Storage | null {
  try {
    return globalThis.localStorage ?? null
  } catch {
    return null
  }
}

function isCredential(value: unknown): value is DeviceCredential {
  if (typeof value !== 'object' || value === null) return false
  const v = value as Record<string, unknown>
  return typeof v.deviceId === 'string' && typeof v.secret === 'string' && typeof v.pairedAt === 'number' && (v.hostName === undefined || typeof v.hostName === 'string')
}
