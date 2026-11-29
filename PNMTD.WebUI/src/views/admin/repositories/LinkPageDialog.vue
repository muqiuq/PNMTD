<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import Message from 'primevue/message'
import { computed, ref, watch } from 'vue'
import { useRouter } from 'vue-router'
import { ApiError } from '@/api/client'
import { kbApi, kbKeys, kbNumber } from '@/api/kb'
import { repositoriesApi, repositoryKeys } from '@/api/repositories'
import { useNotify } from '@/composables/useNotify'
import LinkPicker, { type LinkTarget } from '@/views/kb/LinkPicker.vue'

/**
 * *Link to a page* (docs/git-repositories-plan.md §7.2): an existing page whose title and content become the file's, as a revision,
 * so the old text stays in its history. The page is read first, for the revision the person saw (409 edit_conflict otherwise).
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
const target = ref<LinkTarget | null>(null)
const error = ref<string | null>(null)
const linking = ref(false)
watch(visible, (open) => {
  if (open) {
    target.value = null
    error.value = null
  }
})
const fileTitle = computed(() => file.data.value?.title ?? file.data.value?.name ?? props.path)

async function link() {
  const t = target.value
  if (!t?.number) return
  linking.value = true
  error.value = null
  try {
    const current = await kbApi.get(t.number)
    const page = await repositoriesApi.linkPage(current.id, props.repositoryId, props.path, current.revision)
    queryClient.setQueryData(kbKeys.page(page.number), page)
    await Promise.all([
      queryClient.invalidateQueries({ queryKey: kbKeys.all }),
      queryClient.invalidateQueries({ queryKey: repositoryKeys.all }),
    ])
    notify.success(`${kbNumber(page.number)} follows ${props.path}`)
    visible.value = false
    await router.push({ name: 'kb-page', params: { number: page.number } })
  } catch (e) {
    if (e instanceof ApiError && e.code === 'edit_conflict') {
      error.value = `${kbNumber(t.number)} changed meanwhile; link it again to replace its newest text.`
    } else if (e instanceof ApiError && ['already_linked', 'archived', 'validation_failed'].includes(e.code)) {
      error.value = e.message
    } else {
      notify.error(e, 'Not linked')
    }
  } finally {
    linking.value = false
  }
}
</script>

<template>
  <Dialog
    v-model:visible="visible"
    modal
    :header="`Link ${path} to a page`"
    :style="{ width: '34rem' }"
    :breakpoints="{ '640px': '95vw' }"
  >
    <div class="form" data-test="link-page-dialog">
      <LinkPicker
        v-if="!target"
        :kinds="['Page']"
        placeholder="Search pages by number or title"
        @pick="(t) => (target = t)"
      />
      <template v-else>
        <p>
          <strong>{{ kbNumber(target.number ?? 0) }} {{ target.name }}</strong>
          <Button label="Another page" size="small" text @click="target = null" />
        </p>
        <Message severity="warn" :closable="false">
          {{ kbNumber(target.number ?? 0) }}'s title and text will be replaced by {{ path }}'s (“{{ fileTitle }}”) and
          can no longer be edited here. The old text stays in its history.
        </Message>
      </template>
      <Message v-if="error" severity="error" :closable="false">{{ error }}</Message>
    </div>
    <template #footer>
      <Button label="Cancel" severity="secondary" text @click="visible = false" />
      <Button label="Link" :disabled="!target?.number" :loading="linking" data-test="link-page" @click="link" />
    </template>
  </Dialog>
</template>

<style scoped>
.form {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}
</style>
