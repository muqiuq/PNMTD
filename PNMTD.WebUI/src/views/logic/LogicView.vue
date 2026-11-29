<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Tag from 'primevue/tag'
import { computed } from 'vue'
import { useRoute } from 'vue-router'
import { logicApi, logicKeys } from '@/api/logic'
import { codeKind } from '@/api/statusCodes'
import PageHeader from '@/components/PageHeader.vue'
import TabNav from '@/components/TabNav.vue'
import { useNow } from '@/composables/useNow'
import { formatRelative } from '@/format'
import { useSession } from '@/stores/session'
import LogicList from './LogicList.vue'
import RunsTable from './RunsTable.vue'

/**
 * Alerts → Logic (docs/logic-plan.md §8): the logics, and every logic's runs. The header says how the logic task runs, when it waits for
 * the notification task (§6), and the Logic sensor's warning (§7.5), from `/logic/status` (Logic: View).
 */
const route = useRoute()
const session = useSession()
const now = useNow()
const tab = computed(() => (route.params.tab === 'runs' ? 'runs' : 'logics'))
const tabs = [
  { key: 'logics', label: 'Logics', to: { name: 'logic', params: { tab: '' } } },
  { key: 'runs', label: 'Runs', to: { name: 'logic', params: { tab: 'runs' } } },
]

const status = useQuery({
  queryKey: logicKeys.status,
  queryFn: logicApi.status,
  enabled: computed(() => session.can('Logic', 'View')),
  refetchInterval: 30_000,
  retry: false,
})
const logicTask = computed(() => status.data.value?.task ?? null)
const notificationTask = computed(() => status.data.value?.notificationTask ?? null)
const waiting = computed(() => !!notificationTask.value && notificationTask.value.state !== 'ok')
/** The Logic sensor's last code, when it warns or fails (§7.5): its message says which logics. */
const sensorProblem = computed(() => {
  const s = status.data.value
  return s?.sensorCode != null && codeKind(s.sensorCode) !== 'Success' ? s : null
})
</script>

<template>
  <div class="page">
    <PageHeader title="Logic" :crumbs="[{ label: 'Alerts' }]">
      <template v-if="logicTask" #status>
        <Tag
          v-if="waiting"
          severity="warn"
          :value="`Waiting: the notification task last ran ${
            notificationTask?.lastRun ? formatRelative(notificationTask.lastRun, now) : 'never'
          }`"
          data-test="logic-waiting"
        />
        <Tag
          v-else
          :severity="logicTask.state === 'ok' ? 'success' : 'warn'"
          :value="logicTask.state === 'ok' ? 'Running' : `The logic task is ${logicTask.state}`"
          data-test="logic-task"
        />
        <Tag
          v-if="sensorProblem"
          :severity="codeKind(sensorProblem.sensorCode!) === 'Warning' ? 'warn' : 'danger'"
          :value="`Logic sensor ${sensorProblem.sensorCode}: ${sensorProblem.sensorMessage ?? ''}`"
          data-test="logic-sensor"
        />
      </template>
    </PageHeader>
    <TabNav :items="tabs" :active="tab" label="Logic" />
    <LogicList v-if="tab === 'logics'" />
    <RunsTable v-else sync-url />
  </div>
</template>
