<script setup lang="ts">
import { computed } from 'vue'
import type { BoardItem } from '@/api/boards'
import type { BoardMessageKind } from '@/api/logic'
import MessageBox from '@/boards/MessageBox.vue'
import { kindNames, type ShownMessage } from '@/boards/messages'
import { boardTime } from '@/boards/time'
import '@/boards/board.css'
import '@/boards/themes/themes.css'

/**
 * A board message's box as a board would show it (docs/logic-plan.md §8.2), in the first board's theme: the board app's own MessageBox,
 * still, as Admin → Debug's Send a board message draws its preview (BoardMessagePanel.vue). The texts come filled with sample values.
 */
const props = defineProps<{
  kind: BoardMessageKind
  title: string
  text: string
  seconds: number
  from: string
  board: BoardItem | null
  timeZone: string | null
}>()

const time = computed(() => boardTime(props.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone))
const sample = computed<ShownMessage>(() => {
  const now = Date.now()
  return {
    id: 'logic-sample',
    kind: props.kind,
    title: props.title.trim() || kindNames[props.kind],
    text: props.text.trim() || null,
    from: props.from,
    sentAt: new Date(now).toISOString(),
    seconds: props.seconds,
    remainingSeconds: props.seconds,
    endsAt: now + props.seconds * 1000,
  }
})
</script>

<template>
  <div class="message-preview">
    <div
      class="board"
      :data-board-theme="board?.theme ?? 'default'"
      data-fit="true"
      data-motion="false"
      data-test="logic-board-preview"
    >
      <div class="board-main">
        <MessageBox :messages="[sample]" :size="board?.messageSize ?? 'Large'" :time="time" still />
      </div>
    </div>
  </div>
</template>

<style scoped>
.message-preview {
  width: 100%;
  max-width: 560px;
  aspect-ratio: 16 / 9;
  border: 1px solid var(--pnmt-border);
  border-radius: 6px;
  overflow: hidden;
}

.message-preview .board {
  height: 100%;
}
</style>
