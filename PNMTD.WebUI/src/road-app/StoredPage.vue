<script setup lang="ts">
import { computed } from 'vue'
import { road } from './state'

// What this app keeps on the phone (docs/roadboard-plan.md §11.2), in plain words.
const days = computed(() => road.view?.offlineDays ?? 30)
</script>

<template>
  <section class="road-card road-narrow">
    <h2>What this app keeps on the phone</h2>
    <ul>
      <li>
        The last numbers it showed, and the plan of a few weeks, so that it opens at once and works without a
        connection.
      </li>
      <li>
        The app lock’s settings: a check value of the PIN (not the PIN), and the fingerprint or face credential’s id.
      </li>
      <li>Which page you looked at last.</li>
    </ul>
    <p>The key that connects this device is a cookie the app itself can’t read.</p>
    <p>
      <b>It is all deleted</b> when the device is disconnected or removed (from another device or in PNMT), after ten
      wrong PINs, and data older than {{ days }} days when the app opens.
    </p>
  </section>
</template>
