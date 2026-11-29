<script setup lang="ts">
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import InputText from 'primevue/inputtext'
import Select from 'primevue/select'
import Textarea from 'primevue/textarea'
import { ref } from 'vue'
import { checklistsApi } from '@/api/checklists'
import LinkPicker, { type LinkTarget } from '@/views/kb/LinkPicker.vue'
import {
  kindLabels,
  moveItem,
  moveSection,
  newItem,
  newSection,
  photoLabels,
  stepItem,
  stepSection,
  type DraftItem,
  type DraftSection,
} from './checklists'

/**
 * The editor's sections and items (docs/checklists-plan.md §4.1, §4.3): each item's fields in place, more of them folded; sections
 * and items reordered by dragging, or by the arrows (a phone, a keyboard), an item over a section's edge into the next. 1 to 30
 * sections, at most 200 items. The draft is the view's own copy: nothing here touches a query's data.
 */
const sections = defineModel<DraftSection[]>({ required: true })
defineProps<{ problems: Record<string, string> }>()

const kinds = (Object.keys(kindLabels) as (keyof typeof kindLabels)[]).map((value) => ({
  value,
  label: kindLabels[value],
}))
const photos = (Object.keys(photoLabels) as (keyof typeof photoLabels)[]).map((value) => ({
  value,
  label: photoLabels[value],
}))
const open = ref<Record<string, boolean>>({})
const sectionHelp = ref<Record<string, boolean>>({})

function addItem(s: DraftSection) {
  const item = newItem()
  s.items.push(item)
  setTimeout(() => document.getElementById(`item-${item.uid}`)?.focus())
}
function addSection() {
  const s = newSection()
  sections.value.push(s)
  setTimeout(() => document.getElementById(`section-${s.uid}`)?.focus())
}
const removeItem = (s: DraftSection, i: DraftItem) => (s.items = s.items.filter((x) => x.uid !== i.uid))
const removeSection = (s: DraftSection) => (sections.value = sections.value.filter((x) => x.uid !== s.uid))
const pickHelpPage = (i: DraftItem, target: LinkTarget) =>
  (i.helpPage = { id: target.id, title: target.name, number: target.number ?? null })

// --- drag and drop ------------------------------------------------------------------------------------------------------
const dragging = ref<{ kind: 'item' | 'section'; uid: string } | null>(null)
function dragStart(event: DragEvent, kind: 'item' | 'section', uid: string) {
  dragging.value = { kind, uid }
  event.dataTransfer?.setData('text/plain', `${kind}:${uid}`)
  if (event.dataTransfer) event.dataTransfer.effectAllowed = 'move'
  event.stopPropagation()
}
function dropItem(event: DragEvent, section: number, index: number) {
  if (dragging.value?.kind !== 'item') return
  event.preventDefault()
  event.stopPropagation()
  sections.value = moveItem(sections.value, dragging.value.uid, section, index)
  dragging.value = null
}
function dropSection(event: DragEvent, index: number) {
  if (dragging.value?.kind === 'item') {
    dropItem(event, index, sections.value[index]?.items.length ?? 0)
    return
  }
  if (dragging.value?.kind !== 'section') return
  event.preventDefault()
  sections.value = moveSection(sections.value, dragging.value.uid, index)
  dragging.value = null
}
</script>

