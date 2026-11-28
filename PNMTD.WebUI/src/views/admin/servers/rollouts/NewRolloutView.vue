<script setup lang="ts">
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import DatePicker from 'primevue/datepicker'
import Dialog from 'primevue/dialog'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import MultiSelect from 'primevue/multiselect'
import ProgressSpinner from 'primevue/progressspinner'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Tag from 'primevue/tag'
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { api, keys, type S } from '@/api/resources'
import PageHeader from '@/components/PageHeader.vue'
import { useActions } from '@/composables/useActions'
import { useSession } from '@/stores/session'
import RolloutOptionsForm from './RolloutOptionsForm.vue'
import {
  draftOf,
  forKind,
  kindLabel,
  minutesText,
  presetToTake,
  type RolloutKind,
  type RolloutOptions,
} from './rolloutFormat'

/**
 * A new rollout (docs/fix-run1-plan.md §8.4.1, §8.4.3): its kind (agent updates need Servers: Manage), which servers (the selection,
 * from Admin → Servers or here, or a filter), a preset and the options it fills in (each can be changed, and saved as a preset), when it
 * starts; and the preview, read again as the choices change: the waves as they will run, the skipped servers and why, the estimate, for OS
 * updates each server's pending packages and what a full upgrade would remove. Start makes it, and its page follows it.
 */
const route = useRoute()
const router = useRouter()
const session = useSession()
const queryClient = useQueryClient()
const { run, done, ask, busy } = useActions()
const canManage = computed(() => session.can('Servers', 'Manage'))

const queryIds = typeof route.query.ids === 'string' && route.query.ids ? route.query.ids.split(',') : []
const kind = ref<RolloutKind>(
  route.query.kind === 'OsUpdate' || !session.can('Servers', 'Manage') ? 'OsUpdate' : 'AgentUpdate',
)
const kinds = computed(() => [
  { label: 'Agent update', value: 'AgentUpdate', disabled: !canManage.value },
  { label: 'OS update (Linux)', value: 'OsUpdate', disabled: false },
])
const name = ref('')

// --- which servers ------------------------------------------------------------------------------------------------
type Mode = 'chosen' | 'filter'
const mode = ref<Mode>(queryIds.length ? 'chosen' : 'filter')
const modes = [
  { label: 'These servers', value: 'chosen' },
  { label: 'A filter', value: 'filter' },
]
const chosen = ref<string[]>(queryIds)
const excluded = ref<string[]>([])
const platforms = ref<S['AgentPlatform'][]>([])
const locationId = ref<string | null>(null)
const importances = ref<S['Importance'][]>([])
const outdatedOnly = ref(true)
const osFilter = ref<S['RolloutOsFilter']>('Pending')
const fleet = useQuery({
  queryKey: [...keys.agents, 'servers', 'rollout-picker'],
  queryFn: () => api.agents.servers({ pageSize: 500, sort: 'host' }),
})
const serverOptions = computed(() =>
  (fleet.data.value?.items ?? [])
    .filter((s) => kind.value === 'AgentUpdate' || s.platform === 'Linux')
    .map((s) => ({ label: `${s.host.name} / ${s.name}`, value: s.sensorId })),
)
const locations = useQuery({
  queryKey: [...keys.locations, 'rollout-picker'],
  queryFn: () => api.locations.list(),
  retry: false,
})
const locationOptions = computed(() => (locations.data.value?.items ?? []).map((l) => ({ label: l.path, value: l.id })))
const importanceOptions = [
  { label: 'Low', value: 'Low' },
  { label: 'Normal', value: 'Normal' },
  { label: 'High', value: 'High' },
]
const osFilters = [
  { label: 'With pending updates', value: 'Pending' },
  { label: 'With security updates', value: 'Security' },
  { label: 'With high-risk findings', value: 'HighRisk' },
]

