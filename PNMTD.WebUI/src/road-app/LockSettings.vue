<script setup lang="ts">
import { computed, ref } from 'vue'
import type { PasskeyCreationOptions, RoadLockInfo, RoadLockKind } from '@/roadboard/types'
import { api, RoadError } from './net'
import { biometricsSupported, commonPins, createBiometric, localLock, mergeLock, rememberPin } from './lock'
import { go, poll, road, saving } from './state'

/**
 * The app lock's settings (docs/roadboard-plan.md §5.7): a 4-digit PIN, or a PIN and the phone's fingerprint or face; when it locks; and
 * switching it off with the current PIN, unless the admin requires a lock.
 */
const current = computed(() => localLock())
const kind = ref<RoadLockKind>(current.value?.kind && current.value.kind !== 'Off' ? current.value.kind : 'Pin')
const pin = ref('')
const again = ref('')
const currentPin = ref('')
const lockAfter = ref(current.value?.lockAfterMinutes ?? 5)
const error = ref<string | null>(null)
const done = ref<string | null>(null)
const busy = ref(false)
const isOn = computed(() => !!current.value && current.value.kind !== 'Off')
const canBiometrics = computed(() => biometricsSupported() && current.value?.biometricsAvailable !== false)
const choices = [
  { value: 0, label: 'At once' },
  { value: 1, label: 'After 1 minute' },
  { value: 5, label: 'After 5 minutes' },
  { value: 15, label: 'After 15 minutes' },
  { value: 60, label: 'After 1 hour' },
]

function digits(value: string) {
  return /^\d{4}$/.test(value)
}

async function save() {
  error.value = null
  done.value = null
  const changingPin = pin.value.length > 0 || !isOn.value
  if (changingPin) {
    if (!digits(pin.value)) return void (error.value = 'The PIN is exactly 4 digits.')
    if (commonPins.has(pin.value)) return void (error.value = 'This PIN is too common. Choose another.')
    if (pin.value !== again.value) return void (error.value = 'The two PINs differ.')
  }
  if (isOn.value && !digits(currentPin.value)) return void (error.value = 'Enter the current PIN.')
  busy.value = true
  try {
    let credential: Record<string, unknown> | null = null
    if (
      kind.value === 'PinAndBiometrics' &&
      (current.value?.kind !== 'PinAndBiometrics' || !current.value.credentialId)
    ) {
      const options = await saving(() => api.post<PasskeyCreationOptions>('/lock/biometrics/options'))
      credential = await createBiometric(options)
    }
    const info = await saving(() =>
      api.put<RoadLockInfo>('/lock', {
        kind: kind.value,
        pin: changingPin ? pin.value : null,
        currentPin: isOn.value ? currentPin.value : null,
        lockAfterMinutes: lockAfter.value,
        credential,
      }),
    )
    mergeLock(info)
    if (changingPin) await rememberPin(pin.value)
    pin.value = again.value = currentPin.value = ''
    done.value = 'Saved.'
    road.lockRequired = false
    void poll()
  } catch (e) {
    error.value =
      e instanceof RoadError
        ? e.kind === 'offline'
          ? 'Changing the lock needs a connection.'
          : (e.field('pin') ?? e.field('currentPin') ?? e.field('credential') ?? e.message)
        : 'Not confirmed with the fingerprint or face.'
  } finally {
    busy.value = false
  }
}

async function off() {
  error.value = null
  if (!digits(currentPin.value)) return void (error.value = 'Enter the current PIN.')
  try {
    mergeLock(await saving(() => api.post<RoadLockInfo>('/lock/off', { currentPin: currentPin.value })))
    currentPin.value = ''
    done.value = 'The lock is off.'
  } catch (e) {
    error.value =
      e instanceof RoadError
        ? e.kind === 'offline'
          ? 'Needs a connection.'
          : (e.field('currentPin') ?? e.message)
        : String(e)
  }
}
</script>

<template>
  <section class="road-card road-narrow">
    <h2>App lock</h2>
    <p v-if="road.lockRequired" class="road-message">The roadboard requires a lock: set a PIN for this device first.</p>
    <p class="road-muted">
      A PIN, or the PIN and this phone’s fingerprint or face, in front of the app. Ten wrong PINs disconnect the device
      and delete its data.
    </p>
    <div class="road-seg" role="group" aria-label="Lock">
      <button :aria-pressed="kind === 'Pin'" @click="kind = 'Pin'">PIN</button>
      <button v-if="canBiometrics" :aria-pressed="kind === 'PinAndBiometrics'" @click="kind = 'PinAndBiometrics'">
        PIN + fingerprint / face
      </button>
    </div>
    <label class="road-section" style="display: block; margin-top: 0.8rem">
      <span class="road-muted">{{ isOn ? 'New PIN (empty: keep it)' : 'PIN, 4 digits' }}</span>
      <input
        v-model="pin"
        class="road-input"
        type="password"
        inputmode="numeric"
        maxlength="4"
        autocomplete="new-password"
      />
    </label>
    <label class="road-section" style="display: block">
      <span class="road-muted">The PIN again</span>
      <input
        v-model="again"
        class="road-input"
        type="password"
        inputmode="numeric"
        maxlength="4"
        autocomplete="new-password"
      />
    </label>
    <label class="road-section" style="display: block">
      <span class="road-muted">Lock</span>
      <select v-model.number="lockAfter" class="road-input">
        <option v-for="c in choices" :key="c.value" :value="c.value">{{ c.label }} in the background</option>
      </select>
    </label>
    <label v-if="isOn" class="road-section" style="display: block">
      <span class="road-muted">Current PIN</span>
      <input
        v-model="currentPin"
        class="road-input"
        type="password"
        inputmode="numeric"
        maxlength="4"
        autocomplete="current-password"
      />
    </label>
    <div class="road-row">
      <button class="road-button primary" :disabled="busy" @click="save">
        {{ isOn ? 'Save' : 'Lock this device' }}
      </button>
      <button v-if="isOn && !current?.required" class="road-button danger" :disabled="busy" @click="off">
        Switch the lock off
      </button>
      <button v-if="!road.lockRequired" class="road-button" @click="go('info')">Back</button>
    </div>
    <p v-if="error" class="road-error" role="alert">{{ error }}</p>
    <p v-if="done" class="road-ok-text">{{ done }}</p>
  </section>
</template>
