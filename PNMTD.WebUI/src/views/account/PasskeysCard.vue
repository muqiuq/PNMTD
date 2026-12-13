<script setup lang="ts">
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import InputOtp from 'primevue/inputotp'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Password from 'primevue/password'
import Tag from 'primevue/tag'
import { useQuery } from '@tanstack/vue-query'
import { computed, ref } from 'vue'
import { authApi, type PasskeyItem } from '@/api/auth'
import { ApiError } from '@/api/client'
import { queryClient } from '@/api/queries'
import { keys } from '@/api/resources'
import { passkeysSupported } from '@/api/webauthn'
import RelativeTime from '@/components/RelativeTime.vue'
import { useNotify } from '@/composables/useNotify'
import { formatAbsolute } from '@/format'
import { useSession } from '@/stores/session'
import PasskeyAddForm from './PasskeyAddForm.vue'

/**
 * Passkeys and security keys (docs/more-features-2-plan.md §3.4, §3.7): the list with Rename and Remove, and Add, up to the limit.
 * Adding or removing more than 10 minutes after the sign-in asks for the password (or the code). Both end the other sessions.
 */
const session = useSession()
const notify = useNotify()
const query = useQuery({ queryKey: keys.passkeys, queryFn: authApi.passkeys })
const list = computed(() => query.data.value)
const browserCan = passkeysSupported()

/** What the mode means for this user, in a sentence. */
const modeText = computed(() => {
  switch (list.value?.mode) {
    case 'PasswordAndOtpAndPasskey':
      return 'Signing in needs your password, a passkey and, if you use the authenticator app, its code.'
    case 'PasskeyAndOtp':
      return 'You sign in with a passkey (and the code, if you use the authenticator app). The password only serves to add the first one.'
    case 'PasswordAndOtpOrPasskeyOnly':
      return 'A passkey that asks for your PIN or fingerprint signs you in on its own. Otherwise: your password and, if you use it, the code.'
    default:
      return 'After your password, a passkey or security key can stand in for the authenticator app’s code.'
  }
})

const needsStepUp = () => !list.value?.freshUntil || new Date(list.value.freshUntil).getTime() < Date.now()

async function refresh() {
  await queryClient.invalidateQueries({ queryKey: keys.passkeys })
  await session.load(true)
}

const adding = ref(false)
const addNeedsStepUp = ref(false)
function openAdd() {
  addNeedsStepUp.value = needsStepUp()
  adding.value = true
}
async function added(item: PasskeyItem) {
  adding.value = false
  await refresh()
  notify.success(`${item.name} added`, 'Your other sessions were signed out.')
}

// --- rename -------------------------------------------------------------------------------------------------------------
const renaming = ref<string | null>(null)
const newName = ref('')
function startRename(item: PasskeyItem) {
  renaming.value = item.id
  newName.value = item.name
}
async function saveRename(item: PasskeyItem) {
  const name = newName.value.trim()
  renaming.value = null
  if (!name || name === item.name) return
  try {
    await authApi.renamePasskey(item.id, name)
    await queryClient.invalidateQueries({ queryKey: keys.passkeys })
  } catch (e) {
    notify.error(e, 'Not renamed')
  }
}

// --- remove -------------------------------------------------------------------------------------------------------------
const removing = ref<PasskeyItem | null>(null)
const removeNeedsStepUp = ref(false)
const password = ref('')
const code = ref('')
const removeError = ref<string | null>(null)
const removeBusy = ref(false)
function openRemove(item: PasskeyItem) {
  removing.value = item
  removeNeedsStepUp.value = needsStepUp()
  password.value = code.value = ''
  removeError.value = null
}
async function remove() {
  const item = removing.value!
  removeBusy.value = true
  removeError.value = null
  try {
    await authApi.removePasskey(item.id, removeNeedsStepUp.value ? { password: password.value, code: code.value } : {})
    removing.value = null
    await refresh()
    notify.success(`${item.name} removed`, 'Your other sessions were signed out.')
  } catch (e) {
    removeError.value =
      e instanceof ApiError
        ? (e.field('password') ?? e.field('code') ?? e.message)
        : 'The passkey could not be removed.'
  } finally {
    removeBusy.value = false
  }
}
</script>

