import type { Schemas } from './client'

export type PasskeyCreationOptions = Schemas['PasskeyCreationOptions']
export type PasskeyRequestOptions = Schemas['PasskeyRequestOptions']
export type PasskeyCredential = Schemas['PasskeyCredential']

/**
 * Passkeys and security keys in the browser (docs/more-features-2-plan.md §3.6, §3.7), without a library: the server's options in
 * WebAuthn's JSON form become the buffers `navigator.credentials` wants, and its answer goes back as JSON (base64url).
 */

/** Base64url without padding (RFC 4648 §5). */
export function toBase64Url(buffer: ArrayBuffer | ArrayBufferView): string {
  const bytes =
    buffer instanceof ArrayBuffer
      ? new Uint8Array(buffer)
      : new Uint8Array(buffer.buffer, buffer.byteOffset, buffer.byteLength)
  let binary = ''
  for (const b of bytes) binary += String.fromCharCode(b)
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

export function fromBase64Url(text: string): ArrayBuffer {
  const base64 = text.replace(/-/g, '+').replace(/_/g, '/')
  const binary = atob(base64.padEnd(base64.length + ((4 - (base64.length % 4)) % 4), '='))
  const bytes = new Uint8Array(binary.length)
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes.buffer
}

/** Whether this browser can use passkeys at all (a secure context: https, or localhost). */
export function passkeysSupported(): boolean {
  return typeof window !== 'undefined' && window.isSecureContext && typeof window.PublicKeyCredential === 'function'
}

/** Whether the browser offers passkeys in the username field (conditional UI). */
export async function conditionalSupported(): Promise<boolean> {
  if (!passkeysSupported()) return false
  const check = (PublicKeyCredential as unknown as { isConditionalMediationAvailable?: () => Promise<boolean> })
    .isConditionalMediationAvailable
  try {
    return check ? await check.call(PublicKeyCredential) : false
  } catch {
    return false
  }
}

const descriptor = (d: { id: string; type: string; transports: string[] }): PublicKeyCredentialDescriptor => ({
  id: fromBase64Url(d.id),
  type: 'public-key',
  transports: d.transports as AuthenticatorTransport[],
})

/** A new passkey: `navigator.credentials.create()` with the server's options; null when the user cancelled. */
export async function createPasskey(options: PasskeyCreationOptions): Promise<PasskeyCredential> {
  const credential = (await navigator.credentials.create({
    publicKey: {
      rp: { id: options.rp.id, name: options.rp.name },
      user: { id: fromBase64Url(options.user.id), name: options.user.name, displayName: options.user.displayName },
      challenge: fromBase64Url(options.challenge),
      pubKeyCredParams: options.pubKeyCredParams.map((p) => ({ type: 'public-key', alg: Number(p.alg) })),
      timeout: Number(options.timeout),
      excludeCredentials: options.excludeCredentials.map(descriptor),
      authenticatorSelection: {
        residentKey: options.authenticatorSelection.residentKey as ResidentKeyRequirement,
        requireResidentKey: options.authenticatorSelection.requireResidentKey,
        userVerification: options.authenticatorSelection.userVerification as UserVerificationRequirement,
      },
      attestation: options.attestation as AttestationConveyancePreference,
      extensions: { credProps: options.extensions.credProps } as AuthenticationExtensionsClientInputs,
    },
  })) as PublicKeyCredential | null
  if (!credential) throw new DOMException('No passkey was made.', 'NotAllowedError')
  const response = credential.response as AuthenticatorAttestationResponse
  const extensions = credential.getClientExtensionResults() as { credProps?: { rk?: boolean } }
  return {
    id: credential.id,
    rawId: toBase64Url(credential.rawId),
    type: credential.type,
    authenticatorAttachment: credential.authenticatorAttachment ?? null,
    response: {
      clientDataJSON: toBase64Url(response.clientDataJSON),
      attestationObject: toBase64Url(response.attestationObject),
      transports: typeof response.getTransports === 'function' ? response.getTransports() : [],
      authenticatorData: null,
      signature: null,
      userHandle: null,
    },
    clientExtensionResults: { credProps: extensions.credProps ? { rk: extensions.credProps.rk ?? null } : null },
  }
}

/**
 * A sign-in with a passkey: `navigator.credentials.get()`. With `signal` and `conditional`, the browser offers passkeys in the
 * username field until the signal aborts.
 */
export async function getPasskey(
  options: PasskeyRequestOptions,
  how: { conditional?: boolean; signal?: AbortSignal } = {},
): Promise<PasskeyCredential> {
  const credential = (await navigator.credentials.get({
    publicKey: {
      challenge: fromBase64Url(options.challenge),
      timeout: Number(options.timeout),
      rpId: options.rpId,
      allowCredentials: options.allowCredentials.map(descriptor),
      userVerification: options.userVerification as UserVerificationRequirement,
    },
    ...(how.conditional ? { mediation: 'conditional' as CredentialMediationRequirement } : {}),
    ...(how.signal ? { signal: how.signal } : {}),
  })) as PublicKeyCredential | null
  if (!credential) throw new DOMException('No passkey was chosen.', 'NotAllowedError')
  const response = credential.response as AuthenticatorAssertionResponse
  return {
    id: credential.id,
    rawId: toBase64Url(credential.rawId),
    type: credential.type,
    authenticatorAttachment: credential.authenticatorAttachment ?? null,
    response: {
      clientDataJSON: toBase64Url(response.clientDataJSON),
      authenticatorData: toBase64Url(response.authenticatorData),
      signature: toBase64Url(response.signature),
      userHandle: response.userHandle ? toBase64Url(response.userHandle) : null,
      attestationObject: null,
      transports: null,
    },
    clientExtensionResults: null,
  }
}

/** Whether the browser's error means the user cancelled (or the time ran out): no error to show, just try again. */
export function cancelled(error: unknown): boolean {
  return error instanceof DOMException && (error.name === 'NotAllowedError' || error.name === 'AbortError')
}

/** What a failed passkey step tells the user; null when they cancelled. */
export function passkeyMessage(error: unknown): string | null {
  if (cancelled(error)) return null
  if (error instanceof DOMException) {
    switch (error.name) {
      case 'InvalidStateError':
        return 'This passkey or security key is registered already.'
      case 'SecurityError':
        return 'The browser refused: passkeys need PNMT on its https address.'
      case 'NotSupportedError':
        return 'This browser or key does not support what PNMT asks for.'
      default:
        return error.message
    }
  }
  return null
}
