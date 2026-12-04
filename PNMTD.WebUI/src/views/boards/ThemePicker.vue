<script setup lang="ts">
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import { ref, watch } from 'vue'
import ChoiceTiles from '@/components/ChoiceTiles.vue'
import { themes } from '@/boards/themes/registry'
import '@/boards/board.css'
import '@/boards/themes/themes.css'

/**
 * The theme picker (docs/boards-plan.md §9.1), as panag's: a tile per theme in rows of five (ChoiceTiles), each preview drawn by its
 * own theme with no text (a strip at the top, a panel with two lines and an accent block), its name and line below. A click shows the
 * theme on the board's preview at once; Use theme keeps it in the draft.
 */
const visible = defineModel<boolean>('visible', { required: true })
const theme = defineModel<string>('theme', { required: true })
const emit = defineEmits<{ try: [id: string] }>()
const picked = ref(theme.value)
const before = ref(theme.value)
watch(visible, (open) => {
  if (open) {
    picked.value = theme.value
    before.value = theme.value
  }
})
function pick(id: string) {
  picked.value = id
  emit('try', id)
}
function use() {
  theme.value = picked.value
  visible.value = false
}
function cancel() {
  emit('try', before.value)
  visible.value = false
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    header="Theme"
    modal
    :style="{ width: 'min(72rem, 96vw)' }"
    @hide="picked !== theme && emit('try', theme)"
  >
    <ChoiceTiles
      :model-value="picked"
      :items="themes"
      label="Theme"
      name="board-theme"
      test-prefix="theme"
      @update:model-value="pick"
    >
      <template #preview="{ item }">
        <span class="board board-theme-preview" :data-board-theme="item.id" aria-hidden="true">
          <span class="board-header board-theme-strip" />
          <span class="board-element board-theme-card">
            <span class="board-theme-line" />
            <span class="board-theme-line board-theme-highlight" />
            <span class="board-theme-accent" />
          </span>
        </span>
      </template>
    </ChoiceTiles>
    <template #footer>
      <Button label="Cancel" severity="secondary" text @click="cancel" />
      <Button label="Use theme" data-test="use-theme" @click="use" />
    </template>
  </Dialog>
</template>
