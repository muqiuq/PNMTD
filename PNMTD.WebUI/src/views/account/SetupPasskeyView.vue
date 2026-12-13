<script setup lang="ts">
import Button from 'primevue/button'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import { useQuery } from '@tanstack/vue-query'
import { computed } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { authApi } from '@/api/auth'
import { keys } from '@/api/resources'
import { passkeysSupported } from '@/api/webauthn'
import { nextAfterSignIn, safeReturnUrl } from '@/router/guard'
import { useSession } from '@/stores/session'
import PasskeyAddForm from './PasskeyAddForm.vue'

/**
 * The required passkey (docs/more-features-2-plan.md §3.2, §3.7): Auth__PasskeyPolicy, or the mode PasskeyAndOtp, where it must ask for
 * a PIN or fingerprint. Nothing else works until one is added; then the page the user wanted.
 */
const route = useRoute()
const router = useRouter()
const session = useSession()
const returnUrl = computed(() => safeReturnUrl(route.query.returnUrl))
const query = useQuery({ queryKey: keys.passkeys, queryFn: authApi.passkeys })
const list = computed(() => query.data.value)
const firstFactor = computed(() => list.value?.mode === 'PasskeyAndOtp')
const browserCan = passkeysSupported()
const needsStepUp = computed(() => !list.value?.freshUntil || new Date(list.value.freshUntil).getTime() < Date.now())

async function added() {
  await session.load(true)
  if (session.flags?.passkeySetupRequired) {
    // A key without a PIN, where one is needed to sign in alone: the list says so.
    await query.refetch()
    return
  }
  await router.replace(nextAfterSignIn(session.flags!, returnUrl.value, false))
}

async function signOut() {
  await session.logout()
  await router.replace({ name: 'login' })
}
</script>

<template>
  <div class="form">
    <h1>Add a passkey</h1>
    <p class="muted text">
      Your account needs a passkey or security key before anything else.
      <template v-if="firstFactor">
        From then on you sign in with it instead of the password, so it must ask for a PIN or your fingerprint.
      </template>
      <template v-else>It is asked for after your password.</template>
      Your browser offers this device (Touch ID, Windows Hello), a phone, or a security key such as a YubiKey.
    </p>
    <div v-if="!list" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <template v-else>
      <Message v-if="firstFactor && list.items.some((k) => !k.isUserVerifying)" severity="warn" :closable="false"
        >The key you added asked for no PIN or fingerprint, so it can't sign you in on its own. Set a PIN on it, or add
        another one.</Message
      >
      <Message v-if="!list.available || !browserCan" severity="error" :closable="false"
        >This browser can't use passkeys here: open PNMT on its https address, or ask an administrator.</Message
      >
      <PasskeyAddForm v-else :needs-step-up="needsStepUp" :step-up-with="list.stepUpWith" @added="added" />
    </template>
    <Button label="Sign out" severity="secondary" text class="sign-out" @click="signOut" />
  </div>
</template>

<style scoped>
.text {
  margin: 0;
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-4);
}

.sign-out {
  align-self: center;
}
</style>
