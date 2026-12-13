<script setup lang="ts">
import Button from 'primevue/button'
import { ref } from 'vue'
import type { S } from '@/api/resources'
import RelativeTime from '@/components/RelativeTime.vue'
import { caseLink } from './access'

/**
 * Cookie's notes on a host or a sensor (docs/cookie-object-notes-plan.md §6): one row per note, newest first, with its date,
 * a link to its case for readers with Cookie: Use, and Remove for Monitoring: Edit. Hidden when there is nothing to show.
 * `collapsible` (the host page, docs/more-features-2-plan.md §2): the header folds it, and each visit starts folded, with the count.
 */
const props = defineProps<{
  notes: S['CookieObjectNoteItem'][]
  canRemove: boolean
  canLinkCase: boolean
  collapsible?: boolean
}>()
const emit = defineEmits<{ remove: [note: S['CookieObjectNoteItem']] }>()
const folded = ref(props.collapsible)
</script>

<template>
  <section v-if="notes.length" class="panel" aria-labelledby="cookie-notes-title">
    <button
      v-if="collapsible"
      type="button"
      class="panel-header fold"
      :aria-expanded="!folded"
      @click="folded = !folded"
    >
      <i class="pi" :class="folded ? 'pi-chevron-right' : 'pi-chevron-down'" aria-hidden="true" />
      <span id="cookie-notes-title">Cookie's notes</span>
      <span v-if="folded" class="muted count">{{ notes.length }}</span>
    </button>
    <div v-else id="cookie-notes-title" class="panel-header">Cookie's notes</div>
    <ul v-if="!folded" class="panel-body notes">
      <li v-for="note in notes" :key="note.id" class="note">
        <div class="meta muted small">
          <RelativeTime :value="note.at" />
          <template v-if="note.caseId && canLinkCase">
            ·
            <RouterLink :to="caseLink(note.caseId)">{{
              note.caseTitle ? `Case: ${note.caseTitle}` : 'Its case'
            }}</RouterLink>
          </template>
          <Button
            v-if="canRemove"
            icon="pi pi-times"
            text
            rounded
            size="small"
            severity="secondary"
            :aria-label="`Remove Cookie's note`"
            class="remove"
            @click="emit('remove', note)"
          />
        </div>
        <p class="text">{{ note.text }}</p>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.fold {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  width: 100%;
  border: none;
  background: none;
  font: inherit;
  color: inherit;
  text-align: left;
  cursor: pointer;
}

.fold .pi {
  font-size: 0.75rem;
}

.count {
  margin-left: auto;
}

.notes {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.note {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.meta {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-1);
}

.remove {
  margin-left: auto;
}

.text {
  margin: 0;
  white-space: pre-wrap;
}
</style>
