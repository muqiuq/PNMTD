<script setup lang="ts">
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Password from 'primevue/password'
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import { computed, ref } from 'vue'
import { authApi } from '@/api/auth'
import { ApiError } from '@/api/client'
import { keys } from '@/api/resources'
import { roadApi, roadKeys, type RoadLinkCreated } from '@/api/roadboard'
import CopyField from '@/components/CopyField.vue'
import QrCode from '@/components/QrCode.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import { useNotify } from '@/composables/useNotify'
import { formatAbsolute } from '@/format'
import { useSession } from '@/stores/session'

/**
 * The roadboard on one's account (docs/roadboard-plan.md §12.2), shown to everyone signed in: why it can't be used, if it can't (with the
 * way to the settings for whoever may change them); one's own devices, removable even then; and "Connect a device": a one-time link with its QR code, made after
 * the password (or the code) when the sign-in is older than 10 minutes, as for a passkey. Opening the link connects nothing; only the tap
 * on the phone does (§5.3).
 */
const notify = useNotify()
const session = useSession()
const canManage = computed(() => session.can('Roadboard', 'Manage'))
const roadUrl = '/pnmt-road/'
const { ask } = useActions()
const queryClient = useQueryClient()
const account = useQuery({ queryKey: roadKeys.account(), queryFn: roadApi.account })
const passkeys = useQuery({ queryKey: keys.passkeys, queryFn: authApi.passkeys })
const data = computed(() => account.data.value)
const link = ref<RoadLinkCreated | null>(null)
const making = ref(false)
const stepUp = ref(false)
const password = ref('')
const code = ref('')
const error = ref<string | null>(null)
const renaming = ref<string | null>(null)
const name = ref('')
const fresh = () => !!passkeys.data.value?.freshUntil && new Date(passkeys.data.value.freshUntil).getTime() > Date.now()
const stepUpWith = computed(() => passkeys.data.value?.stepUpWith ?? 'password')

async function make() {
  error.value = null
  if (!fresh() && !stepUp.value) {
    stepUp.value = true
    return
  }
  making.value = true
  try {
    link.value = await roadApi.link(stepUp.value ? { password: password.value, code: code.value } : {})
    stepUp.value = false
    password.value = code.value = ''
    await queryClient.invalidateQueries({ queryKey: roadKeys.account() })
  } catch (e) {
    error.value = e instanceof ApiError ? (e.field('password') ?? e.field('code') ?? e.message) : String(e)
    if (e instanceof ApiError && (e.field('password') || e.field('code'))) stepUp.value = true
  } finally {
    making.value = false
  }
}

async function withdraw() {
  await roadApi.withdrawLink()
  link.value = null
  await queryClient.invalidateQueries({ queryKey: roadKeys.account() })
}

async function remove(id: string, device: string) {
  if (
    !(await ask(
      `Remove ${device}?`,
      'It stops at once; the app on it logs out and deletes its data the next time it reaches PNMT.',
    ))
  )
    return
  try {
    await roadApi.removeOwn(id)
    await queryClient.invalidateQueries({ queryKey: roadKeys.account() })
    notify.success(`${device} removed`)
  } catch (e) {
    notify.error(e, 'Not removed')
  }
}

async function rename(id: string) {
  try {
    await roadApi.rename(id, name.value)
    renaming.value = null
    await queryClient.invalidateQueries({ queryKey: roadKeys.account() })
  } catch (e) {
    notify.error(e, 'Not renamed')
  }
}
</script>

