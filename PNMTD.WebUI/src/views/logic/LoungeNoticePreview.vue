<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Message from 'primevue/message'
import { computed } from 'vue'
import { logicApi, logicKeys, type BoardMessageKind } from '@/api/logic'
import MessageIcon from '@/boards/MessageIcon.vue'
import { kindNames } from '@/boards/messages'

/**
 * A lounge notice as the room shows it (docs/logic-plan.md §4.7): a card, "Logic · UPS on battery · 10:42", the title and the text, and
 * Open sensor. Above it the gap: everyone signed in reads the lounge, so it says how many of them lack Monitoring: View (a warning, not a
 * block); and that the lounge is closed when it is (the action is then skipped, without a warning, D12).
 */
const props = defineProps<{ kind: BoardMessageKind; title: string; text: string; logic: string; forVoices: boolean }>()

const audience = useQuery({
  queryKey: logicKeys.audience,
  queryFn: logicApi.loungeAudience,
  staleTime: 60_000,
  retry: false,
})
const time = computed(() =>
  new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit' }).format(new Date()),
)
const users = (n: number) => `${n} user${n === 1 ? '' : 's'}`
</script>

<template>
  <div class="lounge-preview">
    <Message
      v-if="audience.data.value?.closed"
      severity="secondary"
      :closable="false"
      size="small"
      data-test="lounge-closed"
    >
      The lounge is closed ({{ audience.data.value.closed }}): this action is skipped until it opens again.
    </Message>
    <Message
      v-if="audience.data.value && audience.data.value.withoutMonitoringView > 0"
      severity="warn"
      :closable="false"
      size="small"
      data-test="lounge-audience"
    >
      Everyone signed in reads the lounge. {{ audience.data.value.withoutMonitoringView }} of
      {{ users(audience.data.value.users) }} don't have Monitoring: View: they will read what this logic writes about
      these sensors.
    </Message>
    <p v-else-if="audience.data.value" class="muted small">
      Everyone signed in reads the lounge: {{ users(audience.data.value.users) }}, all with Monitoring: View.
    </p>
    <article class="notice" :data-kind="props.kind" data-test="logic-lounge-preview">
      <header class="head">
        <MessageIcon :kind="kind" class="icon" :data-kind="kind" />
        <span class="muted">Logic · {{ logic || 'This logic' }} · {{ time }}</span>
      </header>
      <div class="title">{{ title.trim() || kindNames[kind] }}</div>
      <div v-if="text.trim()" class="text">{{ text }}</div>
      <div class="foot">
        <span class="link">Open sensor</span>
        <span v-if="forVoices" class="muted small">The voices may take it up, after Jev's screening.</span>
      </div>
    </article>
  </div>
</template>

<style scoped>
.lounge-preview {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
  max-width: 560px;
}

.notice {
  border: 1px solid var(--pnmt-border);
  border-left: 4px solid #0d6efd;
  border-radius: var(--p-border-radius-md);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  background: var(--pnmt-panel);
}

.notice[data-kind='Alert'] {
  border-left-color: #dc3545;
}

.notice[data-kind='Warning'] {
  border-left-color: #e0a800;
}

.notice[data-kind='Maintenance'] {
  border-left-color: #6f42c1;
}

.notice[data-kind='Success'] {
  border-left-color: #198754;
}

.head {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  font-size: 0.857rem;
}

.icon {
  width: 1.1em;
  height: 1.1em;
}

.title {
  font-weight: 600;
  margin-top: 2px;
}

.text {
  white-space: pre-wrap;
}

.foot {
  display: flex;
  gap: var(--pnmt-space-3);
  align-items: center;
  margin-top: var(--pnmt-space-1);
}

.link {
  color: var(--p-primary-color);
  font-size: 0.857rem;
}

.small {
  font-size: 0.857rem;
}
</style>
