<script setup lang="ts">
import Button from 'primevue/button'
import InputOtp from 'primevue/inputotp'
import Message from 'primevue/message'
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { authApi } from '@/api/auth'
import { ApiError } from '@/api/client'
import { getPasskey, passkeyMessage, passkeysSupported } from '@/api/webauthn'
import { safeReturnUrl } from '@/router/guard'
import { signInMessage } from './messages'
import { continueSignIn, offeredSteps } from './signInSteps'

/**
 * The next step of a sign-in (§4.5, docs/more-features-2-plan.md §3.3), within 5 minutes of the one before: the code from the
 * authenticator app, a passkey or security key, or either (?next=choose&options=totp,passkey). Without a query: the code.
 */
const route = useRoute()
const router = useRouter()

const code = ref('')
const busy = ref(false)
const error = ref<string | null>(null)
const returnUrl = computed(() => safeReturnUrl(route.query.returnUrl))
const steps = computed(() => offeredSteps(route.query.next, route.query.options))
const passkeyUsable = computed(() => steps.value.passkey && passkeysSupported())
const title = computed(() => (steps.value.totp ? 'Two-factor authentication' : 'Passkey or security key'))

onMounted(focusCode)

async function focusCode() {
  await nextTick()
  document.querySelector<HTMLInputElement>('.otp input')?.focus()
}

async function expired(e: unknown) {
  if (e instanceof ApiError && e.code === 'login_expired') {
    await router.replace({
      name: 'login',
      query: { expired: '1', ...(returnUrl.value ? { returnUrl: returnUrl.value } : {}) },
    })
    return true
  }
  return false
}

async function submit() {
  if (code.value.length !== 6 || busy.value) {
    return
  }
  busy.value = true
  error.value = null
  try {
    await continueSignIn(await authApi.loginTotp(code.value), router, returnUrl.value)
    code.value = ''
  } catch (e) {
    if (await expired(e)) return
    error.value = signInMessage(e)
    code.value = ''
    await focusCode()
  } finally {
    busy.value = false
  }
}

async function usePasskey() {
  if (busy.value) return
  busy.value = true
  error.value = null
  try {
    const options = await authApi.loginPasskeyOptions()
    const credential = await getPasskey(options)
    await continueSignIn(await authApi.loginPasskey(credential), router, returnUrl.value)
  } catch (e) {
    if (await expired(e)) return
    error.value =
      e instanceof ApiError && e.code === 'invalid_passkey'
        ? 'The passkey was not accepted. Try again, or use another one.'
        : e instanceof DOMException
          ? passkeyMessage(e)
          : signInMessage(e)
  } finally {
    busy.value = false
  }
}

// The sixth digit submits.
watch(code, (value) => {
  if (value?.length === 6) {
    void submit()
  }
})
</script>

<template>
  <form class="form" novalidate @submit.prevent="submit">
    <h1>{{ title }}</h1>
    <Message v-if="error" severity="error" :closable="false" role="alert">{{ error }}</Message>
    <template v-if="steps.totp">
      <p class="muted intro">Enter the 6-digit code that your authenticator app shows for this account.</p>
      <div class="field">
        <label id="code-label">Code</label>
        <InputOtp v-model="code" class="otp" :length="6" integer-only aria-labelledby="code-label" :disabled="busy" />
      </div>
      <Button type="submit" label="Verify" :loading="busy && code.length === 6" :disabled="code.length !== 6" fluid />
    </template>
    <template v-if="steps.passkey">
      <div v-if="steps.totp" class="or muted" role="separator">or</div>
      <p v-else class="muted intro">Confirm with one of your passkeys or security keys.</p>
      <Message v-if="!passkeyUsable" severity="warn" :closable="false"
        >This browser can't use passkeys here: open PNMT on its https address.</Message
      >
      <Button
        type="button"
        label="Use a passkey or security key"
        icon="pi pi-key"
        :severity="steps.totp ? 'secondary' : undefined"
        :outlined="steps.totp"
        fluid
        :loading="busy && code.length !== 6"
        :disabled="!passkeyUsable"
        @click="usePasskey"
      />
    </template>
    <RouterLink :to="{ name: 'login', query: returnUrl ? { returnUrl } : {} }" class="back"
      >Back to the password</RouterLink
    >
  </form>
</template>

<style scoped>
.intro {
  margin: 0;
}

.otp {
  justify-content: space-between;
}

.otp :deep(input) {
  width: 2.75rem;
  height: 2.75rem;
  font-size: 1.25rem;
  text-align: center;
  font-family: var(--pnmt-mono);
}

.or {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  font-size: 0.857rem;
}

.or::before,
.or::after {
  content: '';
  flex: 1;
  border-top: 1px solid var(--pnmt-border);
}

.back {
  text-align: center;
}
</style>
