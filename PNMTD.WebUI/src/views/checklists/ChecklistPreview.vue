<script setup lang="ts">
import type { ChecklistItemKind, ChecklistPhoto } from '@/api/checklists'
import MarkdownView from '@/components/markdown/MarkdownView.vue'
import { photoLabels, rangeText } from './checklists'

/**
 * A checklist's sections and items read only (docs/checklists-plan.md §8.2), as a run will show them: the box or the field, the
 * unit and range, what is optional, N/A and photos, the help folded. The checklist's Overview and the editor's preview (§4.3).
 */
export interface PreviewItem {
  key: string
  text: string
  help?: string | null
  helpPage?: { id: string; title: string; number?: number | null } | null
  kind: ChecklistItemKind
  required: boolean
  notApplicableAllowed: boolean
  unit?: string | null
  min?: number | null
  max?: number | null
  photo: ChecklistPhoto
}

defineProps<{
  sections: readonly { key: string; title: string; help?: string | null; items: readonly PreviewItem[] }[]
}>()
</script>

<template>
  <div class="preview" data-test="checklist-preview">
    <section v-for="s in sections" :key="s.key" class="section">
      <h3>{{ s.title || 'Untitled section' }}</h3>
      <p v-if="s.help" class="muted help">{{ s.help }}</p>
      <ul>
        <li v-for="i in s.items" :key="i.key" class="item">
          <span v-if="i.kind === 'Check'" class="box" aria-hidden="true" />
          <span v-else class="field" aria-hidden="true">{{ i.kind === 'Value' ? (i.unit ?? '#') : 'Aa' }}</span>
          <div class="body">
            <div class="text">
              {{ i.text || 'Untitled item' }}
              <span v-if="!i.required" class="muted tag">optional</span>
            </div>
            <div class="muted small">
              <span v-if="i.kind === 'Value' && rangeText(i)">{{ rangeText(i) }}</span>
              <span v-if="i.notApplicableAllowed">N/A allowed</span>
              <span v-if="i.photo !== 'None'"
                ><i class="pi pi-camera" aria-hidden="true" /> {{ photoLabels[i.photo] }}</span
              >
              <RouterLink v-if="i.helpPage?.number" :to="{ name: 'kb-page', params: { number: i.helpPage.number } }"
                ><i class="pi pi-book" aria-hidden="true" /> {{ i.helpPage.title }}</RouterLink
              >
            </div>
            <details v-if="i.help" class="item-help">
              <summary>Help</summary>
              <MarkdownView :source="i.help" />
            </details>
          </div>
        </li>
        <li v-if="!s.items.length" class="muted">No items.</li>
      </ul>
    </section>
  </div>
</template>

<style scoped>
.preview {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-4);
}

h3 {
  margin: 0 0 var(--pnmt-space-2);
  font-size: 1rem;
}

.help {
  margin: 0 0 var(--pnmt-space-2);
  white-space: pre-wrap;
}

ul {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.item {
  display: flex;
  gap: var(--pnmt-space-3);
  align-items: flex-start;
}

.box {
  flex: none;
  width: 1.25rem;
  height: 1.25rem;
  border: 2px solid var(--pnmt-border);
  border-radius: 4px;
  margin-top: 0.1rem;
}

.field {
  flex: none;
  min-width: 1.25rem;
  padding: 0 0.3rem;
  border: 1px solid var(--pnmt-border);
  border-radius: 4px;
  font-size: 0.75rem;
  line-height: 1.25rem;
  text-align: center;
  color: var(--pnmt-muted);
}

.body {
  min-width: 0;
  flex: 1;
}

.text {
  overflow-wrap: anywhere;
}

.small {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-3);
  font-size: 0.857rem;
}

.tag {
  font-size: 0.786rem;
  margin-left: var(--pnmt-space-1);
}

.item-help summary {
  cursor: pointer;
  font-size: 0.857rem;
  color: var(--pnmt-muted);
}
</style>
