import type { PasskeyCreationOptions, RoadLockInfo, RoadLockKind } from '@/roadboard/types'
import { read, write } from './storage'

/**
 * The lock's part on the phone (docs/roadboard-plan.md §5.7): the PIN's PBKDF2 hash and salt for unlocking without a connection, the
 * biometric credential's id, the challenge PNMT handed out in advance, and the wrong PINs counted here too.
 */
export type LocalLock = {
  kind: RoadLockKind
  lockAfterMinutes: number
  required: boolean
  salt?: string
  hash?: string
  credentialId?: string | null
  rpId?: string | null
  challenge?: string | null
  challengeUntil?: string | null
  failures?: number
  biometricsAvailable?: boolean
}

export const ITERATIONS = 600_000

export function localLock(): LocalLock | null {
  return read<LocalLock>('lock')?.data ?? null
}

export function saveLocalLock(lock: LocalLock): void {
  write('lock', lock)
}

/** The server's lock info merged into the local record: the PIN's hash stays. */
export function mergeLock(info: RoadLockInfo): LocalLock {
  const old = localLock()
  const next: LocalLock = {
    ...(old ?? {}),
    kind: info.kind,
    lockAfterMinutes: info.lockAfterMinutes,
    required: info.required,
    credentialId: info.credentialId ?? null,
    rpId: info.rpId ?? null,
    challenge: info.challenge ?? null,
    challengeUntil: info.challengeUntil ?? null,
    biometricsAvailable: info.biometricsAvailable,
  }
  if (info.kind === 'Off') {
    delete next.hash
    delete next.salt
  }
  saveLocalLock(next)
  return next
}

export function b64url(bytes: ArrayBuffer | Uint8Array): string {
  const array = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes)
  let text = ''
  for (const b of array) text += String.fromCharCode(b)
  return btoa(text).replaceAll('+', '-').replaceAll('/', '_').replace(/=+$/, '')
}

export function fromB64url(text: string): Uint8Array<ArrayBuffer> {
  const padded = text.replaceAll('-', '+').replaceAll('_', '/') + '==='.slice((text.length + 3) % 4)
  const raw = atob(padded)
  const out = new Uint8Array(new ArrayBuffer(raw.length))
  for (let i = 0; i < raw.length; i++) out[i] = raw.charCodeAt(i)
  return out
}

/** PBKDF2-SHA-256 of the PIN; null where the browser has no WebCrypto (plain http). */
export async function hashPin(pin: string, salt: string): Promise<string | null> {
  if (!globalThis.crypto?.subtle) return null
  const key = await crypto.subtle.importKey('raw', new TextEncoder().encode(pin), 'PBKDF2', false, ['deriveBits'])
  const bits = await crypto.subtle.deriveBits(
    { name: 'PBKDF2', hash: 'SHA-256', salt: fromB64url(salt), iterations: ITERATIONS },
    key,
    256,
  )
  return b64url(bits)
}

export async function rememberPin(pin: string): Promise<void> {
  const lock = localLock()
  if (!lock) return
  const salt = b64url(crypto.getRandomValues(new Uint8Array(16)))
  const hash = await hashPin(pin, salt)
  if (hash) saveLocalLock({ ...lock, salt, hash, failures: 0 })
}

/** The PIN against the local hash: true, false, or null when it can't be checked here. */
export async function checkPinLocally(pin: string): Promise<boolean | null> {
  const lock = localLock()
  if (!lock?.hash || !lock.salt) return null
  const hash = await hashPin(pin, lock.salt)
  return hash === null ? null : hash === lock.hash
}

export function biometricsSupported(): boolean {
  return typeof window !== 'undefined' && 'PublicKeyCredential' in window && !!navigator.credentials
}

/** A credential as JSON the server reads (WebAuthn's toJSON shape), for browsers without toJSON. */
function credentialJson(c: PublicKeyCredential): Record<string, unknown> {
  const r = c.response as AuthenticatorAttestationResponse & AuthenticatorAssertionResponse
  return {
    id: c.id,
    rawId: b64url(c.rawId),
    type: c.type,
    authenticatorAttachment: c.authenticatorAttachment,
    response: {
      clientDataJSON: b64url(r.clientDataJSON),
      ...('attestationObject' in r && r.attestationObject ? { attestationObject: b64url(r.attestationObject) } : {}),
      ...('authenticatorData' in r && r.authenticatorData ? { authenticatorData: b64url(r.authenticatorData) } : {}),
      ...('signature' in r && r.signature ? { signature: b64url(r.signature) } : {}),
      ...('userHandle' in r && r.userHandle ? { userHandle: b64url(r.userHandle) } : {}),
    },
    clientExtensionResults: {},
  }
}

/** A new credential on the phone's own authenticator, with user verification (fingerprint, face, or its screen lock). */
export async function createBiometric(options: PasskeyCreationOptions): Promise<Record<string, unknown>> {
  const credential = (await navigator.credentials.create({
    publicKey: {
      rp: options.rp,
      user: { id: fromB64url(options.user.id), name: options.user.name, displayName: options.user.displayName },
      challenge: fromB64url(options.challenge),
      pubKeyCredParams: options.pubKeyCredParams.map((p) => ({ type: 'public-key' as const, alg: p.alg })),
      timeout: options.timeout,
      authenticatorSelection: {
        authenticatorAttachment: 'platform',
        userVerification: 'required',
        residentKey: 'discouraged',
      },
      attestation: 'none',
    },
  })) as PublicKeyCredential | null
  if (!credential) throw new Error('No credential was made.')
  return credentialJson(credential)
}

/** The assertion over the challenge PNMT gave in advance: works without a connection (§5.7). */
export async function assertBiometric(lock: LocalLock): Promise<Record<string, unknown>> {
  if (!lock.challenge || !lock.credentialId) throw new Error('Biometrics aren’t ready on this device.')
  const credential = (await navigator.credentials.get({
    publicKey: {
      challenge: fromB64url(lock.challenge),
      rpId: lock.rpId ?? undefined,
      allowCredentials: [{ type: 'public-key', id: fromB64url(lock.credentialId) }],
      userVerification: 'required',
      timeout: 60_000,
    },
  })) as PublicKeyCredential | null
  if (!credential) throw new Error('Not confirmed.')
  return credentialJson(credential)
}

/** The 20 most common PINs, refused here as on the server (§5.7). */
export const commonPins = new Set([
  ...Array.from({ length: 10 }, (_, d) => String(d).repeat(4)),
  ...['1234', '4321', '1212', '2580', '0852', '1122', '1313', '0123', '9876', '2468'],
])
