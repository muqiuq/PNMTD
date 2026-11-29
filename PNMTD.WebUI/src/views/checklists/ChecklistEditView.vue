<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import Select from 'primevue/select'
import { computed, ref, watch } from 'vue'
import { onBeforeRouteLeave, useRouter } from 'vue-router'
import { checklistKeys, checklistsApi, type Checklist, type ChecklistRequest } from '@/api/checklists'
import { ApiError } from '@/api/client'
import ErrorState from '@/components/ErrorState.vue'
import MarkdownEditor from '@/components/markdown/MarkdownEditor.vue'
import PageHeader from '@/components/PageHeader.vue'
import { useActions } from '@/composables/useActions'
import ColourPicker from '@/views/admin/responsibilities/ColourPicker.vue'
import ChecklistEditor from './ChecklistEditor.vue'
import ChecklistPreview, { type PreviewItem } from './ChecklistPreview.vue'
import { draftProblems, newSection, parseNumber, toDraft, toRequest, type DraftSection } from './checklists'

/**
 * Making and changing a checklist (docs/checklists-plan.md §4.3): its name, summary, owner, colour and description (Markdown, with the
 * KB's editor), its sections and items, and a preview as the run will look. Each save is a revision (§4.2); a save from an older one
 * is a conflict, and lines that look like credentials ask first. Without an id, a new checklist.
 */
const props = defineProps<{ id?: string }>()
const router = useRouter()
const queryClient = useQueryClient()
const { ask, notify } = useActions()

const existing = useQuery({
  queryKey: computed(() => checklistKeys.one(props.id ?? 'new')),
  queryFn: () => checklistsApi.get(props.id!),
  enabled: computed(() => !!props.id),
})
const people = useQuery({ queryKey: checklistKeys.people, queryFn: checklistsApi.people, staleTime: 60_000 })

// The draft: loaded once and copied (the query's data is deeply readonly), so a refetch never resets an edit.
const form = ref({
  name: '',
  summary: '',
  ownerId: null as string | null,
  color: null as string | null,
  description: '',
})
const sections = ref<DraftSection[]>([newSection()])
const revision = ref<number | null>(null)
const loaded = ref(!props.id)
const saved = ref('')
const snapshot = () => JSON.stringify({ form: form.value, sections: toRequest(sections.value) })
function load(c: Checklist) {
  form.value = {
    name: c.name,
    summary: c.summary ?? '',
    ownerId: c.owner?.id ?? null,
    color: c.color ?? null,
    description: c.description,
  }
  sections.value = toDraft(c)
  revision.value = c.revisionNumber
  loaded.value = true
  saved.value = snapshot()
}
watch(
  () => existing.data.value,
  (c) => {
    if (c && !loaded.value) load(c)
  },
  { immediate: true },
)
if (!props.id) saved.value = snapshot()
const dirty = computed(() => loaded.value && snapshot() !== saved.value)

const ownerOptions = computed(() => {
  const list = (people.data.value ?? []).map((p) => ({ id: p.id, name: p.name }))
  const owner = existing.data.value?.owner
  if (owner && !list.some((p) => p.id === owner.id)) list.unshift({ id: owner.id, name: owner.name })
  return list
})

const problems = computed(() => draftProblems(sections.value))
const errors = ref<Record<string, string | undefined>>({})
const conflict = ref<{ by: string | null; revision: number } | null>(null)
const saving = ref(false)

const preview = computed(() =>
  sections.value.map((s) => ({
    key: s.uid,
    title: s.title,
    help: s.help || null,
    items: s.items
      .filter((i) => i.text.trim())
      .map<PreviewItem>((i) => ({
        key: i.uid,
        text: i.text,
        help: i.help || null,
        helpPage: i.helpPage,
        kind: i.kind,
        required: i.required,
        notApplicableAllowed: i.notApplicableAllowed,
        unit: i.unit || null,
        min: parseNumber(i.min),
        max: parseNumber(i.max),
        photo: i.photo,
      })),
  })),
)