// --- the preset and the options ----------------------------------------------------------------------------------------
const presets = useQuery({ queryKey: [...keys.rollouts, 'presets'], queryFn: () => api.rollouts.presets() })
const kindPresets = computed(() => (presets.data.value ?? []).filter((p) => p.kind === kind.value))
const presetId = ref<string | null>(null)
const options = ref<RolloutOptions | null>(null)
watch(
  [kind, () => kindPresets.value.length],
  ([now], before) => {
    const preset = presetToTake(kindPresets.value, presetId.value, now !== before?.[0])
    if (!preset) return
    presetId.value = preset.id
    options.value = forKind(draftOf(preset.options), kind.value)
  },
  { immediate: true },
)
function choosePreset(id: string) {
  const preset = kindPresets.value.find((p) => p.id === id)
  if (preset) options.value = forKind(draftOf(preset.options), kind.value)
}
const preset = computed(() => kindPresets.value.find((p) => p.id === presetId.value) ?? null)

const start = ref<'now' | 'at'>('now')
const startAt = ref<Date | null>(null)

// --- the request and its preview -----------------------------------------------------------------------------------------
const request = computed<S['RolloutRequest'] | null>(() => {
  if (!options.value) return null
  if (mode.value === 'chosen' && chosen.value.length === 0) return null
  return {
    kind: kind.value,
    name: name.value.trim() || null,
    servers:
      mode.value === 'chosen'
        ? { ids: chosen.value, excluded: excluded.value, outdatedOnly: false, osFilter: osFilter.value }
        : {
            ids: null,
            platforms: kind.value === 'AgentUpdate' && platforms.value.length ? platforms.value : null,
            locationId: locationId.value,
            importances: importances.value.length ? importances.value : null,
            outdatedOnly: outdatedOnly.value,
            osFilter: osFilter.value,
            excluded: excluded.value,
          },
    options: forKind(options.value, kind.value),
    startAt: start.value === 'at' && startAt.value ? startAt.value.toISOString() : null,
  }
})
// The preview follows the choices, half a second after the last change.
const debounced = ref<S['RolloutRequest'] | null>(null)
let timer: ReturnType<typeof setTimeout> | undefined
watch(
  request,
  (r) => {
    clearTimeout(timer)
    timer = setTimeout(() => (debounced.value = r ? (JSON.parse(JSON.stringify(r)) as S['RolloutRequest']) : null), 500)
  },
  { deep: true, immediate: true },
)
const preview = useQuery({
  queryKey: computed(() => [...keys.rollouts, 'preview', JSON.stringify(debounced.value)]),
  queryFn: () => api.rollouts.preview(debounced.value!),
  enabled: computed(() => !!debounced.value),
  placeholderData: keepPreviousData,
  retry: false,
})
const p = computed(() => preview.data.value ?? null)
const taken = computed(() => (p.value?.waves ?? []).reduce((n, w) => n + w.servers.length, 0))
const fieldErrors = computed<Record<string, string | undefined>>(() => {
  const e = preview.error.value
  if (!(e instanceof ApiError)) return {}
  return Object.fromEntries(Object.entries(e.errors).map(([k, v]) => [k, v[0]]))
})
const previewProblem = computed(() => {
  const e = preview.error.value
  if (!e) return null
  if (e instanceof ApiError && Object.keys(e.errors).length)
    return 'Some options are out of range: see the marked fields.'
  return e instanceof Error ? e.message : 'The preview failed.'
})

