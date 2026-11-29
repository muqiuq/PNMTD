<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Select from 'primevue/select'
import { computed, ref } from 'vue'
import {
  checklistKeys,
  checklistsApi,
  type Checklist,
  type ChecklistLink,
  type ChecklistLinkKind,
} from '@/api/checklists'
import { kbLinkIcon } from '@/api/kb'
import ColourDot from '@/components/ColourDot.vue'
import { useActions } from '@/composables/useActions'
import LinkPicker, { type LinkTarget } from '@/views/kb/LinkPicker.vue'

/**
 * A checklist's links (docs/checklists-plan.md §4.4): KB pages, hosts, locations and responsibilities, at most 50, each shown on the
 * object's own page in its Checklists panel. Edit adds and removes them; every change saves the whole set.
 */
const props = defineProps<{ checklist: Checklist; edit: boolean }>()
const { run } = useActions()

const icons: Record<ChecklistLinkKind, string> = {
  Page: kbLinkIcon.Page,
  Host: kbLinkIcon.Host,
  Location: kbLinkIcon.Location,
  Responsibility: 'pi pi-briefcase',
}
function route(l: ChecklistLink) {
  switch (l.kind) {
    case 'Page':
      return { name: 'kb-page', params: { number: l.number ?? 0 } }
    case 'Host':
      return { name: 'host', params: { id: l.targetId } }
    case 'Location':
      return { name: 'location', params: { id: l.targetId } }
    default:
      return { name: 'responsibility', params: { id: l.targetId } }
  }
}

const responsibilities = useQuery({
  queryKey: checklistKeys.responsibilities,
  queryFn: checklistsApi.responsibilities,
  enabled: computed(() => props.edit),
  staleTime: 60_000,
})
const responsibilityOptions = computed(() =>
  (responsibilities.data.value ?? []).filter(
    (r) => !props.checklist.links.some((l) => l.kind === 'Responsibility' && l.targetId === r.id),
  ),
)
const responsibility = ref<string | null>(null)
const exclude = computed(() =>
  props.checklist.links
    .filter((l) => l.kind !== 'Responsibility')
    .map((l) => ({ kind: l.kind as 'Page' | 'Host' | 'Location', id: l.targetId })),
)

const current = () => props.checklist.links.map((l) => ({ kind: l.kind, id: l.targetId }))
const save = (links: { kind: ChecklistLinkKind; id: string }[], success: string) =>
  run(() => checklistsApi.setLinks(props.checklist.id, links), {
    success,
    failure: 'Links not saved',
    invalidate: [checklistKeys.all],
  })
const add = (target: LinkTarget) =>
  save([...current(), { kind: target.kind as ChecklistLinkKind, id: target.id }], `${target.name} linked`)
async function addResponsibility(id: string | null) {
  if (!id) return
  const name = responsibilities.data.value?.find((r) => r.id === id)?.name ?? 'Responsibility'
  await save([...current(), { kind: 'Responsibility', id }], `${name} linked`)
  responsibility.value = null
}
const remove = (l: ChecklistLink) =>
  save(
    current().filter((x) => !(x.kind === l.kind && x.id === l.targetId)),
    `${l.name} unlinked`,
  )
</script>

<template>
  <section class="panel" aria-labelledby="checklist-links-title" data-test="checklist-links">
    <div id="checklist-links-title" class="panel-header">Linked</div>
    <div class="panel-body">
      <p v-if="!checklist.links.length" class="muted none">Not linked to a page, host, location or responsibility.</p>
      <ul v-else class="list">
        <li v-for="l in checklist.links" :key="l.id">
          <i :class="icons[l.kind]" class="muted" aria-hidden="true" />
          <span class="link-text">
            <span class="name">
              <ColourDot v-if="l.kind === 'Responsibility'" :colour="l.color" />
              <RouterLink v-if="l.exists" :to="route(l)">{{ l.name }}</RouterLink>
              <span v-else class="muted">{{ l.name }}</span>
            </span>
            <span v-if="l.detail || l.archived" class="muted detail"
              >{{ l.detail }}{{ l.archived ? ' · archived' : '' }}</span
            >
          </span>
          <Button
            v-if="edit"
            icon="pi pi-times"
            text
            rounded
            size="small"
            severity="secondary"
            :aria-label="`Unlink ${l.name}`"
            @click="remove(l)"
          />
        </li>
      </ul>
      <template v-if="edit && checklist.links.length < 50">
        <LinkPicker
          class="picker"
          :kinds="['Page', 'Host', 'Location']"
          :exclude="exclude"
          :search="checklistsApi.targets"
          @pick="add"
        />
        <Select
          v-model="responsibility"
          class="picker"
          :options="responsibilityOptions"
          option-label="name"
          option-value="id"
          filter
          placeholder="Link to a responsibility…"
          size="small"
          fluid
          aria-label="Link to a responsibility"
          @update:model-value="addResponsibility"
        />
      </template>
    </div>
  </section>
</template>

<style scoped>
.none {
  margin: 0 0 var(--pnmt-space-2);
}

.list {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
}

.list li {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  min-width: 0;
}

.link-text {
  display: flex;
  flex-direction: column;
  min-width: 0;
  flex: 1;
}

.name {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.detail {
  font-size: 0.857rem;
  overflow-wrap: anywhere;
}

.picker {
  margin-top: var(--pnmt-space-2);
}
</style>
