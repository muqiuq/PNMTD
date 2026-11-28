<script setup lang="ts">
import Button from 'primevue/button'
import Column from 'primevue/column'
import Select from 'primevue/select'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { useRoute } from 'vue-router'
import { api, keys, type S } from '@/api/resources'
import ListTable from '@/components/ListTable.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useServerTable } from '@/composables/useServerTable'
import { useSession } from '@/stores/session'
import RolloutProgress from './rollouts/RolloutProgress.vue'
import { kindIcon, kindLabel, rolloutStateLabel, rolloutStateSeverity, whatText } from './rollouts/rolloutFormat'

/**
 * *Admin → Servers → Rollouts* (docs/fix-run1-plan.md §8.4.3): every rollout with its kind, name and state, the version or mode, the
 * progress (done, running, waiting, failed, skipped), who started it and when, and the estimated end; filtered by kind and state.
 * New rollouts of either kind: agent updates for Servers: Manage, OS updates for Servers: Run.
 */
const route = useRoute()
const session = useSession()
const kind = ref<S['RolloutKind'] | null>(
  route.query.kind === 'AgentUpdate' || route.query.kind === 'OsUpdate' ? route.query.kind : null,
)
const state = ref<S['RolloutState'] | null>(null)
const filters = computed(() => ({ kind: kind.value ?? undefined, state: state.value ?? undefined }))
type Row = S['RolloutItem']
const table = useServerTable<Row>({
  key: [...keys.rollouts, 'list'],
  fetch: (q) => api.rollouts.list(q),
  pageSize: 50,
  filters,
  syncUrl: true,
  refetchInterval: 5_000,
})
const kinds = [
  { label: 'Agent updates', value: 'AgentUpdate' },
  { label: 'OS updates', value: 'OsUpdate' },
]
const states = ['Scheduled', 'Running', 'Paused', 'Stopped', 'Done'].map((s) => ({ label: s, value: s }))
</script>

<template>
  <div class="tab">
    <div class="toolbar">
      <Select
        v-model="kind"
        :options="kinds"
        option-label="label"
        option-value="value"
        show-clear
        size="small"
        placeholder="Both kinds"
        aria-label="Kind"
      />
      <Select
        v-model="state"
        :options="states"
        option-label="label"
        option-value="value"
        show-clear
        size="small"
        placeholder="Every state"
        aria-label="State"
      />
      <span class="spacer" />
      <RouterLink v-if="session.can('Servers', 'Manage')" :to="{ name: 'rollout-new', query: { kind: 'AgentUpdate' } }">
        <Button label="Update agents…" icon="pi pi-box" size="small" severity="secondary" />
      </RouterLink>
      <RouterLink :to="{ name: 'rollout-new', query: { kind: 'OsUpdate' } }">
        <Button label="OS updates…" icon="pi pi-download" size="small" />
      </RouterLink>
    </div>
    <ListTable
      :table="table"
      what="rollouts"
      empty-text="No rollout yet: many servers, in waves, with checks after each one."
    >
      <Column header="Rollout" field="name">
        <template #body="{ data }">
          <RouterLink :to="{ name: 'rollout', params: { id: data.id } }">{{ data.name }}</RouterLink>
          <div class="muted small">
            <i :class="kindIcon(data.kind)" aria-hidden="true" /> {{ kindLabel(data.kind) }} · {{ whatText(data) }}
          </div>
        </template>
      </Column>
      <Column header="State">
        <template #body="{ data }">
          <Tag :value="rolloutStateLabel(data.state)" :severity="rolloutStateSeverity(data.state, data.needsPerson)" />
          <div v-if="data.needsPerson" class="small problem">waits for a person</div>
        </template>
      </Column>
      <Column header="Progress" style="min-width: 14rem">
        <template #body="{ data }"><RolloutProgress :counts="data.counts" compact /></template>
      </Column>
      <Column header="Started by">
        <template #body="{ data }">
          {{ data.createdByName }}
          <div class="muted small"><RelativeTime :value="data.startedAt ?? data.createdAt" /></div>
        </template>
      </Column>
      <Column header="Ends">
        <template #body="{ data }">
          <RelativeTime v-if="data.endedAt" :value="data.endedAt" />
          <span v-else-if="data.estimatedEnd" class="muted">about <RelativeTime :value="data.estimatedEnd" /></span>
        </template>
      </Column>
      <template #mobile="{ item }">
        <RouterLink :to="{ name: 'rollout', params: { id: item.id } }">{{ item.name }}</RouterLink>
        <span class="muted small">{{ kindLabel(item.kind) }} · {{ rolloutStateLabel(item.state) }}</span>
        <RolloutProgress :counts="item.counts" compact />
      </template>
    </ListTable>
  </div>
</template>

<style scoped>
.tab {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.spacer {
  flex: 1;
}

.small {
  font-size: 0.857rem;
}

.problem {
  color: var(--pnmt-warn);
}
</style>
