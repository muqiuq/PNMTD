<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Select from 'primevue/select'
import Textarea from 'primevue/textarea'
import { computed, ref } from 'vue'
import { roadApi, roadKeys } from '@/api/roadboard'
import ErrorState from '@/components/ErrorState.vue'
import { useNotify } from '@/composables/useNotify'
import { formatAbsolute } from '@/format'
import RoadStatusLine from '@/roadboard/RoadStatusLine.vue'

/**
 * The status line (docs/roadboard-plan.md §8.2): one line for everyone on the road, shown on their phones only while it is set. A person's
 * line replaces any, Cookie's included; Cookie never replaces a person's.
 */
const notify = useNotify()
const queryClient = useQueryClient()
const status = useQuery({ queryKey: roadKeys.status(), queryFn: roadApi.status, refetchInterval: 30_000 })
const text = ref('')
const kind = ref<'Alert' | 'Warning' | 'Maintenance' | 'Information' | 'Success'>('Information')
const ends = ref<'none' | '1h' | '4h' | 'day'>('4h')
const busy = ref(false)
const zone = Intl.DateTimeFormat().resolvedOptions().timeZone
const kinds = [
  { value: 'Alert', label: 'Alert' },
  { value: 'Warning', label: 'Warning' },
  { value: 'Maintenance', label: 'Maintenance' },
  { value: 'Information', label: 'Information' },
  { value: 'Success', label: 'All clear' },
]
const endings = [
  { value: 'none', label: 'Until cleared' },
  { value: '1h', label: 'For 1 hour' },
  { value: '4h', label: 'For 4 hours' },
  { value: 'day', label: 'Until the end of the day' },
]
const current = computed(() => status.data.value?.current)

function until(): string | null {
  const now = new Date()
  if (ends.value === '1h') return new Date(now.getTime() + 3_600_000).toISOString()
  if (ends.value === '4h') return new Date(now.getTime() + 4 * 3_600_000).toISOString()
  if (ends.value === 'day') {
    const end = new Date(now)
    end.setHours(23, 59, 0, 0)
    return end.toISOString()
  }
  return null
}

async function set() {
  busy.value = true
  try {
    await roadApi.setStatus({ text: text.value, kind: kind.value, until: until() })
    text.value = ''
    await queryClient.invalidateQueries({ queryKey: roadKeys.status() })
    notify.success('Status line set')
  } catch (e) {
    notify.error(e, 'Not set')
  } finally {
    busy.value = false
  }
}

async function clear() {
  try {
    await roadApi.clearStatus()
    await queryClient.invalidateQueries({ queryKey: roadKeys.status() })
    notify.success('Status line cleared')
  } catch (e) {
    notify.error(e, 'Not cleared')
  }
}
</script>

<template>
  <ErrorState
    v-if="status.isError.value"
    :error="status.error.value"
    what="the status line"
    @retry="status.refetch()"
  />
  <template v-else>
    <section class="panel panel-body" aria-label="Now">
      <h3>Now</h3>
      <div v-if="current?.text" class="road" style="max-width: 420px; background: transparent">
        <RoadStatusLine :status="current" :time-zone="zone" />
      </div>
      <p v-else class="muted">Empty: phones show no status line.</p>
      <Button v-if="current?.text" label="Clear" icon="pi pi-times" severity="secondary" size="small" @click="clear" />
    </section>
    <section class="panel panel-body" aria-label="Set">
      <h3>Set the status line</h3>
      <p class="small muted">
        For what colleagues on the road should know now. It is read on phones anywhere: no names, customers or secrets.
      </p>
      <div class="form">
        <div class="field">
          <label for="road-line">Text</label>
          <Textarea id="road-line" v-model="text" rows="2" maxlength="300" auto-resize />
          <small class="field-hint">{{ text.length }} / 300</small>
        </div>
        <div class="form-grid">
          <div class="field">
            <label>Kind</label>
            <Select v-model="kind" :options="kinds" option-label="label" option-value="value" />
          </div>
          <div class="field">
            <label>Ends</label>
            <Select v-model="ends" :options="endings" option-label="label" option-value="value" />
          </div>
        </div>
        <Button label="Set" icon="pi pi-send" :loading="busy" :disabled="!text.trim()" @click="set" />
      </div>
    </section>
    <section class="panel panel-body" aria-label="History">
      <h3>The last changes</h3>
      <ul class="small">
        <li v-for="h in status.data.value?.history ?? []" :key="h.at + h.summary">
          {{ formatAbsolute(h.at) }} · {{ h.by }}: {{ h.summary }}
        </li>
        <li v-if="(status.data.value?.history ?? []).length === 0" class="muted">None yet.</li>
      </ul>
    </section>
  </template>
</template>