function request(acknowledgeCredentials = false, base = revision.value): ChecklistRequest {
  return {
    name: form.value.name.trim(),
    summary: form.value.summary.trim() || null,
    description: form.value.description,
    ownerId: form.value.ownerId,
    color: form.value.color,
    sections: toRequest(sections.value),
    revision: props.id ? base : null,
    acknowledgeCredentials,
  }
}

async function save(acknowledgeCredentials = false, base = revision.value) {
  errors.value = form.value.name.trim() ? {} : { name: 'A name is needed.' }
  if (errors.value.name || Object.keys(problems.value).length) return
  saving.value = true
  try {
    const result = props.id
      ? await checklistsApi.update(props.id, request(acknowledgeCredentials, base))
      : await checklistsApi.create(request(acknowledgeCredentials))
    saved.value = snapshot()
    conflict.value = null
    notify.success(`${result.name} saved`, props.id ? `Revision ${result.revisionNumber}` : undefined)
    await queryClient.invalidateQueries({ queryKey: checklistKeys.all })
    await router.push({ name: 'checklist', params: { id: result.id } })
  } catch (e) {
    if (e instanceof ApiError && e.code === 'edit_conflict') {
      const body = (e as unknown as { body?: { revision?: number; by?: string | null } }).body ?? {}
      conflict.value = { by: body.by ?? null, revision: body.revision ?? (revision.value ?? 0) + 1 }
    } else if (e instanceof ApiError && e.code === 'looks_like_credential') {
      if (
        await ask(
          'Save with what looks like a credential?',
          `${e.message} Save anyway, or edit the description or the help texts first.`,
          'Save anyway',
        )
      )
        await save(true, base)
    } else if (e instanceof ApiError && (Object.keys(e.errors).length || e.code === 'duplicate_name')) {
      errors.value = {
        name: e.field('name') ?? (e.code === 'duplicate_name' ? e.message : undefined),
        summary: e.field('summary'),
        ownerId: e.field('ownerId'),
        color: e.field('color'),
        description: e.field('description'),
        sections: Object.entries(e.errors)
          .filter(([k]) => k.startsWith('sections'))
          .map(([, v]) => v[0])
          .join(' '),
      }
    } else {
      notify.error(e, 'Not saved')
    }
  } finally {
    saving.value = false
  }
}

async function reload() {
  const c = await queryClient.fetchQuery({
    queryKey: checklistKeys.one(props.id!),
    queryFn: () => checklistsApi.get(props.id!),
    staleTime: 0,
  })
  load(c)
  conflict.value = null
}

const back = () =>
  props.id
    ? router.push({ name: 'checklist', params: { id: props.id } })
    : router.push({ name: 'checklists', params: { tab: 'checklists' } })
onBeforeRouteLeave(async () =>
  dirty.value && !saving.value ? await ask('Leave without saving?', 'Your changes are lost.', 'Leave') : true,
)
</script>

