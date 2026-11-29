<script setup lang="ts">
import Button from 'primevue/button'
import { computed } from 'vue'
import MessageIcon from '@/boards/MessageIcon.vue'
import { kindNames, type BoardMessageKind } from '@/boards/messages'
import { useSession } from '@/stores/session'
import LoungeLine from './LoungeLine.vue'
import { commentable, isEndLine, noticeHead, timeOf, type LoungeMessage } from './loungeFormat'

/**
 * A logic's notice in the lounge (docs/logic-plan.md §4.7): a card in the board messages' kind colour and icon, with
 * "Logic · UPS on battery · 10:42", the title, the text as plain text (never Markdown or chips: it comes from a device or a
 * mail), and Open sensor for whoever has Monitoring: View. The line its logic added when it was over stands under it in
 * Success's colour, as a comment stands under its message; people's comments on it below that. Refused by Jev, it looks like a
 * refused person's line; removed, it keeps its place. An end line whose card isn't loaded stands alone.
 */
const props = withDefaults(
  defineProps<{
    message: LoungeMessage
    cookieName: string
    ends?: LoungeMessage[]
    comments?: LoungeMessage[]
    canComment?: boolean
  }>(),
  { ends: () => [], comments: () => [], canComment: false },
)
const emit = defineEmits<{ comment: [message: LoungeMessage] }>()
const session = useSession()
const m = computed(() => props.message)
const kind = computed<BoardMessageKind>(() => m.value.noticeKind ?? 'Information')
const sensor = computed(() =>
  m.value.sensorId && !m.value.removed && session.can('Monitoring', 'View')
    ? { name: 'sensor', params: { id: m.value.sensorId } }
    : null,
)
</script>

<template>
  <div v-if="isEndLine(message)" class="end alone small" :data-id="message.id">
    <MessageIcon kind="Success" class="end-icon" />
    <span>
      <strong>{{ noticeHead(message) }}</strong>:
      <em v-if="message.removed" class="muted">Removed by an admin</em>
      <span v-else class="plain">{{ message.text }}</span>
    </span>
  </div>
  <article
    v-else
    class="notice"
    :class="{ refused: message.refused }"
    :data-kind="kind"
    :data-id="message.id"
    :aria-label="`${kindNames[kind]}: ${noticeHead(message)}`"
  >
    <span class="icon" role="img" :aria-label="kindNames[kind]" :title="kindNames[kind]">
      <MessageIcon :kind="kind" class="kind-icon" />
    </span>
    <div class="body">
      <div class="who small">
        <strong>{{ noticeHead(message) }}</strong>
        <span v-if="message.takenById != null" class="taken muted" title="Cookie and Seraph took it up"
          >· taken up</span
        >
      </div>
      <em v-if="message.removed" class="muted">Removed by an admin</em>
      <div v-else class="content" :class="{ refused: message.refused }">
        <div class="title">{{ message.title }}</div>
        <div v-if="message.text" class="plain">{{ message.text }}</div>
      </div>
      <div v-if="message.refused" class="muted small">
        <i class="pi pi-ban" aria-hidden="true" /> Cookie and Seraph didn't read this one.
      </div>
      <RouterLink v-if="sensor" :to="sensor" class="open small">
        <i class="pi pi-gauge" aria-hidden="true" /> Open sensor
      </RouterLink>
      <div v-for="e in ends" :key="e.id" class="end small" :data-id="e.id">
        <span class="arrow" aria-hidden="true">↳</span>
        <MessageIcon kind="Success" class="end-icon" />
        <em v-if="e.removed" class="muted">Removed by an admin</em>
        <span v-else class="plain">{{ e.text }}</span>
        <span class="muted">{{ timeOf(e.at) }}</span>
      </div>
      <div v-if="comments.length" class="comments">
        <LoungeLine v-for="c in comments" :key="c.id" :message="c" :cookie-name="cookieName" />
      </div>
      <Button
        v-if="canComment && commentable(message)"
        label="Comment"
        icon="pi pi-reply"
        text
        size="small"
        class="comment-action"
        aria-label="Comment on the notice"
        @click="emit('comment', message)"
      />
    </div>
  </article>
</template>

<style scoped>
/* The board messages' kind colours (docs/board-messages-plan.md §4.1), as Admin → Debug's preview shows them. */
.notice {
  --notice-colour: #0d6efd;
  display: flex;
  gap: var(--pnmt-space-2);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border: 1px solid color-mix(in srgb, var(--notice-colour) 35%, var(--pnmt-border));
  border-left: 4px solid var(--notice-colour);
  border-radius: 6px;
  background: color-mix(in srgb, var(--notice-colour) 7%, transparent);
}

.notice[data-kind='Alert'] {
  --notice-colour: #dc3545;
}

.notice[data-kind='Warning'] {
  --notice-colour: #e0a800;
}

.notice[data-kind='Maintenance'] {
  --notice-colour: #6f42c1;
}

.notice[data-kind='Success'] {
  --notice-colour: #198754;
}

.icon {
  flex: none;
  display: inline-flex;
  padding-top: 2px;
}

.kind-icon {
  width: 1.5rem;
  height: 1.5rem;
  color: var(--notice-colour);
}

.body {
  flex: 1;
  min-width: 0;
}

.title {
  font-weight: 600;
}

.plain {
  white-space: pre-wrap;
  word-break: break-word;
}

.content.refused {
  opacity: 0.55;
}

.notice.refused {
  border-style: dashed;
  border-left-style: solid;
}

.taken {
  margin-left: 4px;
}

.open {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  margin-top: 2px;
}

/* The end line (§4.7): in Success's colour, under its card. */
.end {
  display: flex;
  align-items: center;
  gap: 4px;
  margin-top: var(--pnmt-space-1);
  color: var(--pnmt-ok);
}

.end.alone {
  margin: 0;
  align-items: flex-start;
}

.end-icon {
  flex: none;
  width: 1em;
  height: 1em;
  color: #198754;
}

.arrow {
  color: var(--pnmt-border);
}

.comments {
  margin-top: var(--pnmt-space-1);
}

.comment-action {
  margin-top: 2px;
  padding: 0 4px;
}

.small {
  font-size: 0.857rem;
}
</style>
