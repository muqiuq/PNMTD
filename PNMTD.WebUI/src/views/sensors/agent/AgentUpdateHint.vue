<script setup lang="ts">
import { computed } from 'vue'
import type { S } from '@/api/resources'
import CopyField from '@/components/CopyField.vue'
import { useSession } from '@/stores/session'
import { linuxUpdateLine, updateHow, windowsUpdateLine } from '@/views/admin/servers/agentFormat'
import AgentRemoteUpdate from './AgentRemoteUpdate.vue'

/**
 * How to update an outdated agent (docs/agent-update-plan.md §8.3). Where the server allows updates from PNMT (docs/fix-run1-plan.md
 * §8.3, the server's <code>detail</code>), the update itself, a rollout of this server. Else on the server: Linux, the line, as root;
 * Windows from 1.8, the line in PowerShell as an administrator, or Update in the agent's window; a Windows agent before 1.8, the new
 * executable from the Download tab, run on the server once.
 */
const props = defineProps<{ server: S['AgentServerItem']; detail?: S['AgentServerDetail'] }>()
const session = useSession()
const how = computed(() => updateHow(props.server.platform, props.server.agentVersion))
const fromPnmt = computed(() => !!props.detail?.remote?.update.capable && props.detail.remote.update.allowed)
</script>

<template>
  <div v-if="server.outdated && fromPnmt && detail" class="hint">
    <AgentRemoteUpdate :server="detail" :can-manage="session.can('Servers', 'Manage')" />
  </div>
  <div v-else-if="server.outdated" class="hint">
    <template v-if="how === 'linux'">
      <span class="small muted"
        >Run it on the server, as root; it checks PNMT's signature. PNMT starts updates only where the server allows
        them (pnmt-agent config remote-update on).</span
      >
      <CopyField :value="linuxUpdateLine" label="Update line" />
    </template>
    <template v-else-if="how === 'windows'">
      <span class="small muted"
        >Run it on the server in PowerShell as an administrator, or use Update in the agent's window. PNMT starts
        updates only where the server allows them (the PNMT Sensor window's Remote tab).</span
      >
      <CopyField :value="windowsUpdateLine" label="Update line" />
    </template>
    <span v-else class="small muted">
      This agent can't download from PNMT yet: get the executable from
      <RouterLink :to="{ name: 'servers', params: { tab: 'download' } }">Admin → Servers → Download</RouterLink> and run
      it on the server as an administrator; its window offers Update. From 1.8 on, the agent updates from PNMT.
    </span>
  </div>
</template>

<style scoped>
.hint {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.small {
  font-size: 0.857rem;
}
</style>
