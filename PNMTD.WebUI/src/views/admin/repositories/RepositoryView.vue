<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import Tag from 'primevue/tag'
import { computed, watch } from 'vue'
import { useRoute } from 'vue-router'
import { pathParam, repositoriesApi, repositoryKeys, shortCommit, stateSeverity, stateText } from '@/api/repositories'
import ErrorState from '@/components/ErrorState.vue'
import PageHeader from '@/components/PageHeader.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import TabNav from '@/components/TabNav.vue'
import { useActions } from '@/composables/useActions'
import { useSession } from '@/stores/session'
import RepositoryBrowser from './RepositoryBrowser.vue'
import RepositoryFetchLog from './RepositoryFetchLog.vue'
import RepositoryPages from './RepositoryPages.vue'
import RepositorySettings from './RepositorySettings.vue'

/**
 * A repository (docs/git-repositories-plan.md §6): its state, branch @ commit and last fetch in the header with *Fetch now*; the tabs
 * Files (the browser, whose folders and files have routes of their own), Linked pages, Settings and Fetch log. While a fetch runs it
 * is polled; when it ends, the browser reads the new commit.
 */
const route = useRoute()
const session = useSession()
const queryClient = useQueryClient()
const { run } = useActions()
const canManage = computed(() => session.can('Repositories', 'Manage'))

const id = computed(() => String(route.params.id))
const browsing = computed(() => route.name === 'repository-tree' || route.name === 'repository-blob')
const tab = computed(() => (browsing.value ? 'files' : (route.params.tab as string) || 'files'))
const path = computed(() => (browsing.value ? pathParam(route.params.path) : ''))

const query = useQuery({
  queryKey: computed(() => repositoryKeys.detail(id.value)),
  queryFn: () => repositoriesApi.get(id.value),
  refetchInterval: (q) => (q.state.data?.fetching ? 3_000 : 30_000),
})
const repository = computed(() => query.data.value)

// A fetch that ended: the list, the log and the pages follow.
watch(
  () => repository.value?.fetching,
  (now, before) => {
    if (before && !now) void queryClient.invalidateQueries({ queryKey: repositoryKeys.all })
  },
)

const tabs = computed(() => [
  { key: 'files', label: 'Files', icon: 'pi pi-folder', to: { name: 'repository', params: { id: id.value, tab: '' } } },
  {
    key: 'pages',
    label: 'Linked pages',
    icon: 'pi pi-book',
    badge: repository.value?.linkedPages || null,
    to: { name: 'repository', params: { id: id.value, tab: 'pages' } },
  },
  {
    key: 'settings',
    label: 'Settings',
    icon: 'pi pi-cog',
    to: { name: 'repository', params: { id: id.value, tab: 'settings' } },
  },
  {
    key: 'log',
    label: 'Fetch log',
    icon: 'pi pi-history',
    to: { name: 'repository', params: { id: id.value, tab: 'log' } },
  },
])

async function fetchNow() {
  const r = repository.value!
  const item = await run(() => repositoriesApi.fetch(r.id), { success: `Fetching ${r.name}` })
  if (item) {
    queryClient.setQueryData(repositoryKeys.detail(r.id), { ...r, fetching: item.fetching })
    await queryClient.invalidateQueries({ queryKey: repositoryKeys.all })
  }
}
</script>

<template>
  <div class="page">
    <ErrorState
      v-if="query.isError.value && !repository"
      :error="query.error.value"
      what="the repository"
      @retry="query.refetch()"
    />
    <div v-else-if="!repository" class="center"><ProgressSpinner style="width: 40px; height: 40px" /></div>
    <template v-else>
      <PageHeader
        :title="repository.name"
        :crumbs="[{ label: 'Admin' }, { label: 'Git repositories', to: { name: 'repositories' } }]"
      >
        <template #status>
          <Tag :value="stateText(repository)" :severity="stateSeverity(repository)" data-test="repository-state" />
          <Tag
            v-if="repository.skipTlsVerify"
            icon="pi pi-exclamation-triangle"
            severity="warn"
            value="Certificate not verified"
          />
          <span v-if="repository.branch" class="muted head">
            <span class="mono">{{ repository.branch }}</span>
            <template v-if="repository.headCommit">
              @ <span class="mono">{{ shortCommit(repository.headCommit) }}</span></template
            >
            <template v-if="repository.lastSuccessAt"> · <RelativeTime :value="repository.lastSuccessAt" /></template>
          </span>
        </template>
        <template #actions>
          <Button
            label="Fetch now"
            icon="pi pi-sync"
            size="small"
            :loading="repository.fetching"
            :disabled="repository.fetching || repository.state === 'NotTested'"
            :title="repository.state === 'NotTested' ? 'Test it first (Settings)' : undefined"
            data-test="repository-fetch"
            @click="fetchNow"
          />
        </template>
      </PageHeader>
      <Message v-if="repository.state === 'Failing' && repository.lastError" severity="error" :closable="false">
        Failing<template v-if="repository.failures > 1"> {{ repository.failures }} times in a row</template>:
        {{ repository.lastError }}
      </Message>
      <Message v-if="repository.state === 'NotTested'" severity="warn" :closable="false">
        Not tested yet: nothing is fetched until a Test passes.
        <RouterLink v-if="canManage" :to="{ name: 'repository', params: { id: repository.id, tab: 'settings' } }"
          >Settings → Test</RouterLink
        >
      </Message>
      <TabNav :items="tabs" :active="tab" label="Repository" />
      <RepositoryBrowser
        v-if="tab === 'files'"
        :repository="repository"
        :path="path"
        :blob="route.name === 'repository-blob'"
      />
      <RepositoryPages v-else-if="tab === 'pages'" :repository-id="repository.id" />
      <RepositorySettings v-else-if="tab === 'settings'" :repository="repository" :can-manage="canManage" />
      <RepositoryFetchLog v-else :repository-id="repository.id" :fetching="repository.fetching" />
    </template>
  </div>
</template>

<style scoped>
.head {
  white-space: nowrap;
}
</style>
