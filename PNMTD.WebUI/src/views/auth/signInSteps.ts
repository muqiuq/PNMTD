import type { Router } from 'vue-router'
import type { LoginResponse } from '@/api/auth'
import { nextAfterSignIn } from '@/router/guard'
import { useSession } from '@/stores/session'

/**
 * Where a sign-in step's answer leads (docs/more-features-2-plan.md §3.3): signed in, or the next step. `next` is done, totp, passkey,
 * password or choose (one of `options`).
 */
export async function continueSignIn(result: LoginResponse, router: Router, returnUrl: string | null) {
  const back = returnUrl ? { returnUrl } : {}
  if (result.next === 'done') {
    const session = useSession()
    session.set(result.user!, result.flags!)
    await session.loadInfo()
    await router.replace(nextAfterSignIn(result.flags!, returnUrl))
    return
  }
  if (result.next === 'password') {
    // A passkey first, where the password follows it (PasswordAndOtpOrPasskey after a passkey).
    await router.replace({ name: 'login', query: { ...back, step: 'password' } })
    return
  }
  await router.push({
    name: 'login-2fa',
    query: { ...back, next: result.next, ...(result.options?.length ? { options: result.options.join(',') } : {}) },
  })
}

/** Which second steps the 2FA screen offers, from its query: the code, a passkey, or either. Without a query: the code. */
export function offeredSteps(next: unknown, options: unknown): { totp: boolean; passkey: boolean } {
  if (next === 'passkey') return { totp: false, passkey: true }
  if (next === 'choose') {
    const list = typeof options === 'string' ? options.split(',') : []
    return { totp: list.includes('totp'), passkey: list.includes('passkey') }
  }
  return { totp: true, passkey: false }
}
