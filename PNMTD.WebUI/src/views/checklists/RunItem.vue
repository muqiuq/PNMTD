<script setup lang="ts">
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import { computed, ref, watch } from 'vue'
import type { ChecklistItemOutcome, ChecklistRunItem, ChecklistRunItemRequest } from '@/api/checklists'
import MarkdownView from '@/components/markdown/MarkdownView.vue'
import { clock, itemRequest, outOfRange, rangeText } from './checklists'

/**
 * One item of a run (docs/checklists-plan.md §5.2), phone first: a large box for a Check (*More* for not applicable with a reason,
 * or a problem with its note), a field with its unit and the last run's value for a Value (out of its range a problem, with a
 * note), a field for a Text; on every item a one-line comment, the help folded, its help page, and its photo. Each change is
 * emitted at once as the whole item, which the run saves with who and when; a field being typed in keeps its text while the run
 * refreshes around it.
 */
const props = defineProps<{ item: ChecklistRunItem; canFill: boolean; saving: boolean; canReadPages: boolean }>()
const emit = defineEmits<{
  change: [request: ChecklistRunItemRequest]
  photo: [file: File]
  removePhoto: [fileId: string]
  helpPage: [number: number]
}>()

const entry = computed(() => props.item.entry)
const outcome = computed(() => entry.value?.outcome ?? null)
const value = ref(entry.value?.value ?? '')
const comment = ref(entry.value?.comment ?? '')
const editingValue = ref(false)
const editingComment = ref(false)
watch(
  () => props.item.entry,
  (e) => {
    if (!editingValue.value) value.value = e?.value ?? ''
    if (!editingComment.value) comment.value = e?.comment ?? ''
  },
)
const showComment = ref(!!entry.value?.comment)
// Not applicable or a problem by hand: its reason or note, asked for before it is saved.
const asking = ref<ChecklistItemOutcome | null>(null)
const reason = ref('')
const more = ref(false)

const hot = computed(() => outOfRange(props.item, value.value || null))
const needsNote = computed(() => outcome.value === 'Problem' && !(entry.value?.comment ?? '').trim())
const id = computed(() => `run-item-${props.item.key}`)

function send(change: Parameters<typeof itemRequest>[1]) {
  if (!props.canFill) return
  emit('change', itemRequest(props.item, change))
}
function toggle() {
  send({ outcome: outcome.value === 'Done' ? null : 'Done' })
}
function saveValue() {
  editingValue.value = false
  const next = value.value.trim()
  if (next === (entry.value?.value ?? '') && outcome.value !== 'NotApplicable') return
  // A value typed in ends not applicable; a problem by hand stays one.
  send({
    value: next || null,
    outcome: outcome.value === 'Problem' && !outOfRange(props.item, entry.value?.value ?? null) ? 'Problem' : null,
  })
  if (outOfRange(props.item, next || null)) showComment.value = true
}
function saveComment() {
  editingComment.value = false
  if (comment.value.trim() === (entry.value?.comment ?? '')) return
  send({ comment: comment.value.trim() || null })
}
function ask(kind: ChecklistItemOutcome) {
  more.value = false
  asking.value = kind
  reason.value = entry.value?.comment ?? ''
  setTimeout(() => document.getElementById(`${id.value}-reason`)?.focus())
}
function confirm() {
  if (!reason.value.trim() || !asking.value) return
  comment.value = reason.value.trim()
  showComment.value = true
  send({
    outcome: asking.value,
    comment: reason.value.trim(),
    value: asking.value === 'NotApplicable' ? null : value.value.trim() || null,
  })
  asking.value = null
}
function clear() {
  more.value = false
  send({ outcome: null, value: props.item.kind === 'Check' ? null : value.value.trim() || null })
}
function pickPhoto(event: Event) {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]
  if (file) emit('photo', file)
  input.value = ''
}
</script>

