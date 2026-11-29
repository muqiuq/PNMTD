<script setup lang="ts">
import { computed } from 'vue'
import type { LogicStepResult } from '@/api/logic'
import { useSession } from '@/stores/session'
import { actionLabels, outcomeIcons, outcomeLabels } from './labels'

/**
 * A run's steps (docs/logic-plan.md §7.2, §8.4), a line each: the outcome's icon, the action, why ("Pushover: Ben Keller (fallback:
 * Anna is off) ✓"), and what it made, linked: a board message to Admin → Debug's open messages, where it can be withdrawn by hand;
 * a lounge notice to its place in the lounge; a checklist run, a ticket, the event it wrote.
 */
const props = defineProps<{ steps: LogicStepResult[]; endSteps?: LogicStepResult[] }>()
const session = useSession()
const debug = computed(() => session.can('System', 'Manage') || session.can('Boards', 'Message'))
const lines = computed(() => [
  ...props.steps.map((s) => ({ s, end: false })),
  ...(props.endSteps ?? []).map((s) => ({ s, end: true })),
])
const people = (s: LogicStepResult) =>
  (s.deliveries ?? []).map((d) => `${d.person}${d.as ? ` (${d.as})` : ''}${d.ok ? '' : ' ✗'}`).join(', ')
</script>

<template>
  <ul class="steps" data-test="run-steps">
    <li v-for="({ s, end }, i) in lines" :key="i" :class="`outcome-${(s.outcome ?? 'Done').toLowerCase()}`">
      <i
        :class="outcomeIcons[s.outcome ?? 'Done']"
        class="icon"
        :aria-label="outcomeLabels[s.outcome ?? 'Done']"
        :title="outcomeLabels[s.outcome ?? 'Done']"
      />
      <span>
        <span class="what"
          ><template v-if="end">Over: </template>{{ actionLabels[s.kind ?? 'BoardMessage']
          }}<template v-if="s.step"> (escalation {{ s.step }})</template>:</span
        >
        {{ s.detail || people(s) || outcomeLabels[s.outcome ?? 'Done'] }}
        <template v-if="s.detail && people(s)"
          ><span class="muted"> · {{ people(s) }}</span></template
        >
        <RouterLink
          v-if="s.boardMessageIds?.length && debug"
          :to="{ name: 'debug', hash: '#open-messages-title' }"
          class="link"
          >{{ s.boardMessageIds.length === 1 ? 'the message' : `${s.boardMessageIds.length} messages` }}</RouterLink
        >
        <RouterLink
          v-if="s.loungeMessageId && !s.removed"
          :to="{ name: 'lounge', hash: `#message-${s.loungeMessageId}` }"
          class="link"
          >in the lounge</RouterLink
        >
        <span v-if="s.removed" class="muted"> · removed from the lounge</span>
        <RouterLink
          v-if="s.checklistRunId"
          :to="{ name: 'checklist-run', params: { runId: s.checklistRunId } }"
          class="link"
          >the run</RouterLink
        >
        <RouterLink v-if="s.ticketId" :to="{ name: 'redmine-issue', params: { id: String(s.ticketId) } }" class="link"
          >#{{ s.ticketId }}</RouterLink
        >
      </span>
    </li>
    <li v-if="!lines.length" class="muted">No action ran.</li>
  </ul>
</template>

<style scoped>
.steps {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 2px;
  font-size: 0.9286rem;
}

.steps li {
  display: flex;
  gap: 6px;
  align-items: baseline;
}

.icon {
  font-size: 0.85rem;
}

.outcome-done .icon {
  color: var(--pnmt-ok);
}

.outcome-nobody .icon {
  color: var(--pnmt-warn);
}

.outcome-failed .icon {
  color: var(--pnmt-fail);
}

.outcome-skipped .icon {
  color: var(--pnmt-muted);
}

.what {
  font-weight: 500;
}

.link {
  margin-left: 6px;
}
</style>
