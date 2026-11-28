<script setup lang="ts">
import Button from 'primevue/button'
import Tag from 'primevue/tag'
import { computed } from 'vue'
import { api, keys, type S } from '@/api/resources'
import { useActions } from '@/composables/useActions'
import { useSession } from '@/stores/session'
import { pendingText } from './remoteFormat'

/**
 * The reboot a server waits for (docs/fix-run1-plan.md §7.3): when, in the server's local time, who asked and why, or that shutdown
 * counts down; *Cancel* for Servers: Run. Nothing when none waits.
 */
const props = defineProps<{ server: S['AgentServerDetail']; compact?: boolean }>()
const session = useSession()
const { ask, done, busy } = useActions()
const pending = computed(() => props.server.remote?.reboot.pending ?? null)
const canRun = computed(() => session.can('Servers', 'Run'))

async function cancel() {
  const p = pending.value
  if (!p) return
  if (
    !(await ask(
      'Cancel the reboot?',
      `The reboot ${p.startedAt ? 'counting down now' : `at ${p.atText} server time`}, asked for by ${p.by}, doesn't happen then.`,
      'Cancel the reboot',
    ))
  )
    return
  const id = props.server.server.sensorId
  await done(() => api.agents.cancelReboot(id), {
    success: 'Reboot cancelled',
    failure: 'Not cancelled',
    invalidate: [keys.agentServer(id), keys.agents],
  })
}
</script>

<template>
  <span v-if="pending" class="pending" :class="{ compact }">
    <Tag :value="pending.startedAt ? 'rebooting' : 'reboot pending'" severity="warn" />
    <span :class="compact ? 'small muted' : 'small'">{{ pendingText(pending) }}</span>
    <Button
      v-if="canRun"
      label="Cancel"
      icon="pi pi-times"
      size="small"
      severity="secondary"
      text
      :loading="busy"
      :disabled="!server.server.connected"
      :title="server.server.connected ? 'Cancel the reboot' : 'The server is offline'"
      @click="cancel"
    />
  </span>
</template>

<style scoped>
.pending {
  display: inline-flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-1) var(--pnmt-space-2);
}

.small {
  font-size: 0.857rem;
}
</style>
