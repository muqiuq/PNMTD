<script setup lang="ts">
import { useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import InputText from 'primevue/inputtext'
import { ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { checklistKeys, checklistsApi } from '@/api/checklists'
import { ApiError } from '@/api/client'
import { useNotify } from '@/composables/useNotify'
import LinkPicker, { type LinkTarget } from '@/views/kb/LinkPicker.vue'

/**
 * Import from a page (docs/checklists-plan.md §4.3): a KB page's headings become sections and its task list items Check items, the
 * page a link. The name is the page's title unless given. Then the new checklist's page, to look it over or edit it.
 */
const visible = defineModel<boolean>('visible', { required: true })
const props = defineProps<{ preset?: { id: string; title: string } | null }>()
const router = useRouter()
const queryClient = useQueryClient()
const notify = useNotify()

const page = ref<{ id: string; title: string } | null>(null)
const name = ref('')
const error = ref<string | null>(null)
const saving = ref(false)
watch(visible, (open) => {
  if (!open) return
  page.value = props.preset ? { ...props.preset } : null
  name.value = ''
  error.value = null
})
function pick(target: LinkTarget) {
  page.value = { id: target.id, title: target.name }
  error.value = null
}

async function importPage() {
  if (!page.value) {
    error.value = 'Which page.'
    return
  }
  saving.value = true
  try {
    const created = await checklistsApi.import(page.value.id, name.value.trim() || undefined)
    const items = created.sections.reduce((n, s) => n + s.items.length, 0)
    notify.success(`${created.name} imported`, `${created.sections.length} sections, ${items} items`)
    await queryClient.invalidateQueries({ queryKey: checklistKeys.all })
    visible.value = false
    await router.push({ name: 'checklist', params: { id: created.id } })
  } catch (e) {
    if (
      e instanceof ApiError &&
      (e.code === 'no_task_list' || e.code === 'duplicate_name' || Object.keys(e.errors).length)
    ) {
      error.value = e.field('name') ?? e.field('pageId') ?? e.message
    } else {
      notify.error(e, 'Not imported')
    }
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    header="Import from a page"
    modal
    :style="{ width: '32rem' }"
    :breakpoints="{ '640px': '95vw' }"
  >
    <form id="import-checklist" class="form" novalidate @submit.prevent="importPage">
      <p class="muted intro">
        Its headings become sections and its task list items (<code>- [ ]</code>) checks; text under an item becomes its
        help. The page is linked.
      </p>
      <div class="field">
        <label for="import-page">Page</label>
        <div v-if="page" class="chosen" data-test="import-page">
          <i class="pi pi-book muted" aria-hidden="true" />
          <span>{{ page.title }}</span>
          <Button
            v-if="!props.preset"
            icon="pi pi-times"
            text
            rounded
            size="small"
            severity="secondary"
            aria-label="Another page"
            @click="page = null"
          />
        </div>
        <LinkPicker
          v-else
          id="import-page"
          :kinds="['Page']"
          :search="checklistsApi.targets"
          placeholder="Find a page…"
          @pick="pick"
        />
      </div>
      <div class="field">
        <label for="import-name">Name</label>
        <InputText id="import-name" v-model="name" :placeholder="page?.title ?? 'The page’s title'" />
      </div>
      <small v-if="error" class="field-error" data-test="import-error">{{ error }}</small>
    </form>
    <template #footer>
      <Button label="Cancel" severity="secondary" text @click="visible = false" />
      <Button
        type="submit"
        form="import-checklist"
        label="Import"
        icon="pi pi-file-import"
        :loading="saving"
        data-test="import-submit"
      />
    </template>
  </Dialog>
</template>

<style scoped>
.intro {
  margin: 0 0 var(--pnmt-space-3);
}

.chosen {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}
</style>