<template>
  <div class="page">
    <ErrorState
      v-if="existing.isError.value"
      :error="existing.error.value"
      what="the checklist"
      @retry="existing.refetch()"
    />
    <div v-else-if="!loaded" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <template v-else>
      <PageHeader
        :title="id ? `Edit ${existing.data.value?.name ?? 'checklist'}` : 'New checklist'"
        :crumbs="[
          { label: 'Operations' },
          { label: 'Checklists', to: { name: 'checklists', params: { tab: 'checklists' } } },
          ...(id && existing.data.value
            ? [{ label: existing.data.value.name, to: { name: 'checklist', params: { id } } }]
            : []),
        ]"
      >
        <template #actions>
          <Button label="Cancel" size="small" severity="secondary" text @click="back" />
          <Button
            label="Save"
            icon="pi pi-check"
            size="small"
            :loading="saving"
            data-test="save-checklist"
            @click="save()"
          />
        </template>
      </PageHeader>
      <Message v-if="conflict" severity="warn" class="conflict" data-test="edit-conflict">
        {{ conflict.by ?? 'Someone' }} saved this checklist in the meantime.
        <span class="conflict-actions">
          <Button label="Load theirs" size="small" text @click="reload" />
          <Button
            label="Save mine anyway"
            size="small"
            severity="danger"
            text
            @click="save(false, conflict.revision)"
          />
        </span>
      </Message>
      <div class="columns">
        <div class="main">
          <section class="panel" aria-labelledby="fields-title">
            <div id="fields-title" class="panel-header">Checklist</div>
            <form class="panel-body form" novalidate @submit.prevent="save()">
              <div class="field">
                <label for="cl-name">Name</label>
                <InputText
                  id="cl-name"
                  v-model="form.name"
                  :invalid="!!errors.name"
                  placeholder="Morning check"
                  maxlength="100"
                  autofocus
                />
                <small v-if="errors.name" class="field-error">{{ errors.name }}</small>
              </div>
              <div class="field">
                <label for="cl-summary">Summary</label>
                <InputText
                  id="cl-summary"
                  v-model="form.summary"
                  :invalid="!!errors.summary"
                  placeholder="One line: what it is for"
                  maxlength="300"
                />
                <small v-if="errors.summary" class="field-error">{{ errors.summary }}</small>
              </div>
              <div class="two">
                <div class="field">
                  <label for="cl-owner">Owner</label>
                  <Select
                    v-model="form.ownerId"
                    input-id="cl-owner"
                    :options="ownerOptions"
                    option-label="name"
                    option-value="id"
                    placeholder="Nobody"
                    filter
                    show-clear
                    fluid
                    :invalid="!!errors.ownerId"
                  />
                  <small class="field-hint">Told about a run's problems.</small>
                </div>
                <div class="field">
                  <label for="cl-colour">Colour</label>
                  <ColourPicker v-model="form.color" input-id="cl-colour" :invalid="!!errors.color" />
                </div>
              </div>
            </form>
          </section>
          <section class="panel" aria-labelledby="description-title">
            <div id="description-title" class="panel-header">Description</div>
            <div class="panel-body">
              <MarkdownEditor
                v-model="form.description"
                mode="field"
                layout="inline"
                height="14rem"
                :uploads="false"
                placeholder="What the checklist is for, when and how to fill it out…"
              />
              <small v-if="errors.description" class="field-error">{{ errors.description }}</small>
            </div>
          </section>
          <h2 class="heading">Sections and items</h2>
          <small v-if="errors.sections" class="field-error">{{ errors.sections }}</small>
          <ChecklistEditor v-model="sections" :problems="problems" />
        </div>
        <aside class="side">
          <section class="panel preview" aria-labelledby="preview-title">
            <div id="preview-title" class="panel-header">Preview</div>
            <div class="panel-body"><ChecklistPreview :sections="preview" /></div>
          </section>
        </aside>
      </div>
    </template>
  </div>
</template>

<style scoped>
.columns {
  display: grid;
  grid-template-columns: minmax(0, 3fr) minmax(16rem, 2fr);
  gap: var(--pnmt-space-4);
  align-items: start;
}

.main {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-4);
  min-width: 0;
}

.side {
  position: sticky;
  top: calc(var(--pnmt-header-height, 3.5rem) + var(--pnmt-space-3));
  max-height: calc(100vh - var(--pnmt-header-height, 3.5rem) - 2rem);
  overflow: auto;
}

.two {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: var(--pnmt-space-3);
}

.heading {
  margin: 0;
  font-size: 1.1rem;
}

.conflict {
  margin-bottom: var(--pnmt-space-3);
}

.conflict-actions {
  margin-left: var(--pnmt-space-2);
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6, 2rem);
}

@media (max-width: 899px) {
  .columns,
  .two {
    grid-template-columns: 1fr;
  }

  .side {
    position: static;
    max-height: none;
  }
}
</style>
