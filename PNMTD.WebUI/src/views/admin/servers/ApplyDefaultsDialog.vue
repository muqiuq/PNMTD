<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Dialog from 'primevue/dialog'
import Message from 'primevue/message'
import MultiSelect from 'primevue/multiselect'
import SelectButton from 'primevue/selectbutton'
import { computed, ref, watch } from 'vue'
import { api, keys, type S } from '@/api/resources'
import { useActions } from '@/composables/useActions'
import LocationPicker from '@/views/locations/LocationPicker.vue'
import {
  applyRequest,
  panelOptions,
  previewSummary,
  sameRequest,
  scopeOptions,
  type ApplyDraft,
} from './defaultsFormat'

/**
 * *Apply to existing servers…* (docs/fix-run1-plan.md §5.7): which panels (conditions, logins, OS updates), which servers (every
 * server of the platform, a location's, or chosen ones), a preview of each server that changes and how, then one step that applies
 * exactly that. A change of the choices after the preview needs a new one. Audited as ServerDefaultsApplied.
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ platform: S['AgentPlatform'] }>()
const queryClient = useQueryClient()

const draft = ref<ApplyDraft>({ panels: ['Conditions', 'Logins'], scope: 'All', locationId: null, sensorIds: [] })
const preview = ref<S['AgentDefaultsPreview'] | null>(null)
const previewed = ref<S['AgentDefaultsApplyRequest'] | null>(null)
watch(
  visible,
  (open) => {
    if (!open) return
    draft.value = { panels: ['Conditions', 'Logins'], scope: 'All', locationId: null, sensorIds: [] }
    preview.value = null
    previewed.value = null
  },
  { immediate: true },
)

const servers = useQuery({
  queryKey: computed(() => [...keys.agents, 'defaults-servers', props.platform]),
  queryFn: () => api.agents.servers({ platform: props.platform, pageSize: 500, sort: 'host' }),
  enabled: computed(() => visible.value && draft.value.scope === 'Selection'),
})
const serverOptions = computed(() =>
  (servers.data.value?.items ?? []).map((s) => ({ value: s.sensorId, label: `${s.host.name} / ${s.name}` })),
)

const request = computed(() => applyRequest(props.platform, draft.value))
const problem = computed(() => (typeof request.value === 'string' ? request.value : null))
const current = computed(() => preview.value !== null && sameRequest(previewed.value, request.value))

const { run, busy } = useActions()
async function showPreview() {
  const r = request.value
  if (typeof r === 'string') return
  const result = await run(() => api.agents.previewDefaults(props.platform, r))
  if (result) {
    preview.value = result
    previewed.value = r
  }
}
async function apply() {
  const r = previewed.value
  if (!r || !current.value) return
  const result = await run(() => api.agents.applyDefaults(props.platform, { ...r, confirmed: true }), {
    success: 'Applied',
    invalidate: [keys.agents, keys.sensors],
  })
  if (result) {
    await queryClient.invalidateQueries({ queryKey: [...keys.agentDefaults] })
    visible.value = false
  }
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    :header="`Apply the ${platform} defaults to existing servers`"
    modal
    :style="{ width: '48rem' }"
    :breakpoints="{ '960px': '96vw' }"
  >
    <div class="form">
      <fieldset class="group">
        <legend>What</legend>
        <label v-for="p in panelOptions(platform)" :key="p.value" class="check"
          ><Checkbox v-model="draft.panels" :value="p.value" /> {{ p.label }}</label
        >
      </fieldset>
      <div class="field">
        <span id="apply-scope" class="label">Which servers</span>
        <SelectButton
          v-model="draft.scope"
          :options="scopeOptions(platform)"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-labelledby="apply-scope"
        />
        <LocationPicker
          v-if="draft.scope === 'Location'"
          v-model="draft.locationId"
          none-label="A location…"
          aria-label="Location"
        />
        <small v-if="draft.scope === 'Location'" class="field-hint">Its sub-locations too, by their hosts.</small>
        <MultiSelect
          v-if="draft.scope === 'Selection'"
          v-model="draft.sensorIds"
          :options="serverOptions"
          option-label="label"
          option-value="value"
          filter
          display="chip"
          :loading="servers.isFetching.value"
          placeholder="Servers"
          aria-label="Servers"
        />
      </div>
      <Message v-if="problem" severity="secondary" :closable="false" size="small">{{ problem }}</Message>
      <template v-if="preview">
        <Message :severity="current ? 'info' : 'warn'" :closable="false" size="small">
          {{ current ? previewSummary(preview) : 'The choices changed since the preview: preview again.' }}
        </Message>
        <ul v-if="current && preview.changes.length" class="changes" aria-label="What changes">
          <li v-for="c in preview.changes" :key="c.sensorId">
            <RouterLink :to="{ name: 'sensor', params: { id: c.sensorId, tab: 'settings' } }"
              >{{ c.host.name }} / {{ c.name }}</RouterLink
            >
            <ul>
              <li v-for="line in c.changes" :key="line" class="small">{{ line }}</li>
            </ul>
          </li>
        </ul>
        <small v-if="current && preview.changes.length" class="field-hint"
          >Applying replaces these servers' own settings in these panels. A condition switched off ends its open
          alarms.</small
        >
      </template>
    </div>
    <template #footer>
      <Button label="Cancel" severity="secondary" text @click="visible = false" />
      <Button
        label="Preview"
        icon="pi pi-eye"
        severity="secondary"
        :disabled="!!problem"
        :loading="busy && !current"
        @click="showPreview"
      />
      <Button
        :label="current && preview ? `Apply to ${preview.changes.length} servers` : 'Apply'"
        icon="pi pi-check"
        :disabled="!current || !preview?.changes.length"
        :loading="busy && current"
        @click="apply"
      />
    </template>
  </Dialog>
</template>

<style scoped>
.group {
  border: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2) var(--pnmt-space-4);
}

.group legend {
  font-weight: 500;
  margin-bottom: var(--pnmt-space-1);
  padding: 0;
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.label {
  font-weight: 500;
}

.changes {
  margin: 0;
  padding-left: var(--pnmt-space-4);
  max-height: 40vh;
  overflow: auto;
}

.changes ul {
  margin: var(--pnmt-space-1) 0 var(--pnmt-space-2);
  padding-left: var(--pnmt-space-4);
}

.small {
  font-size: 0.857rem;
}
</style>