<template>
  <section v-if="data" class="panel" aria-labelledby="road-devices-title">
    <div id="road-devices-title" class="panel-header">
      Roadboard devices
      <span class="muted count">{{ data.devices.length }} of {{ data.maxDevices }}</span>
    </div>
    <div class="panel-body form">
      <p class="text">
        PNMT on your phone, or here: the numbers, the status line and the plan, at
        <a :href="roadUrl" target="_blank" rel="noopener">/pnmt-road/</a>.
      </p>
      <Message v-if="!data.available" severity="warn" :closable="false" data-test="road-unavailable">
        {{ data.reason }}
        <template v-if="canManage">
          <RouterLink :to="{ name: 'roadboard', params: { tab: 'settings' } }">Admin → Roadboard → Settings</RouterLink>
        </template>
      </Message>
      <ul class="road-own">
        <li v-for="d in data.devices" :key="d.id">
          <template v-if="renaming === d.id">
            <InputText v-model="name" maxlength="40" size="small" />
            <Button label="Save" size="small" @click="rename(d.id)" />
            <Button label="Cancel" size="small" text @click="renaming = null" />
          </template>
          <template v-else>
            <div>
              <b>{{ d.name }}</b>
              <div class="small muted">
                Connected {{ formatAbsolute(d.connectedAt) }} · seen
                <RelativeTime v-if="d.lastSeenAt" :value="d.lastSeenAt" /><span v-else>never</span>
                <template v-if="d.lastSeenAddress"> from {{ d.lastSeenAddress }}</template> · lock
                {{ d.lock === 'Off' ? 'off' : 'on' }}
              </div>
            </div>
            <span>
              <Button label="Rename" text size="small" @click="((renaming = d.id), (name = d.name))" />
              <Button label="Remove" text severity="danger" size="small" @click="remove(d.id, d.name)" />
            </span>
          </template>
        </li>
      </ul>

      <div v-if="link" class="road-link">
        <QrCode :text="link.url" :size="180" label="The link as a QR code" />
        <div>
          <p>
            Open this on the phone, or scan the code with its camera. It works <b>once</b>, until
            {{ formatAbsolute(link.validUntil) }}.
          </p>
          <CopyField :value="link.url" label="The link" />
          <p class="small muted">It is shown only now. Opening it connects nothing: the phone asks first.</p>
          <p>
            <a :href="link.url" target="_blank" rel="noopener" data-test="road-open-here">Open it in this browser</a>
            <span class="small muted"> to use the roadboard on this computer (it counts as one of your devices).</span>
          </p>
          <Button label="Withdraw" text severity="secondary" size="small" @click="withdraw" />
        </div>
      </div>
      <template v-else-if="data.available">
        <Message v-if="data.openLink" severity="info" :closable="false">
          A link is open until {{ formatAbsolute(data.openLink.expiresAt) }}.
          <Button label="Withdraw" text size="small" @click="withdraw" />
        </Message>
        <div v-if="stepUp" class="field" style="max-width: 22rem">
          <label :for="stepUpWith === 'code' ? 'road-code' : 'road-password'">{{
            stepUpWith === 'code' ? 'A code from your authenticator app' : 'Your password'
          }}</label>
          <InputText
            v-if="stepUpWith === 'code'"
            id="road-code"
            v-model="code"
            inputmode="numeric"
            autocomplete="one-time-code"
          />
          <Password
            v-else
            v-model="password"
            input-id="road-password"
            :feedback="false"
            toggle-mask
            autocomplete="current-password"
          />
        </div>
        <Button
          label="Connect a device"
          icon="pi pi-mobile"
          :loading="making"
          :disabled="data.devices.length >= data.maxDevices"
          @click="make"
        />
        <p v-if="data.devices.length >= data.maxDevices" class="small muted">Remove a device to connect another.</p>
      </template>
      <small v-if="error" class="field-error">{{ error }}</small>
    </div>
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

.road-own {
  list-style: none;
  padding: 0;
  margin: 0 0 1rem;
}
.road-own li {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 0.6rem;
  padding: 0.4rem 0;
  border-bottom: 1px solid var(--p-content-border-color);
}
.road-link {
  display: flex;
  gap: 1rem;
  align-items: flex-start;
  flex-wrap: wrap;
}
</style>
