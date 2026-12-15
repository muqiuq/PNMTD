<script setup lang="ts">
import { onMounted, ref } from 'vue'
import type { RoadDeviceItem, RoadLinkCreated } from '@/roadboard/types'
import { ago, dayTime } from '@/roadboard/format'
import { api, RoadError } from './net'
import { road, saving } from './state'
import { read, write } from './storage'

// My devices (docs/roadboard-plan.md §11.3): the person's devices; others removed here log out and delete their data at their next contact.
const devices = ref<RoadDeviceItem[]>(read<RoadDeviceItem[]>('devices')?.data ?? [])
const error = ref<string | null>(null)
const link = ref<RoadLinkCreated | null>(null)
const zone = road.view?.timeZone ?? 'UTC'

async function load() {
  try {
    devices.value = await api.get<RoadDeviceItem[]>('/devices')
    write('devices', devices.value)
  } catch (e) {
    error.value =
      e instanceof RoadError && e.kind === 'offline'
        ? 'No connection: the list as of the last time.'
        : String((e as Error).message)
  }
}

async function remove(d: RoadDeviceItem) {
  if (!confirm(`Remove ${d.name}? It logs out and deletes its data the next time it reaches PNMT.`)) return
  try {
    await saving(() => api.del(`/devices/${d.id}`))
    await load()
  } catch (e) {
    error.value = e instanceof RoadError && e.kind === 'offline' ? 'Needs a connection.' : (e as Error).message
  }
}

async function connectAnother() {
  try {
    link.value = await saving(() => api.post<RoadLinkCreated>('/devices/link'))
  } catch (e) {
    error.value = e instanceof RoadError && e.kind === 'offline' ? 'Needs a connection.' : (e as Error).message
  }
}

onMounted(load)
</script>

<template>
  <section class="road-card road-narrow">
    <h2>My devices</h2>
    <ul class="road-list">
      <li v-for="d in devices" :key="d.id" class="road-line">
        <div>
          <b>{{ d.name }}</b> <span v-if="d.thisDevice" class="road-muted">· this device</span>
          <div class="road-muted">
            Connected {{ dayTime(d.connectedAt, zone) }} · seen {{ ago(d.lastSeenAt)
            }}<template v-if="d.lastSeenAddress"> from {{ d.lastSeenAddress }}</template> · lock
            {{ d.lock === 'Off' ? 'off' : 'on' }}
          </div>
        </div>
        <button v-if="!d.thisDevice" class="road-button small danger" @click="remove(d)">Remove</button>
      </li>
    </ul>
    <div v-if="road.view?.devicesConnectDevices" class="road-row">
      <button class="road-button" @click="connectAnother">Connect another device</button>
    </div>
    <div v-if="link" class="road-message">
      <p>Open this link on the other device. It works once, until {{ dayTime(link.validUntil, zone) }}:</p>
      <input class="road-input" readonly :value="link.url" @focus="($event.target as HTMLInputElement).select()" />
    </div>
    <p v-if="error" class="road-error">{{ error }}</p>
  </section>
</template>
