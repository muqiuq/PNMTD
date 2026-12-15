<script setup lang="ts">
import LogoMark from '@/components/LogoMark.vue'
import { ref } from 'vue'
import { codeIn, road } from './state'

// Not connected (docs/roadboard-plan.md §11.5): nothing about PNMT but its name; a pasted link opens the link page, nothing is sent yet.
const text = ref('')
const error = ref<string | null>(null)

function paste() {
  const code = codeIn(text.value)
  if (!code) {
    error.value = 'That isn’t a roadboard link.'
    return
  }
  history.replaceState(null, '', `/pnmt-road/${code}`)
  road.code = code
  road.phase = 'connect'
}
</script>

<template>
  <div class="road-center">
    <span class="road-brand road-brand-big"><LogoMark :size="40" /><span class="road-wordmark">PNMT</span></span>
    <h1>Roadboard</h1>
    <p>This device isn’t connected to PNMT’s roadboard.</p>
    <p class="road-muted">
      Make a link under <b>Your account → Security → Roadboard devices</b> in PNMT, and open it here. Or paste it:
    </p>
    <input
      v-model="text"
      class="road-input"
      placeholder="https://…/pnmt-road/pnmr_…"
      autocomplete="off"
      @keydown.enter="paste"
    />
    <div class="road-row">
      <button class="road-button primary" @click="paste">Paste a link</button>
    </div>
    <p v-if="error" class="road-error" role="alert">{{ error }}</p>
    <p class="road-muted road-source">
      PNMT is open source:
      <a href="https://github.com/muqiuq/PNMTD" target="_blank" rel="noopener">github.com/muqiuq/PNMTD</a>
    </p>
  </div>
</template>