<template>
  <li
    class="run-item"
    :class="{
      done: outcome === 'Done',
      na: outcome === 'NotApplicable',
      problem: outcome === 'Problem' || hot,
    }"
    :data-test="`run-item-${item.key}`"
    :data-outcome="outcome ?? 'none'"
  >
    <div class="row">
      <button
        v-if="item.kind === 'Check'"
        type="button"
        class="box"
        role="checkbox"
        :aria-checked="outcome === 'Done'"
        :aria-labelledby="`${id}-text`"
        :disabled="!canFill"
        data-test="run-item-box"
        @click="toggle"
      >
        <i v-if="outcome === 'Done'" class="pi pi-check" aria-hidden="true" />
        <i v-else-if="outcome === 'NotApplicable'" class="pi pi-minus" aria-hidden="true" />
        <i v-else-if="outcome === 'Problem'" class="pi pi-exclamation-triangle" aria-hidden="true" />
      </button>
      <span v-else class="kind-mark" aria-hidden="true">
        <i
          :class="
            outcome === 'Done'
              ? 'pi pi-check'
              : outcome === 'Problem'
                ? 'pi pi-exclamation-triangle'
                : outcome === 'NotApplicable'
                  ? 'pi pi-minus'
                  : 'pi pi-pencil'
          "
        />
      </span>
      <div class="body">
        <label
          :id="`${id}-text`"
          class="text"
          :for="item.kind === 'Check' ? undefined : `${id}-value`"
          @click="item.kind === 'Check' && toggle()"
        >
          {{ item.text }}
          <span v-if="!item.required" class="muted optional">optional</span>
        </label>
        <div v-if="item.kind !== 'Check'" class="value">
          <InputText
            :id="`${id}-value`"
            v-model="value"
            :inputmode="item.kind === 'Value' ? 'decimal' : 'text'"
            :disabled="!canFill || outcome === 'NotApplicable'"
            :invalid="hot"
            :placeholder="item.kind === 'Value' ? rangeText(item) || 'A number' : 'Answer'"
            :maxlength="500"
            data-test="run-item-value"
            @focus="editingValue = true"
            @blur="saveValue"
            @keydown.enter.prevent="($event.target as HTMLInputElement).blur()"
          />
          <span v-if="item.unit" class="unit">{{ item.unit }}</span>
        </div>
        <div class="meta muted">
          <span v-if="item.kind === 'Value' && (item.min !== null || item.max !== null)">{{ rangeText(item) }}</span>
          <span v-if="item.lastValue" data-test="run-item-last"
            >Last: {{ item.lastValue.value }}{{ item.unit ? ` ${item.unit}` : '' }}</span
          >
          <span v-if="outcome === 'NotApplicable'" class="tag">Not applicable</span>
          <span v-if="outcome === 'Problem' || hot" class="tag problem-tag">{{
            hot ? 'Out of range: a problem' : 'Problem'
          }}</span>
          <span v-if="entry?.outcome && entry.byName">{{ entry.byName }} · {{ clock(entry.at) }}</span>
        </div>
      </div>
      <Button
        v-if="canFill"
        icon="pi pi-ellipsis-v"
        text
        rounded
        severity="secondary"
        class="more-button"
        :aria-label="`More for ${item.text}`"
        :aria-expanded="more"
        data-test="run-item-more"
        @click="more = !more"
      />
    </div>

    <div v-if="more && canFill" class="more" role="group" :aria-label="`More for ${item.text}`">
      <Button
        v-if="item.notApplicableAllowed"
        label="Not applicable…"
        size="small"
        severity="secondary"
        outlined
        data-test="run-item-na"
        @click="ask('NotApplicable')"
      />
      <Button
        label="Problem…"
        icon="pi pi-exclamation-triangle"
        size="small"
        severity="warn"
        outlined
        data-test="run-item-problem"
        @click="ask('Problem')"
      />
      <Button
        v-if="!showComment"
        label="Comment"
        icon="pi pi-comment"
        size="small"
        severity="secondary"
        outlined
        data-test="run-item-comment-open"
        @click="((showComment = true), (more = false))"
      />
      <Button v-if="outcome" label="Clear" size="small" severity="secondary" text @click="clear" />
    </div>

    <form v-if="asking" class="ask" @submit.prevent="confirm">
      <label :for="`${id}-reason`">{{
        asking === 'NotApplicable' ? 'Why it doesn’t apply' : 'What’s the problem'
      }}</label>
      <div class="ask-row">
        <InputText :id="`${id}-reason`" v-model="reason" maxlength="200" fluid data-test="run-item-reason" />
        <Button type="submit" label="Save" size="small" :disabled="!reason.trim()" data-test="run-item-reason-save" />
        <Button label="Cancel" size="small" text severity="secondary" @click="asking = null" />
      </div>
    </form>

    <div v-if="canFill && (showComment || needsNote || hot)" class="comment">
      <InputText
        :id="`${id}-comment`"
        v-model="comment"
        :placeholder="needsNote || hot ? 'What’s wrong (needed to complete)' : 'A comment (one line, optional)'"
        :invalid="needsNote"
        :disabled="!canFill"
        maxlength="200"
        fluid
        :aria-label="`Comment on ${item.text}`"
        data-test="run-item-comment"
        @focus="editingComment = true"
        @blur="saveComment"
        @keydown.enter.prevent="($event.target as HTMLInputElement).blur()"
      />
    </div>
    <p v-else-if="entry?.comment" class="comment-text muted">{{ entry.comment }}</p>

    <div v-if="item.photo !== 'None'" class="photo">
      <a v-if="entry?.photo" :href="entry.photo.url" target="_blank" rel="noopener" class="thumb">
        <img :src="entry.photo.url" :alt="`Photo for ${item.text}`" loading="lazy" />
      </a>
      <label v-if="canFill" class="p-button p-button-sm p-button-secondary p-button-outlined photo-button">
        <i class="pi pi-camera" aria-hidden="true" />
        <span>{{ entry?.photo ? 'Replace photo' : item.photo === 'Required' ? 'Photo (required)' : 'Photo' }}</span>
        <input
          type="file"
          accept="image/*"
          capture="environment"
          class="sr-only"
          data-test="run-item-photo"
          @change="pickPhoto"
        />
      </label>
      <Button
        v-if="canFill && entry?.photo"
        icon="pi pi-times"
        text
        size="small"
        severity="secondary"
        :aria-label="`Remove the photo of ${item.text}`"
        @click="emit('removePhoto', entry.photo.id)"
      />
    </div>

    <details v-if="item.help" class="help">
      <summary>How to check it</summary>
      <MarkdownView :source="item.help" />
    </details>
    <button
      v-if="item.helpPage?.number && canReadPages"
      type="button"
      class="link help-page"
      data-test="run-item-help-page"
      @click="emit('helpPage', item.helpPage.number)"
    >
      <i class="pi pi-book" aria-hidden="true" /> {{ item.helpPage.title }}
    </button>
  </li>
