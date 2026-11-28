<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import SelectButton from 'primevue/selectbutton'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { api, keys, type S } from '@/api/resources'
import ErrorState from '@/components/ErrorState.vue'
import PageHeader from '@/components/PageHeader.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import RolloutProgress from './RolloutProgress.vue'
import RolloutRunLog from './RolloutRunLog.vue'
import {
  inFilter,
  kindIcon,
  kindLabel,
  leftText,
  live,
  optionLines,
  rolloutStateLabel,
  rolloutStateSeverity,
  targetStateLabel,
  targetStateSeverity,
  waveLabel,
  whatText,
  type TargetFilter,
} from './rolloutFormat'

/**
 * A rollout's page (docs/fix-run1-plan.md §8.4.3): the header with its kind, state, version or mode, who and when, the estimate, and
 * *Pause*, *Resume*, *Stop*, *Retry failed* (for the kind's right); its options, folded and read only; a block per wave with a row per
 * server (its state and since when, from → to and the agent log's last line, or the run with its log, what it changed, *reboot needed*
 * and the services left on old libraries; the reboot; why it failed), with filters; and the timeline. Refreshed every 2 s while it runs.
 */
const props = defineProps<{ id: string }>()
const { run, ask } = useActions()
const rollout = useQuery({
  queryKey: computed(() => keys.rollout(props.id)),
  queryFn: () => api.rollouts.get(props.id),
  refetchInterval: (q) => (live(q.state.data) ? 2_000 : false),
})
const d = computed(() => rollout.data.value ?? null)
const r = computed(() => d.value?.rollout ?? null)
const ended = computed(() => r.value?.state === 'Stopped' || r.value?.state === 'Done')

const filter = ref<TargetFilter>('all')
const filters = [
  { label: 'All', value: 'all' },
  { label: 'Failed', value: 'failed' },
  { label: 'Running', value: 'running' },
  { label: 'Waiting', value: 'waiting' },
  { label: 'Skipped', value: 'skipped' },
]
const waves = computed(() => {
  if (!d.value) return []
  const byWave = new Map<number, S['RolloutTargetView'][]>()
  for (const t of d.value.targets.filter((t) => inFilter(t, filter.value))) {
    byWave.set(t.wave, [...(byWave.get(t.wave) ?? []), t])
  }
  return [...byWave.entries()]
    .sort(([a], [b]) => (a === 0 ? 1 : b === 0 ? -1 : a - b))
    .map(([wave, targets]) => ({ wave, label: waveLabel(d.value!.options, wave), targets }))
})
const lines = computed(() => (d.value ? optionLines(d.value.options, d.value.rollout.kind) : []))
const optionsOpen = ref(false)
const logOpen = ref<Record<string, boolean>>({})

const act = (what: 'pause' | 'resume' | 'stop' | 'retry', success: string) =>
  run(() => api.rollouts[what](props.id), { success, invalidate: [keys.rollouts, keys.agents] })

async function stop() {
  if (!r.value) return
  if (
    !(await ask(
      `Stop ${r.value.name}?`,
      'The servers being updated now finish; none starts any more, and the rollout ends. A new rollout takes the rest.',
      'Stop',
    ))
  )
    return
  await act('stop', 'Stopped')
}
const canAct = computed(() => !!d.value?.canAct)
const hasFailed = computed(() => (r.value?.counts.failed ?? 0) > 0)
</script>

