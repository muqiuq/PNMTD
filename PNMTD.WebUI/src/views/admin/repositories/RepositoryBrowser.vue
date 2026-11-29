<script setup lang="ts">
import { useQuery } from '@tanstack/vue-query'
import Button from 'primevue/button'
import IconField from 'primevue/iconfield'
import InputIcon from 'primevue/inputicon'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import ProgressSpinner from 'primevue/progressspinner'
import SelectButton from 'primevue/selectbutton'
import { computed, ref, watch } from 'vue'
import { ApiError } from '@/api/client'
import { kbNumber } from '@/api/kb'
import {
  blobRoute,
  languageOf,
  rawUrl,
  repositoriesApi,
  repositoryKeys,
  shortCommit,
  treeRoute,
  type RepositoryDetail,
  type RepositoryEntry,
  type RepositoryFile,
} from '@/api/repositories'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import MarkdownView from '@/components/markdown/MarkdownView.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useCopy } from '@/composables/useCopy'
import { formatBytes } from '@/format/bytes'
import { useSession } from '@/stores/session'
import CreatePageDialog from './CreatePageDialog.vue'
import LinkPageDialog from './LinkPageDialog.vue'

/**
 * The browser (docs/git-repositories-plan.md §6): at the branch's newest fetched commit, a folder (breadcrumbs, folders first, sizes,
 * a filter, each Markdown file with its page or *Create page*, the README below) or a file (Markdown rendered with *Source*, text and
 * code highlighted, images shown, anything else to download; symlinks, submodules and LFS pointers named, never followed).
 */
const props = defineProps<{ repository: RepositoryDetail; path: string; blob: boolean }>()
const session = useSession()
const copy = useCopy()
const canLink = computed(() => session.can('KnowledgeBase', 'Edit'))
const id = computed(() => props.repository.id)
/** The copy's head: a new fetch reads folders and files again. */
const head = computed(() => props.repository.headCommit)

const tree = useQuery({
  queryKey: computed(() => [...repositoryKeys.tree(id.value, props.path), head.value]),
  queryFn: () => repositoriesApi.tree(id.value, props.path),
  enabled: computed(() => !props.blob && !!head.value),
})
const file = useQuery({
  queryKey: computed(() => [...repositoryKeys.file(id.value, props.path), head.value]),
  queryFn: () => repositoriesApi.file(id.value, props.path),
  enabled: computed(() => props.blob && !!head.value),
})

const crumbs = computed(() => {
  const segments = props.path.split('/').filter(Boolean)
  return segments.map((name, i) => ({
    name,
    path: segments.slice(0, i + 1).join('/'),
    last: i === segments.length - 1,
  }))
})

const filter = ref('')
watch(
  () => props.path,
  () => (filter.value = ''),
)
const entries = computed(() => {
  const q = filter.value.trim().toLowerCase()
  return (tree.data.value?.entries ?? []).filter((e) => !q || e.name.toLowerCase().includes(q))
})
const entryIcon = (e: RepositoryEntry) =>
  e.kind === 'Folder'
    ? 'pi pi-folder'
    : e.kind === 'Symlink'
      ? 'pi pi-link'
      : e.kind === 'Submodule'
        ? 'pi pi-box'
        : e.markdown
          ? 'pi pi-book'
          : 'pi pi-file'
const entryRoute = (e: RepositoryEntry) =>
  e.kind === 'Folder' ? treeRoute(id.value, e.path) : blobRoute(id.value, e.path)
const parentPath = computed(() => props.path.split('/').filter(Boolean).slice(0, -1).join('/'))

/** A file's Markdown context (§8): its links go to pages or the browser, its images come from the copy at its commit. */
const context = (f: RepositoryFile) => ({
  repositoryId: f.repositoryId,
  commit: f.commit,
  path: f.path,
  linkedFiles: f.linkedFiles,
})

