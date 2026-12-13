<script setup lang="ts">
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Password from 'primevue/password'
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { authApi, type AuthMethods } from '@/api/auth'
import { ApiError } from '@/api/client'
import { conditionalSupported, getPasskey, passkeyMessage, passkeysSupported } from '@/api/webauthn'
import { safeReturnUrl } from '@/router/guard'
import { signInMessage } from './messages'
import { continueSignIn } from './signInSteps'

/**
 * Step 1 of the sign-in (§4.5): the password, or where the mode allows it a passkey first (docs/more-features-2-plan.md §3.7), with
 * the button or straight from the username field (conditional UI). What follows comes from the server: the code, a passkey, or done.
 */
const route = useRoute()
const router = useRouter()

const username = ref('')
const password = ref('')
const busy = ref(false)
const passkeyBusy = ref(false)
const error = ref<string | null>(route.query.expired ? 'The sign-in has expired. Enter your password again.' : null)
/** The monthly sign-in (docs/mcp-plan.md §3.2): a note, not an error. */
const monthly = computed(() => route.query.reason === 'monthly')
/** After a passkey, where the password follows it. */
const afterPasskey = computed(() => route.query.step === 'password')
const returnUrl = computed(() => safeReturnUrl(route.query.returnUrl))
const methods = ref<AuthMethods | null>(null)
const passkeyFirst = computed(() => !afterPasskey.value && methods.value?.passkeyFirst === true && passkeysSupported())
let conditional: AbortController | null = null

onMounted(async () => {
  try {
    methods.value = await authApi.methods()
  } catch {
    methods.value = null
  }
  if (passkeyFirst.value && (await conditionalSupported())) {
    void offerInUsernameField()
  }
})

onBeforeUnmount(() => conditional?.abort())

/** Conditional UI: the browser lists discoverable passkeys under the username field; picking one signs in. */
async function offerInUsernameField() {
  conditional = new AbortController()
  const signal = conditional.signal
  try {
    const options = await authApi.loginPasskeyOptions()
    const credential = await getPasskey(options, { conditional: true, signal })
    await finishPasskey(() => authApi.loginPasskey(credential))
  } catch (e) {
    // Aborted (the button, the password) or nothing picked: quietly; a browser that refused: say why.
    const message = signal.aborted ? null : passkeyMessage(e)
    if (message) error.value = message
  }
}

async function finishPasskey(step: () => ReturnType<typeof authApi.loginPasskey>) {
  passkeyBusy.value = true
  error.value = null
  try {
    await continueSignIn(await step(), router, returnUrl.value)
  } catch (e) {
    error.value =
      e instanceof ApiError && e.code === 'invalid_passkey' ? 'The passkey was not accepted.' : signInMessage(e)
  } finally {
    passkeyBusy.value = false
  }
}

/** The button: the passkeys of the typed name (security keys need it), or any discoverable one. */
async function signInWithPasskey() {
  conditional?.abort()
  conditional = null
  error.value = null
  passkeyBusy.value = true
  try {
    const options = await authApi.loginPasskeyOptions(username.value.trim())
    const credential = await getPasskey(options)
    await finishPasskey(() => authApi.loginPasskey(credential))
  } catch (e) {
    const message = passkeyMessage(e)
    error.value = message ?? (e instanceof DOMException ? null : signInMessage(e))
  } finally {
    passkeyBusy.value = false
  }
}

async function submit() {
  if (!username.value.trim() || !password.value) {
    error.value = 'Enter your username and password.'
    return
  }
  busy.value = true
  error.value = null
  try {
    conditional?.abort()
    await continueSignIn(await authApi.login(username.value.trim(), password.value), router, returnUrl.value)
  } catch (e) {
    error.value =
      e instanceof ApiError && e.code === 'passkey_required'
        ? 'This account signs in with a passkey: use the button below.'
        : signInMessage(e)
    if (e instanceof ApiError && e.code === 'invalid_credentials') {
      password.value = ''
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="form" novalidate @submit.prevent="submit">
    <h1>Sign in</h1>
    <Message v-if="monthly && !error" severity="info" :closable="false"
      >Please sign in again: PNMT asks for the password once a month.</Message
    >
    <Message v-if="afterPasskey && !error" severity="info" :closable="false"
      >Passkey accepted. Now enter your password.</Message
    >
    <Message v-if="error" severity="error" :closable="false" role="alert">{{ error }}</Message>
    <div class="field">
      <label for="username">Username</label>
      <InputText
        id="username"
        v-model="username"
        :autocomplete="passkeyFirst ? 'username webauthn' : 'username'"
        autofocus
        autocapitalize="none"
        spellcheck="false"
      />
    </div>
    <div class="field">
      <label for="password">Password</label>
      <Password
        v-model="password"
        input-id="password"
        :feedback="false"
        toggle-mask
        fluid
        :input-props="{ autocomplete: 'current-password' }"
      />
    </div>
    <Button type="submit" label="Sign in" :loading="busy" :disabled="passkeyBusy" fluid />
    <template v-if="passkeyFirst">
      <div class="or muted" role="separator">or</div>
      <Button
        type="button"
        label="Sign in with a passkey or security key"
        icon="pi pi-key"
        severity="secondary"
        outlined
        fluid
        :loading="passkeyBusy"
        :disabled="busy"
        @click="signInWithPasskey"
      />
      <p class="muted small hint">A security key without a saved sign-in needs your username first.</p>
    </template>
  </form>
</template>

<style scoped>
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

.hint {
  margin: 0;
  text-align: center;
}
</style>
