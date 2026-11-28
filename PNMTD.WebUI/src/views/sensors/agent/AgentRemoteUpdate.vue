<script setup lang="ts">
import Button from 'primevue/button'
import Tag from 'primevue/tag'
import { computed, ref } from 'vue'
import { api, keys, type S } from '@/api/resources'
import RelativeTime from '@/components/RelativeTime.vue'
import { useActions } from '@/composables/useActions'
import { updatingText } from '@/views/admin/servers/rollouts/rolloutFormat'
import { updateStateLabel, updateStateSeverity } from './remoteFormat'

/**
 * Updates from PNMT (docs/fix-run1-plan.md §8.3), where the server allows them: *Update to x.y.z* for Servers: Manage starts an
 * agent-update rollout of this one server with the preset *Default* (§8.4), so every agent update is followed in the same place, and
 * links to it; greyed out with the reason. The update in progress with its step and its rollout, and the last one's outcome (updated,
 * rolled back, failed, and why). Where the server doesn't allow them, the line that would.
 */
const props = defineProps<{ server: S['AgentServerDetail']; canManage: boolean }>()
const { run, ask, busy } = useActions()
const update = computed(() => props.server.remote?.update ?? null)
const allowed = computed(() => !!update.value?.capable && update.value.allowed)
const differs = computed(() => !!update.value && update.value.version !== props.server.server.agentVersion)
/** The rollout just started here, until the server's own shows it updating. */
const started = ref<{ id: string; name: string } | null>(null)
/** The server's agent-update rollout: an OS-update rollout of this server is no update of its agent (docs/fix-run1-plan.md §8.4). */
const rollout = computed(() => (props.server.rollout?.kind === 'AgentUpdate' ? props.server.rollout : null))

async function start() {
  const u = update.value
  if (!u || u.unavailable) return
  const host = `${props.server.server.host.name} / ${props.server.server.name}`
  if (
    !(await ask(
      `Update the agent to ${u.version}?`,
      `${host} downloads ${u.version} from PNMT, checks it against PNMT's signature and restarts its agent. It goes back to ` +
        `${props.server.server.agentVersion} by itself if the new version doesn't run within 30 seconds. A rollout of this ` +
        `server with the preset Default follows it: back, then stable, then done.`,
      'Update',
    ))
  )
    return
  const id = props.server.server.sensorId
  const detail = await run(
    () =>
      api.rollouts.create({
        kind: 'AgentUpdate',
        name: null,
        servers: { ids: [id], outdatedOnly: false },
        options: null,
      }),
    {
      success: 'Update started',
      failure: 'Not started',
      invalidate: [keys.agentServer(id), keys.agents, keys.rollouts],
    },
  )
  if (detail) started.value = { id: detail.rollout.id, name: detail.rollout.name }
}
</script>

<template>
  <div v-if="update" class="remote">
    <template v-if="allowed">
      <div v-if="canManage && differs && !update.current && !rollout && !started" class="line">
        <Button
          :label="`Update to ${update.version}`"
          icon="pi pi-download"
          size="small"
          :disabled="!!update.unavailable"
          :title="
            update.unavailable ?? 'PNMT starts the update in a rollout of this server; the server checks its signature'
          "
          :loading="busy"
          @click="start"
        />
        <span v-if="update.unavailable" class="small muted">{{ update.unavailable }}</span>
      </div>
      <span v-else-if="!update.current && !rollout" class="small muted">The server lets PNMT update its agent.</span>
    </template>
    <span v-else-if="!update.capable" class="small muted">{{ update.unavailable }}</span>
    <span v-else class="small muted">PNMT can start updates once the server allows them: {{ update.allow }}.</span>
    <div v-if="rollout" class="line">
      <RouterLink :to="{ name: 'rollout', params: { id: rollout.id } }">
        <Tag :value="updatingText(rollout)" icon="pi pi-forward" severity="info" />
      </RouterLink>
    </div>
    <div v-else-if="started" class="line small">
      Started:
      <RouterLink :to="{ name: 'rollout', params: { id: started.id } }">rollout "{{ started.name }}"</RouterLink>
    </div>
    <div v-if="update.current" class="line">
      <Tag :value="updateStateLabel(update.current.state)" :severity="updateStateSeverity(update.current.state)" />
      <span class="small"
        >Update {{ update.current.fromVersion }} → {{ update.current.toVersion }}, asked for by
        {{ update.current.requestedByName }} <RelativeTime :value="update.current.requestedAt"
      /></span>
    </div>
    <div v-if="update.last" class="line">
      <Tag :value="updateStateLabel(update.last.state)" :severity="updateStateSeverity(update.last.state)" />
      <span class="small muted"
        >The last update from PNMT: {{ update.last.fromVersion }} → {{ update.last.toVersion }},
        <RelativeTime :value="update.last.finishedAt ?? update.last.stateAt" /><template v-if="update.last.message"
          >: {{ update.last.message }}</template
        ></span
      >
    </div>
  </div>
</template>

<style scoped>
.remote {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
  margin-top: var(--pnmt-space-1);
}

.line {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-1) var(--pnmt-space-2);
}

.small {
  font-size: 0.857rem;
}
</style>
