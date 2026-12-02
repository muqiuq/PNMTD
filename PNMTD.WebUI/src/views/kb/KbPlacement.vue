<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Select from 'primevue/select'
import { computed } from 'vue'
import { kbApi, kbKeys, type KbPage } from '@/api/kb'
import { useActions } from '@/composables/useActions'

const props = defineProps<{ page: KbPage; writable: boolean }>()
const nav = useQuery({ queryKey: kbKeys.navigation, queryFn: kbApi.navigation })
const settings = computed(() => nav.data.value?.settings)
const options = computed(() =>
  (nav.data.value?.folders ?? [])
    .filter((f) => settings.value?.foldersEnabled || f.isDefault)
    .map((f) => ({
      id: f.id,
      label: settings.value?.foldersEnabled ? f.path : nav.data.value?.books.find((b) => b.id === f.bookId)?.name,
    })),
)
const current = computed(() => {
  const f = nav.data.value?.folders.find((f) => f.id === props.page.folderId)
  return settings.value?.foldersEnabled
    ? f?.id
    : nav.data.value?.folders.find((root) => root.bookId === f?.bookId && root.isDefault)?.id
})
const { done, busy } = useActions()
const cache = useQueryClient()
async function move(id: string) {
  await done(() => kbApi.move(props.page.id, props.page.folderId, id), { success: 'Page moved' })
  await cache.invalidateQueries({ queryKey: kbKeys.all })
}
</script>

<template>
  <template v-if="settings?.booksEnabled || settings?.foldersEnabled">
    <dt>{{ settings.foldersEnabled ? 'Folder' : 'Book' }}</dt>
    <dd>
      <Select
        v-if="writable"
        :model-value="current"
        :options="options"
        filter
        option-label="label"
        option-value="id"
        aria-label="Move page to"
        size="small"
        :disabled="busy"
        fluid
        @update:model-value="move"
      />
      <span v-else>{{ options.find((f) => f.id === current)?.label }}</span>
    </dd>
  </template>
</template>
