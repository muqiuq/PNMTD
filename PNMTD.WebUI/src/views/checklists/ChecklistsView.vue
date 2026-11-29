<script setup lang="ts">
import { computed } from 'vue'
import { useRoute } from 'vue-router'
import PageHeader from '@/components/PageHeader.vue'
import TabNav from '@/components/TabNav.vue'
import { useSession } from '@/stores/session'
import ChecklistSettingsTab from './ChecklistSettingsTab.vue'
import ChecklistsTab from './ChecklistsTab.vue'
import LogTab from './LogTab.vue'
import RunsTable from './RunsTable.vue'
import TodayTab from './TodayTab.vue'

/**
 * Operations → Checklists (docs/checklists-plan.md §8.1): Today, the checklists, every run, the shift log and the settings. Today is
 * everyone's (a run's assignee needs no right, §10.1); the rest needs Checklists: View, which reads the settings too (§12); Manage
 * changes them.
 */
const route = useRoute()
const session = useSession()
const view = computed(() => session.can('Checklists', 'View'))
const item = (key: string, label: string) => ({
  key,
  label,
  to: { name: 'checklists', params: { tab: key === 'today' ? '' : key } },
})
const tabs = computed(() => [
  item('today', 'Today'),
  ...(view.value
    ? [item('checklists', 'Checklists'), item('runs', 'Runs'), item('log', 'Log'), item('settings', 'Settings')]
    : []),
])
const tab = computed(() => {
  const asked = typeof route.params.tab === 'string' && route.params.tab ? route.params.tab : 'today'
  return tabs.value.some((t) => t.key === asked) ? asked : 'today'
})
</script>

<template>
  <div class="page">
    <PageHeader title="Checklists" :crumbs="[{ label: 'Operations' }]" />
    <TabNav :items="tabs" :active="tab" label="Checklists" />
    <TodayTab v-if="tab === 'today'" />
    <ChecklistsTab v-else-if="tab === 'checklists'" />
    <RunsTable v-else-if="tab === 'runs'" sync-url />
    <LogTab v-else-if="tab === 'log'" />
    <ChecklistSettingsTab v-else-if="tab === 'settings'" />
  </div>
</template>
