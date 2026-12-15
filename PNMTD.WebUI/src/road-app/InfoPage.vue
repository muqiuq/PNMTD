<script setup lang="ts">
import { computed, ref } from 'vue'
import { ago, time } from '@/roadboard/format'
import { api, RoadError } from './net'
import { disconnect, go, poll, road, saving } from './state'
import { appVersion, applyUpdate, checkForUpdate, checking, lastCheck, updateReady } from './updates'
import { canInstall, install, isIos, standalone } from './install'
import { localLock } from './lock'
import DesignPicker from './DesignPicker.vue'

// Info & settings (docs/roadboard-plan.md §11.2): everything general in one place, working without a connection from what is stored.
const view = computed(() => road.view)
const zone = computed(() => view.value?.timeZone ?? 'UTC')
const lock = computed(() => localLock())
const renaming = ref(false)
const name = ref('')
const error = ref<string | null>(null)
const confirm = ref(false)
const host = location.host

const lockOn = computed(() => !!lock.value && lock.value.kind !== 'Off')

/** Lock now (§11.2): at once on the phone; PNMT ends the unlock too when it answers, and without a connection the app is locked anyway. */
async function lockNow() {
  road.locked = true
  go('status', true)
  try {
    await api.post('/lock/now')
  } catch {
    // Offline: the app is locked; PNMT's unlock ends by itself after its window.
  }
}

const lockText = computed(() =>
  !lock.value || lock.value.kind === 'Off' ? 'Off' : lock.value.kind === 'Pin' ? 'PIN' : 'PIN and biometrics',
)
const updateText = computed(() => {
  if (checking.value) return 'Checking…'
  if (updateReady.value || lastCheck.value === 'ready') return 'An update is ready'
  if (lastCheck.value === 'offline') return 'Can’t check without a connection'
  if (lastCheck.value === 'up-to-date') return 'Up to date'
  return appVersion === 'dev' ? 'Development: no updates' : ''
})

async function rename() {
  if (!view.value) return
  error.value = null
  try {
    await saving(() => api.put(`/devices/${view.value!.device.id}`, { name: name.value }))
    renaming.value = false
    void poll()
  } catch (e) {
    error.value =
      e instanceof RoadError
        ? e.kind === 'offline'
          ? 'Needs a connection.'
          : (e.field('name') ?? e.message)
        : String(e)
  }
}
</script>

<template>
  <div class="road-columns">
    <section class="road-section road-card">
      <h2>Version</h2>
      <div class="road-line">
        <span>Roadboard</span><b>{{ appVersion }}</b>
      </div>
      <div class="road-line">
        <span>PNMT</span><b>{{ view?.appVersion ?? '–' }}</b>
      </div>
      <p v-if="updateText" class="road-muted">{{ updateText }}</p>
      <div class="road-row">
        <button v-if="updateReady" class="road-button primary" @click="applyUpdate">Update now</button>
        <button v-else class="road-button" :disabled="checking" @click="checkForUpdate">Check for updates</button>
      </div>
      <p class="road-muted">New versions install themselves, at a calm moment.</p>
    </section>

    <section class="road-section road-card">
      <h2>Connection</h2>
      <div class="road-line">
        <span :class="road.online ? 'road-ok-text' : 'road-error'">{{
          road.online ? '● Connected' : '⚠ No connection'
        }}</span>
        <span class="road-muted">{{ host }}</span>
      </div>
      <div class="road-line">
        <span>Last data</span><span>{{ road.viewAt ? time(road.viewAt, zone, true) : '–' }}</span>
      </div>
      <div class="road-line">
        <span>Time zone</span><span>{{ zone }}</span>
      </div>
    </section>

    <section class="road-section road-card">
      <h2>This device</h2>
      <div v-if="!renaming" class="road-line">
        <span>{{ view?.device.name ?? '–' }}</span>
        <button
          class="road-button small"
          :disabled="!road.online"
          @click="((renaming = true), (name = view?.device.name ?? ''))"
        >
          Rename
        </button>
      </div>
      <div v-else>
        <input v-model="name" class="road-input" maxlength="40" />
        <div class="road-row">
          <button class="road-button primary small" @click="rename">Save</button>
          <button class="road-button small" @click="renaming = false">Cancel</button>
        </div>
      </div>
      <div class="road-line">
        <span>Person</span><span>{{ view?.person ?? '–' }}</span>
      </div>
      <div class="road-line">
        <span>App lock</span>
        <button class="road-button small" @click="go('lock')">{{ lockText }} ›</button>
      </div>
      <div class="road-line">
        <span>
          Lock now
          <span v-if="!lockOn" class="road-muted"> · set a PIN first</span>
        </span>
        <button class="road-button small" :disabled="!lockOn" data-test="lock-now" @click="lockNow">🔒 Lock now</button>
      </div>
      <div class="road-line">
        <span>My devices</span>
        <button class="road-button small" @click="go('devices')">Show ›</button>
      </div>
      <div v-if="!standalone() && (canInstall || isIos())" class="road-line">
        <span>Install the app</span>
        <button v-if="canInstall" class="road-button small" @click="install">Install</button>
        <span v-else class="road-muted">Share → Add to Home Screen</span>
      </div>
      <p v-if="error" class="road-error">{{ error }}</p>
    </section>

    <section class="road-section road-card road-wide">
      <h2>Design</h2>
      <p class="road-muted">
        The look of the roadboard in this browser: the designs of PNMT's admin UI. Kept here only.
      </p>
      <DesignPicker />
    </section>

    <section class="road-section road-card">
      <h2>About</h2>
      <div class="road-line">
        <span>What this app keeps on the phone</span>
        <button class="road-button small" @click="go('stored')">Read ›</button>
      </div>
      <p class="road-muted">Data from {{ road.viewAt ? ago(road.viewAt) : 'never' }}.</p>
      <div class="road-line">
        <span>Source code</span>
        <a href="https://github.com/muqiuq/PNMTD" target="_blank" rel="noopener" data-test="github"
          >github.com/muqiuq/PNMTD ↗</a
        >
      </div>
      <div class="road-row">
        <button v-if="!confirm" class="road-button danger" @click="confirm = true">Disconnect this device</button>
        <template v-else>
          <p>This device logs out and deletes all its data now.</p>
          <button class="road-button danger" @click="disconnect">Disconnect</button>
          <button class="road-button" @click="confirm = false">Cancel</button>
        </template>
      </div>
    </section>
  </div>
</template>
