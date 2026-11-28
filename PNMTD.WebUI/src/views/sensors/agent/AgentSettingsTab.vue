<script setup lang="ts">
import Message from 'primevue/message'
import { computed, nextTick, toRef, watch } from 'vue'
import { useRoute } from 'vue-router'
import { api, keys, type S } from '@/api/resources'
import { useActions } from '@/composables/useActions'
import { toAcknowledgeText } from '../alarms/alarmsFormat'
import { useSensorAlarms } from '../alarms/useSensorAlarms'
import OsUpdateSettings from '../linux/updates/OsUpdateSettings.vue'
import { useOsUpdates } from '../linux/updates/useOsUpdates'
import ServerConditionsForm from './ServerConditionsForm.vue'
import ServerLoginsForm from './ServerLoginsForm.vue'
import ServerRemotePanel from './ServerRemotePanel.vue'
import { fullSettings, type AlarmSettings } from './serverSettings'

/**
 * A server's *Settings* tab (docs/fix-run1-plan.md §5.5), Linux and Windows: its conditions and their codes (Monitoring: Edit), its
 * login warnings, on Linux the OS update settings (Servers: Manage), which moved here from the *OS updates* tab, and what the server
 * allows PNMT (reboots, updates from PNMT), read only. Open alarms
 * are acknowledged on the Overview and the Events tab; this tab names their number and links there.
 */
const props = defineProps<{ server: S['AgentServerDetail']; canWrite: boolean; canManage: boolean }>()
const id = toRef(() => props.server.server.sensorId)
const platform = computed(() => props.server.server.platform)
const linux = computed(() => platform.value === 'Linux')
const settings = computed(() => fullSettings(props.server.settings))
const { open } = useSensorAlarms(id)
const os = useOsUpdates(id, linux)
const osSwitches = computed(() => (os.view.value ? os.view.value.settings : null))
// The OS updates tab links here (#os-updates-settings): the panel comes with its query, then into view.
const route = useRoute()
watch(
  () => !!os.view.value,
  async (loaded) => {
    if (!loaded || route.hash !== '#os-updates-settings') return
    await nextTick()
    document.getElementById('os-updates-settings')?.scrollIntoView({ block: 'start' })
  },
  { immediate: true },
)

const { run, busy } = useActions()
const save = (next: AlarmSettings) =>
  run(() => api.agents.settings(id.value, next), {
    success: 'Saved',
    invalidate: [keys.agents, keys.sensors, keys.sensor(id.value), keys.agentServer(id.value)],
  })
</script>

<template>
  <div class="tab">
    <Message v-if="open.length" severity="warn" :closable="false" size="small">
      {{ toAcknowledgeText(open.length) }}:
      <RouterLink :to="{ name: 'sensor', params: { id } }">acknowledge them on the Overview</RouterLink>.
    </Message>
    <ServerConditionsForm
      :platform="platform"
      :settings="settings"
      :readonly="!canWrite"
      :busy="busy"
      :os="osSwitches"
      @save="save"
    />
    <ServerLoginsForm :platform="platform" :settings="settings" :readonly="!canWrite" :busy="busy" @save="save" />
    <div v-if="linux && canManage && os.view.value" id="os-updates-settings">
      <OsUpdateSettings :view="os.view.value" @changed="os.set" />
    </div>
    <ServerRemotePanel :server="server" />
  </div>
</template>

<style scoped>
.tab {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}
</style>