</template>

<style scoped>
.run-item {
  list-style: none;
  padding: var(--pnmt-space-3) 0;
  border-bottom: 1px solid var(--pnmt-border);
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.run-item:last-child {
  border-bottom: 0;
}

.row {
  display: flex;
  align-items: flex-start;
  gap: var(--pnmt-space-3);
}

/* Large touch targets (§13): 44 px. */
.box {
  flex: none;
  width: 2.75rem;
  height: 2.75rem;
  border: 2px solid var(--pnmt-border);
  border-radius: 8px;
  background: var(--pnmt-panel);
  color: var(--pnmt-text);
  font-size: 1.3rem;
  display: grid;
  place-items: center;
  cursor: pointer;
}

.box:disabled {
  cursor: default;
}

.box:focus-visible {
  outline: 2px solid var(--p-primary-color);
  outline-offset: 2px;
}

.done .box {
  background: var(--pnmt-ok);
  border-color: var(--pnmt-ok);
  color: #fff;
}

.na .box {
  border-style: dashed;
  color: var(--pnmt-muted);
}

.problem .box {
  border-color: var(--pnmt-warn);
  color: var(--pnmt-warn);
}

.kind-mark {
  flex: none;
  width: 2.75rem;
  display: grid;
  place-items: center;
  height: 2.75rem;
  color: var(--pnmt-muted);
}

.done .kind-mark {
  color: var(--pnmt-ok);
}

.problem .kind-mark {
  color: var(--pnmt-warn);
}

.body {
  flex: 1;
  min-width: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.text {
  font-size: 1rem;
  line-height: 1.4;
  padding-top: 0.6rem;
  overflow-wrap: anywhere;
  cursor: default;
}

.optional {
  font-size: 0.786rem;
  margin-left: var(--pnmt-space-1);
}

.value {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.value .p-inputtext {
  flex: 1;
  min-width: 0;
  max-width: 16rem;
  min-height: 2.75rem;
  font-size: 1rem;
}

.unit {
  color: var(--pnmt-muted);
}

.meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1) var(--pnmt-space-3);
  font-size: 0.857rem;
}

.problem-tag {
  color: var(--pnmt-warn);
  font-weight: 600;
}

.more-button {
  flex: none;
  width: 2.75rem;
  height: 2.75rem;
}

.more,
.photo {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-2);
  padding-left: calc(2.75rem + var(--pnmt-space-3));
}

.more .p-button,
.photo-button {
  min-height: 2.75rem;
}

.ask,
.comment,
.comment-text,
.help,
.help-page {
  margin: 0;
  padding-left: calc(2.75rem + var(--pnmt-space-3));
}

.ask {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.ask-row {
  display: flex;
  gap: var(--pnmt-space-2);
  align-items: center;
}

.comment .p-inputtext {
  min-height: 2.75rem;
}

.photo-button {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  cursor: pointer;
}

.thumb img {
  display: block;
  width: 4.5rem;
  height: 4.5rem;
  object-fit: cover;
  border-radius: 6px;
  border: 1px solid var(--pnmt-border);
}

.help summary {
  cursor: pointer;
  color: var(--pnmt-muted);
  font-size: 0.857rem;
  min-height: 2rem;
  display: flex;
  align-items: center;
}

.link {
  background: none;
  border: 0;
  color: var(--p-primary-color);
  text-align: left;
  font: inherit;
  font-size: 0.857rem;
  cursor: pointer;
  min-height: 2rem;
}

@media (max-width: 599px) {
  .more,
  .photo,
  .ask,
  .comment,
  .comment-text,
  .help,
  .help-page {
    padding-left: 0;
  }
}
</style>
