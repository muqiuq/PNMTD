import { call, client, type Schemas } from './client'
import type { PasskeyCredential } from './webauthn'

export type CurrentUser = Schemas['CurrentUser']
export type SessionFlags = Schemas['SessionFlags']
export type SessionTimes = Schemas['SessionTimes']
export type LoginResponse = Schemas['LoginResponse']
export type TotpSetup = Schemas['TotpSetup']
export type SystemInfo = Schemas['SystemInfo']
export type PasskeyList = Schemas['PasskeyList']
export type PasskeyItem = Schemas['PasskeyItem']
export type AuthMethods = Schemas['AuthMethods']

/** Adding or removing a passkey after 10 minutes asks who it is (docs/more-features-2-plan.md §3.4). */
export interface StepUp {
  password?: string
  code?: string
}

/** Sign-in, the session and the own account (docs/webui-migration-plan.md §4.5, §4.9). */
export const authApi = {
  info: () => call(client.GET('/api/v1/system/info')),
  me: () => call(client.GET('/api/v1/auth/me')),
  login: (username: string, password: string) =>
    call(client.POST('/api/v1/auth/login', { body: { username, password } })),
  loginTotp: (code: string) => call(client.POST('/api/v1/auth/login/totp', { body: { code } })),
  /** The day's 2FA code (docs/mcp-plan.md §3.3): the session goes on. */
  totpDaily: (code: string) => call(client.POST('/api/v1/auth/totp/daily', { body: { code } })),
  logout: () => call(client.POST('/api/v1/auth/logout')),
  changePassword: (currentPassword: string, newPassword: string) =>
    call(client.POST('/api/v1/account/password', { body: { currentPassword, newPassword } })),
  revokeSessions: () => call(client.POST('/api/v1/account/sessions/revoke')),
  totpSetup: () => call(client.POST('/api/v1/account/totp/setup')),
  totpConfirm: (code: string) => call(client.POST('/api/v1/account/totp/confirm', { body: { code } })),
  /** One's own design (docs/user-designs-plan.md §5): an id, or 'default'. */
  saveDesign: (designId: string) => call(client.PUT('/api/v1/account/design', { body: { designId } })),
  totpDisable: (password: string, code: string) =>
    call(client.POST('/api/v1/account/totp/disable', { body: { password, code } })),

  // Passkeys and security keys (docs/more-features-2-plan.md §3.3, §3.4).
  /** What the login page offers before anything is typed. */
  methods: () => call(client.GET('/api/v1/auth/methods')),
  loginPasskeyOptions: (username?: string) =>
    call(client.POST('/api/v1/auth/login/passkey/options', { body: { username: username || null } })),
  loginPasskey: (credential: PasskeyCredential) =>
    call(client.POST('/api/v1/auth/login/passkey', { body: { credential } })),
  passkeyDailyOptions: () => call(client.POST('/api/v1/auth/passkey/daily/options')),
  passkeyDaily: (credential: PasskeyCredential) =>
    call(client.POST('/api/v1/auth/passkey/daily', { body: { credential } })),
  passkeys: () => call(client.GET('/api/v1/account/passkeys')),
  passkeyOptions: (stepUp: StepUp = {}) =>
    call(
      client.POST('/api/v1/account/passkeys/options', {
        body: { password: stepUp.password || null, code: stepUp.code || null },
      }),
    ),
  addPasskey: (name: string, credential: PasskeyCredential) =>
    call(client.POST('/api/v1/account/passkeys', { body: { name: name || null, credential } })),
  renamePasskey: (id: string, name: string) =>
    call(client.PUT('/api/v1/account/passkeys/{passkeyId}', { params: { path: { passkeyId: id } }, body: { name } })),
  removePasskey: (id: string, stepUp: StepUp = {}) =>
    call(
      client.POST('/api/v1/account/passkeys/{passkeyId}/remove', {
        params: { path: { passkeyId: id } },
        body: { password: stepUp.password || null, code: stepUp.code || null },
      }),
    ),
}
