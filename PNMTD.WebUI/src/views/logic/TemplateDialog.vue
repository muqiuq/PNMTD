<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Dialog from 'primevue/dialog'
import ProgressSpinner from 'primevue/progressspinner'
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { logicApi, logicKeys, type LogicTemplate } from '@/api/logic'
import ErrorState from '@/components/ErrorState.vue'
import { withoutBlanks } from './draft'
import { sentence } from './sentence'
import SentenceText from './SentenceText.vue'

/**
 * New from a template (docs/logic-plan.md §8.1): the use cases of §3 (U1, U2, U3, U4, U6, U7, U8, U14, U15), each with its sentence;
 * one opens the editor with its blanks to fill.
 */
const visible = defineModel<boolean>('visible', { required: true })
const router = useRouter()
const templates = useQuery({
  queryKey: logicKeys.templates,
  queryFn: logicApi.templates,
  enabled: visible,
  staleTime: 300_000,
})
const list = computed(() => templates.data.value ?? [])
const said = (t: LogicTemplate) => sentence(withoutBlanks(t.definition), t.mode, { names: [] })
async function pick(t: LogicTemplate) {
  visible.value = false
  await router.push({ name: 'logic-new', query: { template: t.key } })
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    modal
    header="New from a template"
    :style="{ width: '44rem' }"
    data-test="logic-templates"
  >
    <ErrorState
      v-if="templates.isError.value"
      :error="templates.error.value"
      what="the templates"
      @retry="templates.refetch()"
    />
    <div v-else-if="!templates.data.value" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <ul v-else class="templates">
      <li v-for="t in list" :key="t.key">
        <button type="button" class="template" :data-test="`template-${t.key}`" @click="pick(t)">
          <span class="name">{{ t.name }}</span>
          <span class="muted">{{ t.description }}</span>
          <span class="said small"><SentenceText :segments="said(t)" /></span>
        </button>
      </li>
    </ul>
  </Dialog>
</template>

<style scoped>
.templates {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.template {
  display: flex;
  flex-direction: column;
  gap: 2px;
  width: 100%;
  text-align: left;
  background: var(--pnmt-panel);
  border: 1px solid var(--pnmt-border);
  border-radius: var(--p-border-radius-md);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  cursor: pointer;
  font: inherit;
  color: inherit;
}

.template:hover,
.template:focus-visible {
  border-color: var(--p-primary-color);
}

.name {
  font-weight: 600;
}

.said {
  margin-top: 2px;
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-4);
}

.small {
  font-size: 0.857rem;
}
</style>
