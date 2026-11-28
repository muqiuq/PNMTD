<script setup lang="ts">
import Button from 'primevue/button'
import { computed, ref } from 'vue'
import type { S } from '@/api/resources'
import { useSession } from '@/stores/session'
import RebootDialog from './RebootDialog.vue'

/**
 * *Reboot…* (docs/fix-run1-plan.md §7.3), for Servers: Run: opens the dialog; greyed out with the reason when the server can't be
 * asked (an older agent, not allowed there, offline), which withReason also shows as a muted line.
 */
const props = defineProps<{ server: S['AgentServerDetail']; label?: string; withReason?: boolean }>()
const session = useSession()
const open = ref(false)
const canRun = computed(() => session.can('Servers', 'Run'))
const unavailable = computed(() =>
  props.server.remote
    ? props.server.remote.reboot.unavailable
    : 'The agent reports nothing about reboots: update it first.',
)
const text = computed(
  () => props.label ?? (props.server.remote?.reboot.rights?.anytime ? 'Reboot within a minute…' : 'Reboot…'),
)
</script>

<template>
  <template v-if="canRun">
    <Button
      :label="text"
      icon="pi pi-power-off"
      size="small"
      severity="secondary"
      :disabled="!!unavailable"
      :title="unavailable ?? 'Reboots at the next time the server allows'"
      @click="open = true"
    />
    <span v-if="withReason && unavailable" class="small muted reason">{{ unavailable }}</span>
    <RebootDialog v-model:visible="open" :server="server" />
  </template>
</template>

<style scoped>
.small {
  font-size: 0.857rem;
}
</style>