<template>
  <div class="page">
    <ErrorState
      v-if="rollout.isError.value"
      :error="rollout.error.value"
      what="the rollout"
      @retry="rollout.refetch()"
    />
    <div v-else-if="!d || !r" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <template v-else>
      <PageHeader
        :title="r.name"
        :crumbs="[
          { label: 'Servers', to: { name: 'servers' } },
          { label: 'Rollouts', to: { name: 'servers-rollouts' } },
        ]"
      >
        <template #status>
          <Tag :value="kindLabel(r.kind)" :icon="kindIcon(r.kind)" severity="secondary" />
          <Tag :value="rolloutStateLabel(r.state)" :severity="rolloutStateSeverity(r.state, r.needsPerson)" />
        </template>
        <template v-if="canAct" #actions>
          <Button
            v-if="r.state === 'Running' || r.state === 'Scheduled'"
            label="Pause"
            icon="pi pi-pause"
            size="small"
            severity="secondary"
            @click="act('pause', 'Paused: the running servers finish')"
          />
          <Button
            v-if="r.state === 'Paused'"
            label="Resume"
            icon="pi pi-play"
            size="small"
            @click="act('resume', 'Resumed')"
          />
          <Button
            v-if="hasFailed"
            label="Retry failed"
            icon="pi pi-replay"
            size="small"
            severity="secondary"
            @click="act('retry', 'The failed servers go once more')"
          />
          <Button v-if="!ended" label="Stop…" icon="pi pi-stop" size="small" severity="danger" text @click="stop" />
          <Button
            v-else-if="r.needsPerson"
            label="Mark handled"
            icon="pi pi-check"
            size="small"
            severity="secondary"
            @click="act('stop', 'Marked handled')"
          />
        </template>
      </PageHeader>

      <Message v-if="r.needsPerson" :severity="r.state === 'Stopped' ? 'error' : 'warn'" :closable="false">
        {{ r.state === 'Stopped' ? 'Stopped' : 'Paused, waiting for a person' }}: {{ r.reason }}
      </Message>

      <section class="panel" aria-labelledby="summary-title">
        <div id="summary-title" class="panel-header">
          {{
            r.kind === 'AgentUpdate'
              ? `Agents to ${whatText(r)}`
              : `apt-get ${r.mode === 'FullUpgrade' ? 'full-upgrade' : 'upgrade'}`
          }}
          <span class="spacer" />
          <RolloutProgress :counts="r.counts" />
        </div>
        <dl class="panel-body facts">
          <dt>Started by</dt>
          <dd>{{ r.createdByName }}, <RelativeTime :value="r.createdAt" /></dd>
          <dt v-if="r.state === 'Scheduled' && r.startAt">Starts</dt>
          <dd v-if="r.state === 'Scheduled' && r.startAt"><RelativeTime :value="r.startAt" /></dd>
          <dt v-if="r.startedAt">Started</dt>
          <dd v-if="r.startedAt"><RelativeTime :value="r.startedAt" /></dd>
          <dt v-if="r.endedAt">Ended</dt>
          <dd v-if="r.endedAt"><RelativeTime :value="r.endedAt" /></dd>
          <dt v-else-if="r.estimatedEnd">Estimated end</dt>
          <dd v-if="!r.endedAt && r.estimatedEnd">
            <RelativeTime :value="r.estimatedEnd" />
            <span class="muted small"> (without the window or offline servers)</span>
          </dd>
          <dt v-if="r.reason && !r.needsPerson">Note</dt>
          <dd v-if="r.reason && !r.needsPerson">{{ r.reason }}</dd>
        </dl>
      </section>

      <section class="panel" aria-labelledby="options-title">
        <button
          id="options-title"
          type="button"
          class="panel-header toggle"
          :aria-expanded="optionsOpen"
          @click="optionsOpen = !optionsOpen"
        >
          <i :class="optionsOpen ? 'pi pi-angle-down' : 'pi pi-angle-right'" aria-hidden="true" />
          Options <span class="muted small">(read only)</span>
        </button>
        <dl v-if="optionsOpen" class="panel-body facts">
          <template v-for="l in lines" :key="l.group">
            <dt>{{ l.group }}</dt>
            <dd>{{ l.text }}</dd>
          </template>
        </dl>
      </section>

      <section class="panel" aria-labelledby="servers-title">
        <div id="servers-title" class="panel-header">
          Servers
          <span class="spacer" />
          <SelectButton
            v-model="filter"
            :options="filters"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            size="small"
          />
        </div>
        <div class="panel-body waves">
          <p v-if="!waves.length" class="muted">No server in this filter.</p>
          <div v-for="w in waves" :key="w.wave" class="wave">
            <h4>
              {{ w.label }} <span class="muted">({{ w.targets.length }})</span>
            </h4>
            <div v-for="t in w.targets" :key="t.id" class="target">
              <div class="line">
                <RouterLink :to="{ name: 'sensor', params: { id: t.sensorId } }" class="name">{{ t.name }}</RouterLink>
                <Tag :value="targetStateLabel(t.state, r.kind)" :severity="targetStateSeverity(t.state, t.failure)" />
                <span class="muted small">
                  <template v-if="leftText(t.leftSeconds)">{{ leftText(t.leftSeconds) }}</template>
                  <template v-else>since <RelativeTime :value="t.stateAt" /></template>
                </span>
                <span v-if="r.kind === 'AgentUpdate' && (t.fromVersion || t.toVersion)" class="mono small"
                  >{{ t.fromVersion ?? '?' }} → {{ t.toVersion ?? '?' }}</span
                >
                <span v-if="r.kind === 'OsUpdate'" class="small">
                  <template v-if="t.upgraded != null"
                    >{{ t.upgraded }} upgraded, {{ t.installed ?? 0 }} installed,
                    {{ t.removed.length }} removed</template
                  >
                  <template v-else-if="t.packages != null">{{ t.packages }} pending</template>
                </span>
                <Tag v-if="t.rebootNeeded" value="reboot needed" severity="warn" />
                <span v-if="t.reboot" class="small">{{ t.reboot }}</span>
                <span class="spacer" />
                <template v-if="t.runId">
                  <Button
                    :label="logOpen[t.id] ? 'Hide log' : 'Log'"
                    icon="pi pi-align-left"
                    size="small"
                    text
                    @click="logOpen[t.id] = !logOpen[t.id]"
                  />
                  <a :href="api.linux.osUpdates.logUrl(t.sensorId, t.runId)" class="small">Download</a>
                </template>
              </div>
              <div v-if="t.reason" class="small" :class="t.failure ? 'problem' : 'muted'">{{ t.reason }}</div>
              <div v-if="t.lastLog" class="small muted ellipsis">Agent log: {{ t.lastLog }}</div>
              <div v-if="t.removed.length" class="small muted">Removed: {{ t.removed.join(', ') }}</div>
              <div v-if="t.servicesToRestart.length" class="small muted">
                Still on old libraries: {{ t.servicesToRestart.join(', ') }}
              </div>
              <RolloutRunLog v-if="t.runId && logOpen[t.id]" :sensor-id="t.sensorId" :run-id="t.runId" />
            </div>
          </div>
        </div>
      </section>

      <section class="panel" aria-labelledby="timeline-title">
        <div id="timeline-title" class="panel-header">Timeline</div>
        <ol class="panel-body timeline">
          <li v-for="(l, i) in d.timeline" :key="i" :class="l.kind.toLowerCase()">
            <RelativeTime :value="l.at" class="muted small when" />
            <span>{{ l.message }}</span>
          </li>
        </ol>
      </section>
    </template>
  </div>
</template>

<style scoped>
.spacer {
  flex: 1;
}

.center {
  display: flex;
  justify-content: center;
}

.toggle {
  width: 100%;
  border: none;
  background: none;
  color: inherit;
  font: inherit;
  font-weight: 600;
  cursor: pointer;
  text-align: left;
}

.waves {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.wave h4 {
  margin: 0 0 var(--pnmt-space-1);
  font-size: 0.929rem;
}

.target {
  display: flex;
  flex-direction: column;
  gap: 2px;
  padding: var(--pnmt-space-2) 0;
  border-top: 1px solid var(--pnmt-border);
}

.line {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-1) var(--pnmt-space-2);
}

.name {
  font-weight: 500;
}

.problem {
  color: var(--pnmt-fail);
}

.timeline {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
  margin: 0;
  list-style: none;
}

.timeline li {
  display: flex;
  gap: var(--pnmt-space-2);
}

.timeline .problem span:last-child {
  color: var(--pnmt-fail);
}

.when {
  min-width: 7rem;
}

.small {
  font-size: 0.857rem;
}
</style>