/** Text as a fenced block for the highlighter, the fence longer than any run of backticks in it. */
function fenced(text: string, language: string) {
  const longest = Math.max(2, ...(text.match(/`+/g) ?? []).map((r) => r.length))
  const fence = '`'.repeat(longest + 1)
  return `${fence}${language}\n${text.replace(/\n$/, '')}\n${fence}`
}
/** Large text isn't highlighted: highlight.js would hold the page. */
const highlightLimit = 300_000

const shown = ref<'rendered' | 'source'>('rendered')
watch(
  () => props.path,
  () => (shown.value = 'rendered'),
)
const shownOptions = [
  { label: 'Rendered', value: 'rendered' },
  { label: 'Source', value: 'source' },
]

const notFolder = computed(() => tree.error.value instanceof ApiError && tree.error.value.status === 404)
const notFetched = computed(
  () =>
    !head.value ||
    (tree.error.value instanceof ApiError && tree.error.value.code === 'not_fetched') ||
    (file.error.value instanceof ApiError && file.error.value.code === 'not_fetched'),
)

const creating = ref<string | null>(null)
const linking = ref<string | null>(null)
</script>

<template>
  <div class="browser">
    <nav class="crumbs" aria-label="Folders">
      <RouterLink :to="treeRoute(id, '')" class="mono">{{ repository.name }}</RouterLink>
      <template v-for="c in crumbs" :key="c.path">
        <i class="pi pi-angle-right muted" aria-hidden="true" />
        <span v-if="c.last" class="mono">{{ c.name }}</span>
        <RouterLink v-else :to="treeRoute(id, c.path)" class="mono">{{ c.name }}</RouterLink>
      </template>
    </nav>

    <EmptyState
      v-if="notFetched"
      icon="pi pi-clock"
      title="Not fetched yet."
      text="Once the first fetch is done, its files show here."
    />

    <!-- A folder. -->
    <template v-else-if="!blob">
      <ErrorState
        v-if="tree.isError.value && !tree.data.value"
        :error="tree.error.value"
        what="the folder"
        @retry="tree.refetch()"
      />
      <div v-else-if="!tree.data.value" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
      <template v-else>
        <section class="panel" aria-label="Files">
          <div class="panel-header bar">
            <IconField class="filter">
              <InputIcon class="pi pi-search" />
              <InputText v-model="filter" size="small" placeholder="Filter names" aria-label="Filter names" />
            </IconField>
            <span class="muted small mono">@ {{ shortCommit(tree.data.value.commit) }}</span>
          </div>
          <ul class="entries" data-test="repository-entries">
            <li v-if="path">
              <i class="pi pi-folder muted" aria-hidden="true" />
              <RouterLink :to="treeRoute(id, parentPath)">..</RouterLink>
            </li>
            <li v-for="e in entries" :key="e.path">
              <i :class="entryIcon(e)" class="muted" aria-hidden="true" />
              <RouterLink :to="entryRoute(e)" class="name ellipsis">{{ e.name }}</RouterLink>
              <span class="muted small size">{{ e.kind === 'File' ? formatBytes(e.size) : '' }}</span>
              <span class="page">
                <RouterLink
                  v-if="e.page"
                  :to="{ name: 'kb-page', params: { number: e.page.number } }"
                  class="page-chip"
                  :class="{ archived: e.page.archived }"
                  ><span class="mono">{{ kbNumber(e.page.number) }}</span> {{ e.page.title }}</RouterLink
                >
                <template v-else-if="e.markdown && canLink">
                  <Button label="Create page" size="small" text @click="creating = e.path" />
                  <Button label="Link to a page" size="small" text severity="secondary" @click="linking = e.path" />
                </template>
              </span>
            </li>
            <li v-if="!entries.length" class="muted">
              {{ filter ? 'No name matches.' : 'An empty folder.' }}
            </li>
          </ul>
        </section>
        <section v-if="tree.data.value.readme" class="panel" aria-labelledby="readme-title">
          <div id="readme-title" class="panel-header">{{ tree.data.value.readme.name }}</div>
          <div class="panel-body">
            <MarkdownView
              v-if="tree.data.value.readme.kind === 'Markdown' && tree.data.value.readme.text !== null"
              :source="tree.data.value.readme.text"
              :repository="context(tree.data.value.readme)"
            />
            <pre v-else-if="tree.data.value.readme.text !== null" class="plain">{{ tree.data.value.readme.text }}</pre>
          </div>
        </section>
      </template>
      <Message v-if="notFolder" severity="secondary" :closable="false">
        Not a folder at the newest commit. <RouterLink :to="blobRoute(id, path)">Open it as a file</RouterLink>
      </Message>
    </template>

    <!-- A file. -->
    <template v-else>
      <ErrorState
        v-if="file.isError.value && !file.data.value"
        :error="file.error.value"
        what="the file"
        @retry="file.refetch()"
      />
      <div v-else-if="!file.data.value" class="center"><ProgressSpinner style="width: 32px; height: 32px" /></div>
      <section v-else class="panel" aria-label="File" data-test="repository-file">
        <div class="panel-header bar">
          <span class="file-name mono ellipsis">{{ file.data.value.name }}</span>
          <span class="muted small">{{ formatBytes(file.data.value.size) }}</span>
          <span
            v-if="file.data.value.lastCommit"
            class="muted small last-commit ellipsis"
            :title="file.data.value.lastCommit.sha"
          >
            {{ file.data.value.lastCommit.subject }} · {{ file.data.value.lastCommit.authorName }} ·
            <RelativeTime :value="file.data.value.lastCommit.date" />
          </span>
          <span class="actions">
            <SelectButton
              v-if="file.data.value.kind === 'Markdown'"
              v-model="shown"
              :options="shownOptions"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              size="small"
              aria-label="Rendered or source"
            />
            <Button
              icon="pi pi-copy"
              size="small"
              text
              severity="secondary"
              aria-label="Copy path"
              title="Copy path"
              @click="copy(file.data.value.path, 'The path')"
            />
            <Button
              v-if="['Markdown', 'Text', 'Image', 'Binary'].includes(file.data.value.kind)"
              as="a"
              :href="rawUrl(id, file.data.value.commit, file.data.value.path)"
              :download="file.data.value.name"
              label="Download"
              icon="pi pi-download"
              size="small"
              text
              data-test="file-download"
            />
          </span>
        </div>
        <div v-if="file.data.value.kind === 'Markdown'" class="page-line">
          <template v-if="file.data.value.page">
            <i class="pi pi-book muted" aria-hidden="true" /> Its page:
            <RouterLink :to="{ name: 'kb-page', params: { number: file.data.value.page.number } }"
              ><span class="mono">{{ kbNumber(file.data.value.page.number) }}</span>
              {{ file.data.value.page.title }}</RouterLink
            >
          </template>
          <template v-else-if="canLink">
            <Button
              label="Create page"
              icon="pi pi-plus"
              size="small"
              data-test="file-create-page"
              @click="creating = file.data.value.path"
            />
            <Button label="Link to a page" size="small" outlined @click="linking = file.data.value.path" />
          </template>
        </div>
        <div class="panel-body">
          <template v-if="file.data.value.kind === 'Markdown' && file.data.value.text !== null">
            <MarkdownView
              v-if="shown === 'rendered'"
              :source="file.data.value.text"
              :repository="context(file.data.value)"
            />
            <MarkdownView v-else :source="fenced(file.data.value.text, '')" />
          </template>
          <template v-else-if="file.data.value.kind === 'Text' && file.data.value.text !== null">
            <MarkdownView
              v-if="file.data.value.text.length <= highlightLimit"
              :source="fenced(file.data.value.text, languageOf(file.data.value.name))"
            />
            <pre v-else class="plain">{{ file.data.value.text }}</pre>
          </template>
          <img
            v-else-if="file.data.value.kind === 'Image'"
            :src="rawUrl(id, file.data.value.commit, file.data.value.path)"
            :alt="file.data.value.name"
            class="image"
          />
          <p v-else-if="file.data.value.kind === 'Symlink'">
            <i class="pi pi-link muted" aria-hidden="true" /> A link to
            <span class="mono">{{ file.data.value.target }}</span>, never followed.
          </p>
          <p v-else-if="file.data.value.kind === 'Submodule'">
            <i class="pi pi-box muted" aria-hidden="true" /> A submodule at commit
            <span class="mono">{{ shortCommit(file.data.value.target) }}</span>: not part of PNMT's copy, never
            followed.
          </p>
          <p v-else-if="file.data.value.kind === 'LfsPointer'">
            <i class="pi pi-database muted" aria-hidden="true" /> Stored in Git LFS: not in PNMT's copy.
          </p>
          <p v-else class="muted">
            {{ file.data.value.kind === 'Binary' ? 'Not shown here' : 'Too large to show' }} ({{
              formatBytes(file.data.value.size)
            }}): download it to open it.
          </p>
        </div>
      </section>
    </template>

    <CreatePageDialog
      v-if="creating"
      :visible="!!creating"
      :repository-id="id"
      :path="creating"
      @update:visible="(v: boolean) => !v && (creating = null)"
    />
    <LinkPageDialog
      v-if="linking"
      :visible="!!linking"
      :repository-id="id"
      :path="linking"
      @update:visible="(v: boolean) => !v && (linking = null)"
    />
  </div>
</template>

<style scoped>
.browser {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.crumbs {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--pnmt-space-1);
}

.bar {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-3);
  flex-wrap: wrap;
}

.filter {
  max-width: 16rem;
}

.small {
  font-size: 0.857rem;
}

.entries {
  list-style: none;
  margin: 0;
  padding: 0;
}

.entries li {
  display: grid;
  grid-template-columns: 1.25rem minmax(0, 1fr) 6rem minmax(0, 1.4fr);
  align-items: center;
  gap: var(--pnmt-space-2);
  padding: var(--pnmt-space-1) var(--pnmt-space-3);
  border-top: 1px solid var(--pnmt-border);
  min-height: 2.25rem;
}

.entries li:first-child {
  border-top: none;
}

.size {
  text-align: right;
}

.page {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-1);
  min-width: 0;
}

.page-chip {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.page-chip.archived {
  opacity: 0.6;
}

.file-name {
  font-weight: 600;
}

.last-commit {
  max-width: 28rem;
}

.actions {
  margin-left: auto;
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-1);
}

.page-line {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
}

.plain {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
  font-family: var(--pnmt-mono, monospace);
  margin: 0;
}

.image {
  max-width: 100%;
  height: auto;
}

@media (max-width: 599px) {
  .entries li {
    grid-template-columns: 1.25rem minmax(0, 1fr) auto;
  }

  .entries .page {
    grid-column: 2 / -1;
  }
}
</style>
