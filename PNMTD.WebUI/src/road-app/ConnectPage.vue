<script setup lang="ts">
import LogoMark from '@/components/LogoMark.vue'
import { onMounted, ref } from 'vue'
import type { RoadConnected, RoadLinkPreview } from '@/roadboard/types'
import { dayTime } from '@/roadboard/format'
import { api, RoadError } from './net'
import { connected, road } from './state'
import { isIos, standalone } from './install'

/**
 * The link's page (docs/roadboard-plan.md §5.3): reading the link changes nothing, so scanners and previews may open it as often as they
 * like. Only the tap on "Connect this device" sends the POST that connects, from this click handler and nowhere else.
 */
const preview = ref<RoadLinkPreview | null>(null)
const error = ref<string | null>(null)
const name = ref('')
const busy = ref(false)
const copied = ref(false)
const zone = Intl.DateTimeFormat().resolvedOptions().timeZone

onMounted(async () => {
  try {
    preview.value = await api.get<RoadLinkPreview>(`/link/${road.code}`)
  } catch (e) {
    error.value =
      e instanceof RoadError && e.kind !== 'offline' ? e.message : 'No connection to PNMT. Try again when you have one.'
  }
})

async function connect() {
  busy.value = true
  error.value = null
  try {
    await api.post<RoadConnected>('/connect', { code: road.code, name: name.value.trim() || null })
    connected()
  } catch (e) {
    error.value = e instanceof RoadError ? (e.field('name') ?? e.message) : String(e)
  } finally {
    busy.value = false
  }
}

async function copy() {
  try {
    await navigator.clipboard.writeText(location.href)
    copied.value = true
  } catch {
    copied.value = false
  }
}
</script>

<template>
  <div class="road-center">
    <span class="road-brand road-brand-big"><LogoMark :size="40" /><span class="road-wordmark">PNMT</span></span>
    <h1>Roadboard</h1>
    <template v-if="preview">
      <p>
        Connect this device to <strong>{{ preview.person }}</strong>’s roadboard?
      </p>
      <p class="road-muted">The link works once, until {{ dayTime(preview.validUntil, zone) }}.</p>
      <label class="road-section" style="display: block">
        <span class="road-muted">A name for this device (optional)</span>
        <input v-model="name" class="road-input" maxlength="40" placeholder="e.g. iPhone · Safari" autocomplete="off" />
      </label>
      <div class="road-row">
        <button class="road-button primary" :disabled="busy" @click="connect">Connect this device</button>
        <button class="road-button" @click="copy">{{ copied ? 'Copied' : 'Copy link' }}</button>
      </div>
      <p v-if="isIos() && !standalone()" class="road-message" style="margin-top: 1rem">
        To use it as an app: tap <b>Share</b> → <b>Add to Home Screen</b> first, open the app, and paste this link
        there. The link is used only when you connect.
      </p>
    </template>
    <p v-else-if="!error" class="road-muted">Reading the link…</p>
    <p v-if="error" class="road-error" role="alert">{{ error }}</p>
    <p class="road-muted road-source">
      PNMT is open source:
      <a href="https://github.com/muqiuq/PNMTD" target="_blank" rel="noopener">github.com/muqiuq/PNMTD</a>
    </p>
  </div>
</template>