<template>
  <section class="panel" aria-labelledby="passkeys-title">
    <div id="passkeys-title" class="panel-header">
      Passkeys and security keys
      <span v-if="list" class="muted count">{{ list.items.length }} of {{ list.max }}</span>
    </div>
    <div class="panel-body form">
      <p class="text">{{ modeText }}</p>
      <Message v-if="list && !list.available" severity="warn" :closable="false"
        >Passkeys need PNMT's address: an administrator sets PublicBaseUrl (https).</Message
      >
      <Message v-else-if="list && !browserCan" severity="warn" :closable="false"
        >This browser can't use passkeys here: open PNMT on its https address.</Message
      >
      <Message v-if="list?.required && !list.items.length" severity="info" :closable="false"
        >A passkey is required for your account.</Message
      >
      <ul v-if="list?.items.length" class="keys">
        <li v-for="item in list.items" :key="item.id" class="key">
          <i class="pi pi-key muted" aria-hidden="true" />
          <div class="key-main">
            <InputText
              v-if="renaming === item.id"
              v-model="newName"
              size="small"
              maxlength="100"
              :aria-label="`New name for ${item.name}`"
              autofocus
              @keydown.enter.prevent="saveRename(item)"
              @keydown.esc.prevent="renaming = null"
              @blur="saveRename(item)"
            />
            <span v-else class="strong">{{ item.name }}</span>
            <span class="muted small">
              Added {{ formatAbsolute(item.createdAt) }} ·
              <template v-if="item.lastUsedAt">last used <RelativeTime :value="item.lastUsedAt" /></template>
              <template v-else>not used yet</template>
            </span>
            <span class="tags">
              <Tag v-if="item.isBackedUp" value="Synced" severity="secondary" />
              <Tag
                v-if="!item.isUserVerifying"
                v-tooltip.bottom="
                  'It asked for no PIN or fingerprint: it works after your password, not on its own. Set a PIN on the key to change that.'
                "
                value="Second step only"
                severity="warn"
              />
            </span>
          </div>
          <div class="key-actions">
            <Button
              icon="pi pi-pencil"
              text
              rounded
              severity="secondary"
              size="small"
              :aria-label="`Rename ${item.name}`"
              @click="startRename(item)"
            />
            <Button
              icon="pi pi-trash"
              text
              rounded
              severity="secondary"
              size="small"
              :aria-label="`Remove ${item.name}`"
              @click="openRemove(item)"
            />
          </div>
        </li>
      </ul>
      <p v-else-if="list" class="muted text">No passkeys yet.</p>
      <div>
        <Button
          label="Add a passkey or security key"
          icon="pi pi-plus"
          :disabled="!list?.available || !browserCan || list.items.length >= list.max"
          @click="openAdd"
        />
      </div>
    </div>

    <Dialog v-model:visible="adding" modal header="Add a passkey or security key" :style="{ width: '28rem' }">
      <p class="muted text">
        Your browser asks which one to use: this device (Touch ID, Windows Hello), a phone, or a security key such as a
        YubiKey.
      </p>
      <PasskeyAddForm v-if="list" :needs-step-up="addNeedsStepUp" :step-up-with="list.stepUpWith" @added="added">
        <template #actions><Button label="Cancel" severity="secondary" text @click="adding = false" /></template>
      </PasskeyAddForm>
    </Dialog>

    <Dialog
      :visible="!!removing"
      modal
      :header="`Remove ${removing?.name ?? ''}?`"
      :style="{ width: '26rem' }"
      @update:visible="(v: boolean) => !v && (removing = null)"
    >
      <form class="form" novalidate @submit.prevent="remove">
        <p class="text">It no longer signs you in. Your other sessions are signed out.</p>
        <Message v-if="removeError" severity="error" :closable="false" role="alert">{{ removeError }}</Message>
        <template v-if="removeNeedsStepUp && list">
          <div v-if="list.stepUpWith === 'code'" class="field">
            <label id="remove-code-label">Code from your authenticator app</label>
            <InputOtp v-model="code" :length="6" integer-only aria-labelledby="remove-code-label" />
          </div>
          <div v-else class="field">
            <label for="remove-password">Your password</label>
            <input type="text" name="username" autocomplete="username" hidden />
            <Password
              v-model="password"
              input-id="remove-password"
              :feedback="false"
              toggle-mask
              fluid
              :input-props="{ autocomplete: 'current-password' }"
            />
          </div>
        </template>
        <div class="form-actions">
          <Button type="submit" label="Remove" severity="danger" :loading="removeBusy" />
          <Button label="Cancel" severity="secondary" text @click="removing = null" />
        </div>
      </form>
    </Dialog>
  </section>
</template>

<style scoped>
.text {
  margin: 0;
}

.count {
  margin-left: auto;
  font-weight: 400;
}

.keys {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.key {
  display: flex;
  align-items: flex-start;
  gap: var(--pnmt-space-2);
  padding: var(--pnmt-space-2) 0;
  border-bottom: 1px solid var(--pnmt-border);
}

.key > .pi {
  margin-top: 0.2rem;
}

.key-main {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
  flex: 1;
}

.strong {
  font-weight: 500;
}

.tags {
  display: flex;
  gap: var(--pnmt-space-1);
  flex-wrap: wrap;
}

.key-actions {
  display: flex;
  flex: none;
}
</style>