// --- actions -----------------------------------------------------------------------------------------------------------------
async function startRollout() {
  if (!request.value) return
  const r = request.value
  const scheduled = !!r.startAt
  if (
    !(await ask(
      scheduled ? 'Schedule this rollout?' : 'Start this rollout?',
      `${kindLabel(kind.value)} of ${taken.value} server${taken.value === 1 ? '' : 's'} in ${p.value?.waves.length ?? 0} wave(s)` +
        `${scheduled ? `, from ${startAt.value?.toLocaleString()}` : ''}. Its page follows it; Pause and Stop are there.`,
      scheduled ? 'Schedule' : 'Start',
    ))
  )
    return
  const detail = await run(() => api.rollouts.create(r), {
    success: scheduled ? 'Rollout scheduled' : 'Rollout started',
    failure: 'Not started',
    invalidate: [keys.rollouts, keys.agents, keys.osUpdates],
  })
  if (detail) await router.push({ name: 'rollout', params: { id: detail.rollout.id } })
}

const saving = ref(false)
const presetName = ref('')
async function saveAsPreset() {
  if (!options.value) return
  const created = await run(
    () =>
      api.rollouts.createPreset({
        kind: kind.value,
        name: presetName.value.trim(),
        options: forKind(options.value!, kind.value),
      }),
    { success: `Preset ${presetName.value.trim()} saved`, invalidate: [keys.rollouts] },
  )
  if (created) {
    saving.value = false
    await presets.refetch()
    presetId.value = created.id
  }
}
async function updatePreset() {
  const current = preset.value
  if (!current || !options.value) return
  if (!(await ask(`Change the preset ${current.name}?`, 'New rollouts with it take these options.', 'Change preset')))
    return
  await run(
    () =>
      api.rollouts.updatePreset(current.id, {
        kind: current.kind,
        name: current.name,
        options: forKind(options.value!, kind.value),
      }),
    {
      success: `Preset ${current.name} changed`,
      invalidate: [keys.rollouts],
    },
  )
}
async function deletePreset() {
  const current = preset.value
  if (!current || current.isDefault) return
  if (!(await ask(`Delete the preset ${current.name}?`, 'Rollouts made with it keep their options.'))) return
  if (
    await done(() => api.rollouts.deletePreset(current.id), {
      success: `Preset ${current.name} deleted`,
      invalidate: [keys.rollouts],
    })
  ) {
    await queryClient.invalidateQueries({ queryKey: [...keys.rollouts, 'presets'] })
  }
}
const canPresets = computed(() => kind.value === 'OsUpdate' || canManage.value)
function openSave() {
  presetName.value = ''
  saving.value = true
}
</script>