<template>
  <div class="editor" data-test="checklist-editor">
    <section
      v-for="(s, si) in sections"
      :key="s.uid"
      class="section panel"
      :class="{ dragging: dragging?.uid === s.uid }"
      :data-test="`section-${si}`"
      @dragover.prevent
      @drop="dropSection($event, si)"
    >
      <header class="section-head">
        <span
          class="handle"
          draggable="true"
          title="Drag to move the section"
          aria-hidden="true"
          @dragstart="dragStart($event, 'section', s.uid)"
          @dragend="dragging = null"
          ><i class="pi pi-bars"
        /></span>
        <InputText
          :id="`section-${s.uid}`"
          v-model="s.title"
          class="title"
          placeholder="Section, e.g. Monitoring"
          :invalid="!!problems[s.uid]"
          :aria-label="`Section ${si + 1}: title`"
          maxlength="100"
        />
        <Button
          icon="pi pi-question-circle"
          text
          size="small"
          :severity="s.help ? undefined : 'secondary'"
          :aria-label="`Help of section ${si + 1}`"
          :aria-pressed="!!sectionHelp[s.uid]"
          @click="sectionHelp[s.uid] = !sectionHelp[s.uid]"
        />
        <Button
          icon="pi pi-arrow-up"
          text
          size="small"
          severity="secondary"
          :disabled="si === 0"
          :aria-label="`Move section ${si + 1} up`"
          @click="sections = stepSection(sections, s.uid, -1)"
        />
        <Button
          icon="pi pi-arrow-down"
          text
          size="small"
          severity="secondary"
          :disabled="si === sections.length - 1"
          :aria-label="`Move section ${si + 1} down`"
          @click="sections = stepSection(sections, s.uid, 1)"
        />
        <Button
          icon="pi pi-trash"
          text
          size="small"
          severity="danger"
          :disabled="sections.length === 1"
          :aria-label="`Remove section ${si + 1}`"
          @click="removeSection(s)"
        />
      </header>
      <small v-if="problems[s.uid]" class="field-error">{{ problems[s.uid] }}</small>
      <Textarea
        v-if="sectionHelp[s.uid] || s.help"
        v-model="s.help"
        class="section-help"
        auto-resize
        rows="2"
        placeholder="Help for the whole section (optional)"
        :aria-label="`Section ${si + 1}: help`"
      />
      <ul class="items">
        <li
          v-for="(i, ii) in s.items"
          :key="i.uid"
          class="item"
          :class="{ dragging: dragging?.uid === i.uid }"
          :data-test="`item-${si}-${ii}`"
          @dragover.prevent
          @drop="dropItem($event, si, ii)"
        >
          <div class="item-row">
            <span
              class="handle"
              draggable="true"
              title="Drag to move the item"
              aria-hidden="true"
              @dragstart="dragStart($event, 'item', i.uid)"
              @dragend="dragging = null"
              ><i class="pi pi-bars"
            /></span>
            <InputText
              :id="`item-${i.uid}`"
              v-model="i.text"
              class="text"
              placeholder="What to check, e.g. Last night's backups succeeded"
              :invalid="!!problems[i.uid]"
              :aria-label="`Item ${ii + 1} of section ${si + 1}`"
              maxlength="200"
            />
            <Select
              v-model="i.kind"
              :options="kinds"
              option-label="label"
              option-value="value"
              size="small"
              class="kind"
              :aria-label="`Kind of item ${ii + 1}`"
            />
            <label class="check" :title="i.required ? 'Required to complete' : 'Optional'">
              <Checkbox v-model="i.required" binary :input-id="`req-${i.uid}`" />
              <span>Required</span>
            </label>
            <span class="buttons">
              <Button
                icon="pi pi-sliders-h"
                text
                size="small"
                :severity="open[i.uid] ? undefined : 'secondary'"
                :aria-label="`More of item ${ii + 1}`"
                :aria-expanded="!!open[i.uid]"
                data-test="item-more"
                @click="open[i.uid] = !open[i.uid]"
              />
              <Button
                icon="pi pi-arrow-up"
                text
                size="small"
                severity="secondary"
                :disabled="si === 0 && ii === 0"
                :aria-label="`Move item ${ii + 1} up`"
                @click="sections = stepItem(sections, i.uid, -1)"
              />
              <Button
                icon="pi pi-arrow-down"
                text
                size="small"
                severity="secondary"
                :disabled="si === sections.length - 1 && ii === s.items.length - 1"
                :aria-label="`Move item ${ii + 1} down`"
                @click="sections = stepItem(sections, i.uid, 1)"
              />
              <Button
                icon="pi pi-times"
                text
                size="small"
                severity="secondary"
                :aria-label="`Remove item ${ii + 1}`"
                @click="removeItem(s, i)"
              />
            </span>
          </div>
          <small v-if="problems[i.uid]" class="field-error">{{ problems[i.uid] }}</small>
          <div v-if="i.kind === 'Value'" class="value-row">
            <InputText
              v-model="i.unit"
              size="small"
              placeholder="Unit, e.g. °C"
              :aria-label="`Unit of item ${ii + 1}`"
              maxlength="20"
            />
            <InputText
              v-model="i.min"
              size="small"
              placeholder="From"
              inputmode="decimal"
              :aria-label="`Minimum of item ${ii + 1}`"
            />
            <span class="muted">to</span>
            <InputText
              v-model="i.max"
              size="small"
              placeholder="To"
              inputmode="decimal"
              :aria-label="`Maximum of item ${ii + 1}`"
            />
            <small class="muted">A value outside is a problem.</small>
          </div>
          <div v-if="open[i.uid]" class="more">
            <div class="field">
              <label :for="`help-${i.uid}`">Help</label>
              <Textarea
                :id="`help-${i.uid}`"
                v-model="i.help"
                auto-resize
                rows="2"
                placeholder="How to check it, what OK looks like (Markdown)"
              />
            </div>
            <div class="field">
              <label>Help page</label>
              <div v-if="i.helpPage" class="chosen">
                <i class="pi pi-book muted" aria-hidden="true" />
                <span>{{ i.helpPage.title }}</span>
                <Button
                  icon="pi pi-times"
                  text
                  rounded
                  size="small"
                  severity="secondary"
                  aria-label="No help page"
                  @click="i.helpPage = null"
                />
              </div>
              <LinkPicker
                v-else
                :kinds="['Page']"
                :search="checklistsApi.targets"
                placeholder="A KB page opened beside the run…"
                @pick="pickHelpPage(i, $event)"
              />
            </div>
            <div class="more-row">
              <label class="check">
                <Checkbox v-model="i.notApplicableAllowed" binary :input-id="`na-${i.uid}`" />
                <span>Not applicable allowed, with a reason</span>
              </label>
              <Select
                v-model="i.photo"
                :options="photos"
                option-label="label"
                option-value="value"
                size="small"
                :aria-label="`Photo of item ${ii + 1}`"
              />
            </div>
          </div>
        </li>
      </ul>
      <Button label="Add item" icon="pi pi-plus" text size="small" :data-test="`add-item-${si}`" @click="addItem(s)" />
    </section>
    <small v-if="problems.sections" class="field-error">{{ problems.sections }}</small>
    <Button
      label="Add section"
      icon="pi pi-plus"
      size="small"
      severity="secondary"
      :disabled="sections.length >= 30"
      data-test="add-section"
      @click="addSection"
    />
  </div>
</template>

<style scoped>
.editor {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
  align-items: stretch;
}

.editor > .p-button,
.section > .p-button {
  align-self: flex-start;
}

.section {
  padding: var(--pnmt-space-3);
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.section-head,
.item-row,
.value-row,
.more-row {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}

.section-head .title {
  flex: 1 1 12rem;
  font-weight: 600;
}

.handle {
  cursor: grab;
  color: var(--pnmt-muted);
  padding: 0 0.25rem;
}

.dragging {
  opacity: 0.5;
}

.items {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.item {
  border-left: 2px solid var(--pnmt-border);
  padding-left: var(--pnmt-space-2);
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.item-row .text {
  flex: 1 1 14rem;
  min-width: 0;
}

.kind {
  width: 7rem;
}

.check {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-1);
  font-size: 0.857rem;
}

.buttons {
  display: flex;
}

.value-row .p-inputtext {
  width: 7rem;
}

.more {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
  padding: var(--pnmt-space-2) 0;
}

.chosen {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.section-help {
  width: 100%;
}
</style>
