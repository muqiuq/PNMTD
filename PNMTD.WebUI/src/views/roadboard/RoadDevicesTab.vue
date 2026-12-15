<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Column from 'primevue/column'
import DataTable from 'primevue/datatable'
import InputText from 'primevue/inputtext'
import { computed, ref } from 'vue'
import { roadApi, roadKeys, type RoadDeviceAdminItem } from '@/api/roadboard'
import ErrorState from '@/components/ErrorState.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import { useNotify } from '@/composables/useNotify'

/**
 * Everyone's devices (docs/roadboard-plan.md §12.1): removing one ends it at once, and the app on it logs out and deletes its data at its next
 * contact (§5.5).
 */
const notify = useNotify()
const { ask } = useActions()
const queryClient = useQueryClient()
const devices = useQuery({ queryKey: roadKeys.devices(), queryFn: roadApi.devices, refetchInterval: 60_000 })
const filter = ref('')
const rows = computed(() => {
  const q = filter.value.trim().toLowerCase()
  return (devices.data.value ?? []).filter(
    (d) => !q || d.person.toLowerCase().includes(q) || d.name.toLowerCase().includes(q),
  )
})
const people = computed(() => new Set(rows.value.map((d) => d.userId)).size)

async function remove(d: RoadDeviceAdminItem) {
  if (
    !(await ask(
      `Remove ${d.name} of ${d.person}?`,
      'It stops at once; the app on it logs out and deletes its data the next time it reaches PNMT.',
    ))
  )
    return
  try {
    await roadApi.removeDevice(d.id)
    await queryClient.invalidateQueries({ queryKey: roadKeys.devices() })
    notify.success(`${d.name} removed`)
  } catch (e) {
    notify.error(e, 'Not removed')
  }
}

async function removeAll(d: RoadDeviceAdminItem) {
  const own = (devices.data.value ?? []).filter((x) => x.userId === d.userId)
  if (
    !(await ask(
      `Remove all ${own.length} devices of ${d.person}?`,
      'Each stops at once and deletes its data at its next contact.',
    ))
  )
    return
  try {
    for (const x of own) await roadApi.removeDevice(x.id)
    await queryClient.invalidateQueries({ queryKey: roadKeys.devices() })
    notify.success(`${d.person}'s devices removed`)
  } catch (e) {
    notify.error(e, 'Not all removed')
  }
}
</script>

<template>
  <ErrorState v-if="devices.isError.value" :error="devices.error.value" what="the devices" @retry="devices.refetch()" />
  <section v-else class="panel panel-body">
    <div class="road-dev-head">
      <h3>{{ rows.length }} devices of {{ people }} {{ people === 1 ? 'person' : 'people' }}</h3>
      <InputText v-model="filter" placeholder="Filter by person or device" />
    </div>
    <DataTable :value="rows" data-key="id" size="small">
      <Column field="person" header="Person" sortable />
      <Column field="name" header="Device" sortable />
      <Column header="Connected">
        <template #body="{ data }"><RelativeTime :value="data.connectedAt" /></template>
      </Column>
      <Column header="Last seen">
        <template #body="{ data }">
          <RelativeTime v-if="data.lastSeenAt" :value="data.lastSeenAt" />
          <span v-else class="muted">never</span>
          <div class="small muted">{{ data.lastSeenAddress }}</div>
        </template>
      </Column>
      <Column header="By">
        <template #body="{ data }">{{ data.connectedBy ?? 'a link' }}</template>
      </Column>
      <Column header="Lock">
        <template #body="{ data }">{{
          data.lock === 'Off' ? 'off' : data.lock === 'Pin' ? 'PIN' : 'PIN + biometrics'
        }}</template>
      </Column>
      <Column header="">
        <template #body="{ data }">
          <Button label="Remove" text severity="danger" size="small" @click="remove(data)" />
          <Button label="All of the person's" text size="small" @click="removeAll(data)" />
        </template>
      </Column>
      <template #empty>No devices connected.</template>
    </DataTable>
  </section>
</template>

<style scoped>
.road-dev-head {
  display: flex;
  justify-content: space-between;
  align-items: center;
  gap: 1rem;
  flex-wrap: wrap;
}
</style>