<template>
  <div class="page">
    <PageHeader
      title="New rollout"
      :crumbs="[
        { label: 'Servers', to: { name: 'servers' } },
        { label: 'Rollouts', to: { name: 'servers-rollouts' } },
      ]"
    >
      <template #actions>
        <Button
          :label="start === 'at' ? 'Schedule' : 'Start rollout'"
          icon="pi pi-play"
          size="small"
          :disabled="!request || !p || taken === 0 || !!preview.error.value || preview.isFetching.value"
          :loading="busy"
          @click="startRollout"
        />
      </template>
    </PageHeader>

    <section class="panel" aria-labelledby="what-title">
      <div id="what-title" class="panel-header">What and which servers</div>
      <div class="panel-body form">
        <div class="form-grid">
          <div class="field">
            <label for="r-kind">Kind</label>
            <SelectButton
              id="r-kind"
              v-model="kind"
              :options="kinds"
              option-label="label"
              option-value="value"
              option-disabled="disabled"
              :allow-empty="false"
              size="small"
            />
            <small class="field-hint">{{
              kind === 'AgentUpdate'
                ? 'The agents to the version PNMT offers their platform (Admin → Servers → Versions), pinned at the start. Servers: Manage.'
                : 'apt-get on Linux servers, as their OS updates tab does. Servers: Run.'
            }}</small>
          </div>
          <div class="field">
            <label for="r-name">Name</label>
            <InputText id="r-name" v-model="name" size="small" :placeholder="p?.name ?? 'made from what it does'" />
          </div>
          <div class="field wide">
            <label for="r-mode">Servers</label>
            <SelectButton
              id="r-mode"
              v-model="mode"
              :options="modes"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              size="small"
            />
          </div>
          <div v-if="mode === 'chosen'" class="field wide">
            <MultiSelect
              v-model="chosen"
              :options="serverOptions"
              option-label="label"
              option-value="value"
              filter
              display="chip"
              placeholder="Choose servers"
              size="small"
              aria-label="Servers"
              :max-selected-labels="20"
            />
          </div>
          <template v-else>
            <div v-if="kind === 'AgentUpdate'" class="field">
              <label for="r-platforms">Platforms</label>
              <MultiSelect
                v-model="platforms"
                input-id="r-platforms"
                :options="['Windows', 'Linux']"
                placeholder="Both"
                size="small"
                display="chip"
              />
            </div>
            <div v-if="locations.data.value" class="field">
              <label for="r-location">Location</label>
              <Select
                v-model="locationId"
                input-id="r-location"
                :options="locationOptions"
                option-label="label"
                option-value="value"
                show-clear
                filter
                placeholder="Every location"
                size="small"
              />
            </div>
            <div class="field">
              <label for="r-importance">Importance</label>
              <MultiSelect
                v-model="importances"
                input-id="r-importance"
                :options="importanceOptions"
                option-label="label"
                option-value="value"
                placeholder="Any"
                size="small"
                display="chip"
              />
            </div>
            <div class="field">
              <label v-if="kind === 'AgentUpdate'" class="check"
                ><Checkbox v-model="outdatedOnly" binary /> Outdated agents only</label
              >
              <template v-else>
                <label for="r-os-filter">Which ones</label>
                <Select
                  v-model="osFilter"
                  input-id="r-os-filter"
                  :options="osFilters"
                  option-label="label"
                  option-value="value"
                  size="small"
                />
              </template>
            </div>
          </template>
          <div class="field wide">
            <label for="r-excluded">Excluded</label>
            <MultiSelect
              v-model="excluded"
              input-id="r-excluded"
              :options="serverOptions"
              option-label="label"
              option-value="value"
              filter
              display="chip"
              placeholder="None"
              size="small"
            />
          </div>
          <div class="field">
            <label for="r-start">Start</label>
            <SelectButton
              id="r-start"
              v-model="start"
              :options="[
                { label: 'Now', value: 'now' },
                { label: 'At a time', value: 'at' },
              ]"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              size="small"
            />
          </div>
          <div v-if="start === 'at'" class="field">
            <label for="r-at">At</label>
            <DatePicker v-model="startAt" input-id="r-at" show-time hour-format="24" size="small" />
          </div>
        </div>
      </div>
    </section>

    <section class="panel" aria-labelledby="options-title">
      <div id="options-title" class="panel-header">
        Options
        <span class="spacer" />
        <Select
          v-model="presetId"
          :options="kindPresets"
          option-label="name"
          option-value="id"
          size="small"
          aria-label="Preset"
          @change="(e) => choosePreset(e.value)"
        />
        <template v-if="canPresets">
          <Button label="Save to preset" size="small" text :disabled="!preset" @click="updatePreset" />
          <Button label="Save as preset…" size="small" text @click="openSave" />
          <Button
            v-if="preset && !preset.isDefault"
            icon="pi pi-trash"
            size="small"
            text
            severity="danger"
            :aria-label="`Delete the preset ${preset.name}`"
            @click="deletePreset"
          />
        </template>
      </div>
      <div class="panel-body">
        <RolloutOptionsForm v-if="options" v-model="options" :kind="kind" :errors="fieldErrors" />
        <div v-else class="center"><ProgressSpinner style="width: 28px; height: 28px" /></div>
      </div>
    </section>

    <section class="panel" aria-labelledby="preview-title">
      <div id="preview-title" class="panel-header">
        Preview
        <ProgressSpinner v-if="preview.isFetching.value" style="width: 16px; height: 16px" />
        <span class="spacer" />
        <span v-if="p" class="muted small"
          >{{ taken }} server{{ taken === 1 ? '' : 's' }} in {{ p.waves.length }} wave{{
            p.waves.length === 1 ? '' : 's'
          }}, about {{ minutesText(p.estimateMinutes) }}</span
        >
      </div>
      <div class="panel-body preview">
        <Message v-if="previewProblem" severity="error" :closable="false" size="small">{{ previewProblem }}</Message>
        <p v-else-if="!request" class="muted">Choose servers to see the waves.</p>
        <template v-if="p">
          <ul class="notes">
            <li v-for="n in p.notes" :key="n" class="small">{{ n }}</li>
            <li class="small muted">The estimate leaves out the window and offline servers.</li>
          </ul>
          <div v-for="w in p.waves" :key="w.number" class="wave">
            <h4>
              {{ w.label }} <span class="muted">({{ w.servers.length }})</span>
            </h4>
            <table class="rows">
              <tbody>
                <tr v-for="s in w.servers" :key="s.sensorId">
                  <td>
                    <RouterLink :to="{ name: 'sensor', params: { id: s.sensorId } }">{{ s.name }}</RouterLink>
                    <Tag v-if="!s.connected" value="offline" severity="secondary" class="tag" />
                  </td>
                  <td class="muted small">{{ s.location ?? '' }} · {{ s.importance.toLowerCase() }}</td>
                  <td class="muted small mono">{{ s.timeZone }}</td>
                  <td v-if="p.kind === 'AgentUpdate'" class="mono small">{{ s.from ?? '?' }} → {{ s.to }}</td>
                  <td v-else class="small">
                    {{ s.packages ?? 0 }} pending<template v-if="s.security">, {{ s.security }} security</template
                    ><template v-if="s.removals.length">; removes {{ s.removals.join(', ') }}</template>
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
          <div v-if="p.skipped.length" class="wave">
            <h4>
              Skipped <span class="muted">({{ p.skipped.length }})</span>
            </h4>
            <table class="rows">
              <tbody>
                <tr v-for="s in p.skipped" :key="s.sensorId">
                  <td>
                    <RouterLink :to="{ name: 'sensor', params: { id: s.sensorId } }">{{ s.name }}</RouterLink>
                  </td>
                  <td class="small">{{ s.reason }}</td>
                </tr>
              </tbody>
            </table>
          </div>
          <p v-if="!p.waves.length" class="muted">No server to update.</p>
        </template>
      </div>
    </section>

    <Dialog v-model:visible="saving" modal header="Save as preset" :style="{ width: '26rem' }">
      <form class="form" @submit.prevent="saveAsPreset">
        <div class="field">
          <label for="r-preset-name">Name</label>
          <InputText id="r-preset-name" v-model="presetName" placeholder="Night, canary 1, waves of 5" autofocus />
        </div>
        <small class="field-hint">{{ kindLabel(kind) }} rollouts can start from it.</small>
        <div class="form-actions">
          <Button type="submit" label="Save" size="small" :disabled="!presetName.trim()" :loading="busy" />
          <Button label="Cancel" size="small" text severity="secondary" @click="saving = false" />
        </div>
      </form>
    </Dialog>
  </div>
</template>

<style scoped>
.spacer {
  flex: 1;
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.preview {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.notes {
  margin: 0;
  padding-left: var(--pnmt-space-4);
}

.wave h4 {
  margin: 0 0 var(--pnmt-space-1);
  font-size: 0.929rem;
}

.rows {
  width: 100%;
  border-collapse: collapse;
}

.rows td {
  padding: var(--pnmt-space-1) var(--pnmt-space-2) var(--pnmt-space-1) 0;
  border-top: 1px solid var(--pnmt-border);
  vertical-align: top;
}

.tag {
  margin-left: var(--pnmt-space-1);
}

.small {
  font-size: 0.857rem;
}

.center {
  display: flex;
  justify-content: center;
}
</style>
