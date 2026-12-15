<script setup lang="ts">
import LogoMark from '@/components/LogoMark.vue'
import { computed, onMounted, ref, watch } from 'vue'
import { biometricsSupported, localLock } from './lock'
import { disconnect, road, unlockWithBiometrics, unlockWithPin } from './state'

// The lock screen (docs/roadboard-plan.md §5.7, §11.4): nothing of the data behind it; biometrics once per showing; the PIN pad always.
const pin = ref('')
const busy = ref(false)
const confirmDisconnect = ref(false)
const lock = computed(() => localLock())
const biometrics = computed(
  () => lock.value?.kind === 'PinAndBiometrics' && !!lock.value.credentialId && biometricsSupported(),
)

watch(pin, (value) => {
  road.typingPin = value.length > 0
  if (value.length === 4) void submit()
})

async function submit() {
  busy.value = true
  const value = pin.value
  pin.value = ''
  await unlockWithPin(value)
  busy.value = false
}

function press(digit: string) {
  if (!busy.value && pin.value.length < 4) pin.value += digit
}

function onKey(e: KeyboardEvent) {
  if (/^\d$/.test(e.key)) press(e.key)
  else if (e.key === 'Backspace') pin.value = pin.value.slice(0, -1)
}

onMounted(() => {
  if (biometrics.value) void unlockWithBiometrics()
})
</script>

<template>
  <div class="road-lock" tabindex="0" @keydown="onKey">
    <span class="road-brand road-brand-big"><LogoMark :size="40" /><span class="road-wordmark">PNMT</span></span>
    <h1 style="margin: 0.5rem 0 0">Roadboard locked</h1>
    <div class="road-dots" :aria-label="`${pin.length} of 4 digits`">
      <span v-for="i in 4" :key="i" :class="{ on: pin.length >= i }" />
    </div>
    <p v-if="road.unlockError" class="road-error" role="alert">{{ road.unlockError }}</p>
    <div class="road-pad">
      <button v-for="d in ['1', '2', '3', '4', '5', '6', '7', '8', '9']" :key="d" :aria-label="d" @click="press(d)">
        {{ d }}
      </button>
      <button v-if="biometrics" class="plain" @click="unlockWithBiometrics">Fingerprint / face</button>
      <span v-else />
      <button aria-label="0" @click="press('0')">0</button>
      <button class="plain" aria-label="Delete a digit" @click="pin = pin.slice(0, -1)">⌫</button>
    </div>
    <div style="margin-top: 1.5rem; text-align: center">
      <button v-if="!confirmDisconnect" class="road-button small" @click="confirmDisconnect = true">
        Forgot the PIN? Disconnect…
      </button>
      <template v-else>
        <p class="road-muted">This device logs out and deletes all its data. Connect it again with a new link.</p>
        <button class="road-button danger" @click="disconnect">Disconnect this device</button>
      </template>
    </div>
  </div>
</template>
