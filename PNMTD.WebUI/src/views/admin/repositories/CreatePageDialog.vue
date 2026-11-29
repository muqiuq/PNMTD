<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import Select from 'primevue/select'
import Textarea from 'primevue/textarea'
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { kbKeys, kbNumber, kbStatusOptions, type KbStatus } from '@/api/kb'
import { hasHeading, repositoriesApi, repositoryKeys } from '@/api/repositories'
import { useNotify } from '@/composables/useNotify'
import { normalizeTag } from '@/views/kb/listState'

/**
 * *Create page* on a Markdown file (docs/git-repositories-plan.md §7.2): the title is the file's (its first heading, else its name),
 * shown, not entered; summary and tags are prefilled from the front matter and editable; the status is picked. The page's title and
 * content then follow the file.
 */
const props = defineProps<{ repositoryId: string; path: string }>()
const visible = defineModel<boolean>('visible', { required: true })
const router = useRouter()
const queryClient = useQueryClient()
const notify = useNotify()

const file = useQuery({
  queryKey: computed(() => repositoryKeys.file(props.repositoryId, props.path)),
  queryFn: () => repositoriesApi.file(props.repositoryId, props.path),
  enabled: visible,
})
const summary = ref('')
const tags = ref<string[]>([])
const tagText = ref('')
const status = ref<KbStatus>('Published')
const error = ref<string | null>(null)
const creating = ref(false)

// Prefilled once per opening, from the file as the server read it.
watch(
  () => [visible.value, file.data.value] as const,
  ([open, f]) => {
    if (open && f) {
      summary.value = f.frontMatterSummary ?? ''
      tags.value = [...new Set(f.frontMatterTags.map(normalizeTag).filter((t) => t.length >= 2))]
      status.value = 'Published'
      error.value = null
    }
  },
  { immediate: true },
)
const titleSource = computed(() => (hasHeading(file.data.value?.text) ? 'the first heading' : 'the file’s name'))

function onTagKey(event: KeyboardEvent) {
  if ((event.key === 'Enter' || event.key === ',') && tagText.value.trim()) {
    event.preventDefault()
    addTag()
  }
}

function addTag() {
  const name = normalizeTag(tagText.value.replace(/,$/, ''))
  tagText.value = ''
  if (name && !tags.value.includes(name)) tags.value.push(name)
}

async function create() {
  creating.value = true
  error.value = null
  try {
    const page = await repositoriesApi.createPage({
      repositoryId: props.repositoryId,
      path: props.path,
      summary: summary.value.trim() || null,
      tags: tags.value,
      status: status.value,
    })
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: kbKeys.all }),
      queryClient.invalidateQueries({ queryKey: repositoryKeys.all }),
    ])
    notify.success(`${kbNumber(page.number)} created`, 'Its title and content follow the file.')
    visible.value = false
    await router.push({ name: 'kb-page', params: { number: page.number } })
  } catch (e) {
    if (e instanceof ApiError && ['already_linked', 'validation_failed', 'looks_like_credential'].includes(e.code)) {
      error.value = e.code === 'validation_failed' ? Object.values(e.errors).flat().join(' ') || e.message : e.message
    } else {
      notify.error(e, 'Not created')
    }
  } finally {
    creating.value = false
  }
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    modal
    :header="`Create a page from ${path}`"
    :style="{ width: '36rem' }"
    :breakpoints="{ '640px': '95vw' }"
  >
    <div v-if="!file.data.value" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
    <div v-else class="form" data-test="create-page-dialog">
      <div class="field">
        <span class="label">Title</span>
        <span class="title" data-test="create-page-title"
          ><i class="pi pi-lock muted" aria-hidden="true" /> {{ file.data.value.title ?? file.data.value.name }}</span
        >
        <small class="muted">From {{ titleSource }}; it follows the file.</small>
      </div>
      <div class="field">
        <label for="cp-summary">Summary</label>
        <Textarea id="cp-summary" v-model="summary" rows="2" maxlength="300" auto-resize />
      </div>
      <div class="field">
        <label for="cp-tags">Tags</label>
        <div v-if="tags.length" class="chips">
          <span v-for="t in tags" :key="t" class="chip"
            >#{{ t }}
            <button
              type="button"
              class="chip-action"
              :aria-label="`Remove ${t}`"
              @click="tags = tags.filter((x) => x !== t)"
            >
              <i class="pi pi-times" /></button
          ></span>
        </div>
        <InputText id="cp-tags" v-model="tagText" size="small" placeholder="Add a tag, Enter" @keydown="onTagKey" />
      </div>
      <div class="field">
        <label for="cp-status">Status</label>
        <Select
          v-model="status"
          :options="kbStatusOptions"
          option-label="label"
          option-value="value"
          input-id="cp-status"
          size="small"
        />
      </div>
      <p class="muted">Its title and content follow {{ path }} and can't be edited here.</p>
      <Message v-if="error" severity="error" :closable="false">{{ error }}</Message>
    </div>
    <template #footer>
      <Button label="Cancel" severity="secondary" text @click="visible = false" />
      <Button label="Create" :disabled="!file.data.value" :loading="creating" data-test="create-page" @click="create" />
    </template>
  </Dialog>
</template>

<style scoped>
.form {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.field {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.label,
.field > label {
  font-weight: 500;
}

.title {
  font-size: 1.05rem;
  font-weight: 600;
}

.chips {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1);
}

.chip {
  display: inline-flex;
  align-items: center;
  gap: 2px;
  padding: 0 var(--pnmt-space-2);
  border: 1px solid var(--pnmt-border);
  border-radius: 999px;
}

.chip-action {
  border: none;
  background: none;
  cursor: pointer;
  color: var(--pnmt-muted);
  padding: 0 2px;
}
</style>
