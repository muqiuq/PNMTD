<script setup lang="ts">
import { keepPreviousData, useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Paginator from 'primevue/paginator'
import ProgressSpinner from 'primevue/progressspinner'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Tag from 'primevue/tag'
import { computed, ref, watch, onBeforeUnmount } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import {
  kbAiWrittenIcon,
  kbApi,
  kbKeys,
  kbLinkIcon,
  kbNumber,
  kbStatusLabel,
  kbStatusOptions,
  kbStatusSeverity,
  type KbLinkKind,
  type KbListItem,
} from '@/api/kb'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import FilterBar from '@/components/FilterBar.vue'
import PageHeader from '@/components/PageHeader.vue'
import RelativeTime from '@/components/RelativeTime.vue'
import { useMedia } from '@/composables/useMedia'
import { useSession } from '@/stores/session'
import LinkPicker, { type LinkTarget } from './LinkPicker.vue'
import {
  fromQuery,
  periodSorts,
  sortOptions,
  toApi,
  toggleTag,
  toQuery,
  type KbListState,
  type KbSort,
} from './listState'
import RecentChanges from './RecentChanges.vue'
import { hasMatch, snippetParts } from './snippet'
import KbFolderNav from './KbFolderNav.vue'
import KbPageView from './KbPageView.vue'
import { useActions } from '@/composables/useActions'
import TagBrowser from './TagBrowser.vue'

/**
 * The knowledge base (docs/locations-knowledge-plan.md §6.6, §6.7): newest first, or recently updated, most viewed and
 * most edited (30 days or all time), by title, by relevance while searching the content. Filters: tags (several narrow
 * it down), status, what a page links to (a location with its sub-locations), and archived pages. All of it in the URL.
 * On top, on the plain list only, the recent changes (docs/knowledge-base-extensions-plan.md §6).
 */
const route = useRoute()
const router = useRouter()
const session = useSession()
const narrow = useMedia('(max-width: 999px)')
const PageSize = 50
const queryClient = useQueryClient()
const { done } = useActions()
const navQuery = useQuery({ queryKey: kbKeys.navigation, queryFn: kbApi.navigation })
const navigation = computed(() => navQuery.data.value)
const organized = computed(
  () => !!(navigation.value?.settings.booksEnabled || navigation.value?.settings.foldersEnabled),
)
const reading = computed(() => route.name === 'kb-page')
const selectedPage = useQuery({
  queryKey: computed(() => kbKeys.page(Number(route.params.number))),
  queryFn: () => kbApi.get(Number(route.params.number)),
  enabled: computed(() => reading.value && organized.value),
})
// An article opened from the list keeps the list's scope (its link carries it); a direct link opens its own folder.
const scopeFromLink = computed(() => !reading.value || 'book' in route.query || 'folder' in route.query)
const folder = computed(() => {
  const id = scopeFromLink.value ? route.query.folder : selectedPage.data.value?.folderId
  return navigation.value?.folders.find((f) => f.id === id)
})
const bookId = computed(
  () =>
    folder.value?.bookId ??
    navigation.value?.books.find((b) => b.id === route.query.book)?.id ??
    navigation.value?.defaultBookId,
)
const allBooks = computed(
  () =>
    !folder.value &&
    (route.query.book === 'all' || (!reading.value && !route.query.book && Object.keys(route.query).length > 0)),
)
const scopedBook = computed(() =>
  navigation.value?.settings.booksEnabled && !allBooks.value ? bookId.value : undefined,
)
const scopedFolder = computed(() => (navigation.value?.settings.foldersEnabled ? folder.value?.id : undefined))
const scopeName = computed(() =>
  scopedFolder.value
    ? folder.value?.name
    : allBooks.value && navigation.value?.settings.booksEnabled
      ? 'All books'
      : 'All pages',
)
const articleQuery = computed(() =>
  organized.value ? { ...route.query, book: allBooks.value ? 'all' : bookId.value, folder: scopedFolder.value } : {},
)
const phoneFolders = ref(false)
// The list's head takes the article header's height (which wraps with its actions), so both boxes start level.
const articlePane = ref<HTMLElement | null>(null)
const articleHead = ref<number | null>(null)
const headObserver = new ResizeObserver(() => {
  articleHead.value =
    articlePane.value?.querySelector('.kb-page > .page-header')?.getBoundingClientRect().height ?? null
})
watch(articlePane, (pane, old) => {
  if (old?.firstElementChild) headObserver.unobserve(old.firstElementChild)
  if (pane?.firstElementChild) headObserver.observe(pane.firstElementChild)
})
onBeforeUnmount(() => headObserver.disconnect())
const draggedPage = ref<{ id: string; folderId: string } | null>(null)
function select(book: string, folder?: string) {
  phoneFolders.value = false
  void router.push({ name: 'kb', query: { ...route.query, q: undefined, page: undefined, book, folder } })
}
function startPageDrag(e: DragEvent, p: KbListItem) {
  if (!organized.value || p.archivedAt || !session.can('KnowledgeBase', 'Edit')) return
  draggedPage.value = { id: p.id, folderId: p.folderId }
  e.dataTransfer?.setData('text/plain', p.title)
}
async function movePage(destination: string) {
  const p = draggedPage.value
  draggedPage.value = null
  if (!p) return
  await done(() => kbApi.move(p.id, p.folderId, destination), { success: 'Page moved' })
  await queryClient.invalidateQueries({ queryKey: kbKeys.all })
}
// Back to the list the article was opened from, with its scope and filters: the Articles button and the crumbs.
const listLocation = computed(() => ({
  name: 'kb',
  query: { ...route.query, book: scopedBook.value, folder: scopedFolder.value },
}))
function backToList() {
  void router.push(listLocation.value)
}

const state = computed<KbListState>(() => fromQuery(route.query))
function update(next: Partial<KbListState>, keepPage = false) {
  const merged = { ...state.value, ...next }
  if (!keepPage) merged.page = 1
  const query: Record<string, string> = toQuery(merged)
  // The name of what the list links to, from a panel's "All pages…", as long as that filter stays.
  const sameLink =
    merged.location === state.value.location && merged.host === state.value.host && merged.sensor === state.value.sensor
  if (sameLink && typeof route.query.linkedName === 'string') query.linkedName = route.query.linkedName
  if (allBooks.value && navigation.value?.settings.booksEnabled) query.book = 'all'
  if (scopedBook.value) query.book = scopedBook.value
  if (scopedFolder.value) query.folder = scopedFolder.value
  void router.replace({ name: 'kb', query })
}

// The search box is debounced into the URL.
const search = ref(state.value.q)
let timer: ReturnType<typeof setTimeout> | undefined
watch(search, (value) => {
  clearTimeout(timer)
  if (value.trim() !== state.value.q) timer = setTimeout(() => update({ q: value }), 300)
})
watch(
  () => state.value.q,
  (q) => {
    if (q !== search.value.trim()) search.value = q
  },
)

onBeforeUnmount(() => clearTimeout(timer))
const params = computed(() => toApi(state.value, PageSize, { bookId: scopedBook.value, folderId: scopedFolder.value }))
const list = useQuery({
  queryKey: computed(() => kbKeys.list(params.value)),
  queryFn: () => kbApi.list(params.value),
  enabled: computed(() => !reading.value || (organized.value && (scopeFromLink.value || !!selectedPage.data.value))),
  placeholderData: keepPreviousData,
  refetchInterval: 60_000,
})
const items = computed(() => list.data.value?.items ?? [])
const total = computed(() => list.data.value?.totalCount ?? 0)
const searching = computed(() => state.value.q.trim().length > 0)

const sorts = computed(() => sortOptions.filter((s) => !s.searching || searching.value))
const sort = computed({
  get: () => state.value.sort ?? (searching.value ? 'relevance' : 'newest'),
  set: (value: KbSort) => update({ sort: value === (searching.value ? 'relevance' : 'newest') ? null : value }),
})
const periods = [
  { label: '30 days', value: '30d' },
  { label: 'All time', value: 'all' },
]
const statuses = [{ label: 'Any status', value: '' }, ...kbStatusOptions]
// Tri-state filters (docs/knowledge-base-extensions-plan.md §4, §5): the URL holds true or false, '' is no filter.
const sensitiveOptions = [
  { label: 'Sensitive or not', value: '' },
  { label: 'Only sensitive', value: 'true' },
  { label: 'Not sensitive', value: 'false' },
]
const aiOptions = [
  { label: 'AI or not', value: '' },
  { label: 'Written with AI', value: 'true' },
  { label: 'Not written with AI', value: 'false' },
]
const asYesNo = (v: string): boolean | null => (v === 'true' ? true : v === 'false' ? false : null)
// docs/git-repositories-plan.md §7.3: pages from a repository's file, or written here. Only while the git service is configured.
const sourceOptions = [
  { label: 'Any source', value: '' },
  { label: 'From a repository', value: 'repository' },
  { label: 'Written here', value: 'own' },
]
const repositories = computed(() => !!session.info?.repositories)

// What the list is filtered to link to: its name comes with the picked target, or from the first row's links.
const linked = ref<LinkTarget | null>(null)
const linkFilter = computed(() =>
  state.value.location
    ? { kind: 'Location' as KbLinkKind, id: state.value.location }
    : state.value.host
      ? { kind: 'Host' as KbLinkKind, id: state.value.host }
      : state.value.sensor
        ? { kind: 'Sensor' as KbLinkKind, id: state.value.sensor }
        : null,
)
function pickLink(target: LinkTarget) {
  linked.value = target
  update({
    location: target.kind === 'Location' ? target.id : null,
    host: target.kind === 'Host' ? target.id : null,
    sensor: target.kind === 'Sensor' ? target.id : null,
  })
}
const linkedName = computed(() => {
  const f = linkFilter.value
  if (!f) return null
  if (linked.value?.id === f.id) return linked.value.name
  return typeof route.query.linkedName === 'string' ? route.query.linkedName : 'the linked object'
})

const activeFilters = computed(
  () =>
    state.value.tags.length +
    (state.value.status ? 1 : 0) +
    (linkFilter.value ? 1 : 0) +
    (state.value.archived ? 1 : 0) +
    (state.value.sensitive !== null ? 1 : 0) +
    (state.value.ai !== null ? 1 : 0) +
    (state.value.source !== null ? 1 : 0),
)

const count = (n: number, what: string) => `${n.toLocaleString()} ${what}${n === 1 ? '' : 's'}`

function newPage() {
  const f = linkFilter.value
  void router.push({
    name: 'kb-new',
    query: {
      link: f ? `${f.kind.toLowerCase()}:${f.id}` : undefined,
      folder:
        scopedFolder.value ??
        (scopedBook.value
          ? navigation.value?.folders.find((folder) => folder.bookId === scopedBook.value && folder.isDefault)?.id
          : undefined),
    },
  })
}
</script>

<template>
  <div v-if="!navigation && !navQuery.isError.value" class="center">
    <ProgressSpinner style="width: 40px; height: 40px" />
  </div>
  <KbPageView v-else-if="reading && !organized" />
  <div
    v-else
    class="workspace"
    :class="{ organized, reading, narrow, 'show-folders': phoneFolders }"
    @dragend="draggedPage = null"
  >
    <div v-if="organized && narrow" class="mobile-nav">
      <Button v-if="reading" label="Articles" text icon="pi pi-list" @click="backToList" />
      <Button
        :label="phoneFolders ? 'Show articles' : 'Browse folders and books'"
        text
        @click="phoneFolders = !phoneFolders"
      />
    </div>
    <KbFolderNav
      v-if="organized && navigation && bookId"
      :navigation="navigation"
      :book-id="bookId"
      :all-books="allBooks"
      :folder-id="scopedFolder"
      :dragged-page="draggedPage"
      class="navigation no-print"
      @select="select"
      @move-page="movePage"
    />
    <div class="page browse">
      <PageHeader title="Knowledge base">
        <template #status>
          <span class="muted">{{ total }}</span>
        </template>
        <template #actions>
          <Button
            label="Map"
            icon="pi pi-sitemap"
            size="small"
            severity="secondary"
            outlined
            @click="router.push({ name: 'kb-map' })"
          />
          <Button
            v-if="!organized && session.can('KnowledgeBase', 'Edit')"
            label="New page"
            icon="pi pi-plus"
            size="small"
            @click="newPage"
          />
        </template>
      </PageHeader>

      <RecentChanges v-if="!organized && !searching && !activeFilters && state.page === 1" />

      <FilterBar v-model:search="search" wide placeholder="Search the pages' content" :active="activeFilters">
        <Select
          v-model="sort"
          :options="sorts"
          option-label="label"
          option-value="value"
          size="small"
          aria-label="Order"
        />
        <SelectButton
          v-if="state.sort && periodSorts.includes(state.sort)"
          :model-value="state.period"
          :options="periods"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          size="small"
          aria-label="Period"
          @update:model-value="(v: '30d' | 'all') => update({ period: v })"
        />
        <Select
          :model-value="state.status ?? ''"
          :options="statuses"
          option-label="label"
          option-value="value"
          placeholder="Any status"
          size="small"
          aria-label="Status"
          @update:model-value="(v: string) => update({ status: (v || null) as KbListState['status'] })"
        />
        <Select
          :model-value="state.sensitive === null ? '' : String(state.sensitive)"
          :options="sensitiveOptions"
          option-label="label"
          option-value="value"
          placeholder="Sensitive or not"
          size="small"
          aria-label="Sensitive"
          @update:model-value="(v: string) => update({ sensitive: asYesNo(v) })"
        />
        <Select
          :model-value="state.ai === null ? '' : String(state.ai)"
          :options="aiOptions"
          option-label="label"
          option-value="value"
          placeholder="AI or not"
          size="small"
          aria-label="Written with AI"
          @update:model-value="(v: string) => update({ ai: asYesNo(v) })"
        />
        <Select
          v-if="repositories || state.source"
          :model-value="state.source ?? ''"
          :options="sourceOptions"
          option-label="label"
          option-value="value"
          placeholder="Any source"
          size="small"
          aria-label="Source"
          @update:model-value="(v: string) => update({ source: (v || null) as KbListState['source'] })"
        />
        <div class="link-filter">
          <LinkPicker placeholder="Linked to…" :kinds="['Location', 'Host', 'Sensor']" @pick="pickLink" />
        </div>
        <label class="archived">
          <Checkbox
            :model-value="state.archived"
            binary
            input-id="kb-archived"
            @update:model-value="(v: boolean) => update({ archived: v })"
          />
          <span>Show archived</span>
        </label>
      </FilterBar>

      <div v-if="state.tags.length || linkFilter" class="chips" aria-label="Active filters">
        <button v-for="t in state.tags" :key="t" type="button" class="chip" @click="update(toggleTag(state, t))">
          #{{ t }} <i class="pi pi-times" aria-label="Remove" />
        </button>
        <button
          v-if="linkFilter"
          type="button"
          class="chip"
          @click="update({ location: null, host: null, sensor: null })"
        >
          <i :class="kbLinkIcon[linkFilter.kind]" aria-hidden="true" /> {{ linkedName }}
          <span v-if="linkFilter.kind === 'Location'" class="muted">with its sub-locations</span>
          <i class="pi pi-times" aria-label="Remove" />
        </button>
      </div>

      <ErrorState
        v-if="navQuery.isError.value"
        :error="navQuery.error.value"
        what="KB navigation"
        @retry="navQuery.refetch()"
      />
      <div class="layout" :class="{ narrow }">
        <div class="results">
          <RecentChanges v-if="organized && !reading && !searching && !activeFilters && state.page === 1" />
          <div
            v-if="organized"
            class="results-head"
            :style="reading && articleHead ? { minHeight: `${articleHead}px` } : undefined"
          >
            <span class="scope" :class="{ muted: searching }">{{
              searching ? 'Search results from all books and folders' : scopeName
            }}</span>
            <Button
              v-if="session.can('KnowledgeBase', 'Edit')"
              text
              size="small"
              icon="pi pi-plus"
              label="Add page"
              @click="newPage"
            />
          </div>
          <div
            v-if="reading && selectedPage.data.value && !items.some((p) => p.id === selectedPage.data.value?.id)"
            class="current-article"
          >
            {{ selectedPage.data.value.title }}
          </div>
          <ErrorState
            v-if="list.isError.value && !list.data.value"
            :error="list.error.value"
            what="the pages"
            @retry="list.refetch()"
          />
          <div v-else-if="!list.data.value" class="center"><ProgressSpinner style="width: 40px; height: 40px" /></div>
          <EmptyState
            v-else-if="!items.length"
            :title="searching || activeFilters ? 'No page matches.' : 'No pages yet.'"
            :text="
              searching
                ? 'Every word matches as a prefix; &quot;…&quot; is a phrase, -word excludes, or gives alternatives.'
                : undefined
            "
          />
          <ul v-else class="rows panel" aria-label="Pages">
            <li
              v-for="p in items"
              :key="p.id"
              :class="{ 'row-muted': p.archivedAt, selected: reading && p.number === Number(route.params.number) }"
              :draggable="organized && !p.archivedAt && session.can('KnowledgeBase', 'Edit')"
              @dragstart="startPageDrag($event, p)"
            >
              <div class="line">
                <span class="number mono">{{ kbNumber(p.number) }}</span>
                <RouterLink
                  :to="{ name: 'kb-page', params: { number: p.number }, query: articleQuery }"
                  class="title"
                  :title="reading ? p.title : undefined"
                  >{{ p.title }}</RouterLink
                >
                <i v-if="p.sensitive" class="pi pi-lock muted" title="Sensitive: never shown to AI or MCP" />
                <i v-if="p.writtenWithAi" :class="kbAiWrittenIcon" class="muted" title="Written mostly with AI" />
                <i v-if="p.hasAttachments" class="pi pi-paperclip muted" title="Has attachments" />
                <span v-if="p.sourceRepository" class="muted source" :title="`Follows a file of ${p.sourceRepository}`"
                  ><i class="pi pi-code" aria-hidden="true" /> {{ p.sourceRepository }}</span
                >
                <Tag
                  v-if="p.status !== 'Published'"
                  :value="kbStatusLabel[p.status]"
                  :severity="kbStatusSeverity(p.status)"
                  class="status"
                />
                <Tag v-if="p.archivedAt" value="Archived" severity="secondary" class="status" />
                <span class="meta muted">
                  <span v-if="state.sort === 'views'"
                    >{{ count(state.period === 'all' ? p.views : p.recentViews, 'view') }} ·
                  </span>
                  <span v-else-if="state.sort === 'edits'"
                    >{{ count(state.period === 'all' ? p.edits : p.recentEdits, 'edit') }} ·
                  </span>
                  <span v-else-if="state.sort === 'likes'"
                    >{{ count(state.period === 'all' ? (p.likes ?? 0) : (p.recentLikes ?? 0), 'like') }} ·
                  </span>
                  <span v-else-if="state.sort === 'uses'"
                    >{{ count(state.period === 'all' ? (p.uses ?? 0) : (p.recentUses ?? 0), 'use') }} ·
                  </span>
                  <span v-if="p.likes && state.sort !== 'likes'" class="reaction" :title="count(p.likes, 'like')"
                    ><i class="pi pi-heart" aria-hidden="true" /> {{ p.likes }} ·
                  </span>
                  <span
                    v-if="p.uses && state.sort !== 'uses'"
                    class="reaction"
                    :title="`Used ${count(p.uses, 'time')} to solve a problem`"
                    ><i class="pi pi-check-circle" aria-hidden="true" /> {{ p.uses }} ·
                  </span>
                  <span v-else-if="p.views">{{ count(p.views, 'view') }} · </span>
                  <RelativeTime :value="state.sort === 'newest' || !state.sort ? p.createdAt : p.updatedAt" />
                  <span v-if="p.updatedByName"> · {{ p.updatedByName }}</span>
                </span>
              </div>
              <small v-if="organized && searching" class="muted">{{ p.folderPath }}</small>
              <p v-if="hasMatch(p.snippet)" class="snippet">
                <template v-for="(part, i) in snippetParts(p.snippet)" :key="i"
                  ><mark v-if="part.mark">{{ part.text }}</mark
                  ><template v-else>{{ part.text }}</template></template
                >
              </p>
              <p v-else-if="p.summary" class="summary muted">{{ p.summary }}</p>
              <div v-if="p.tags.length" class="tags">
                <button
                  v-for="t in p.tags"
                  :key="t.name"
                  type="button"
                  class="tag"
                  :class="{ on: state.tags.includes(t.name) }"
                  :title="t.source === 'Ai' ? 'Suggested by AI, not yet confirmed' : undefined"
                  @click="update(toggleTag(state, t.name))"
                >
                  <i v-if="t.source === 'Ai'" class="pi pi-sparkles" aria-label="AI" />#{{ t.name }}
                </button>
              </div>
            </li>
          </ul>
          <Paginator
            v-if="total > PageSize"
            :rows="PageSize"
            :total-records="total"
            :first="(state.page - 1) * PageSize"
            @page="(e) => update({ page: e.page + 1 }, true)"
          />
        </div>
        <div v-if="reading" ref="articlePane" class="article-pane">
          <KbPageView class="article" :list-to="listLocation" />
        </div>
        <TagBrowser v-else :selected="state.tags" class="side" @toggle="(t) => update(toggleTag(state, t))" />
      </div>
    </div>
  </div>
</template>

<style scoped>
.organized:not(.narrow) {
  display: grid;
  grid-template-columns: clamp(13rem, 16vw, 16rem) minmax(0, 1fr);
  height: calc(100dvh - var(--pnmt-header-height));
}
.organized .navigation {
  border-right: 1px solid var(--pnmt-border);
}
.organized .browse {
  min-width: 0;
  overflow: auto;
}
.organized:not(.narrow) .browse {
  padding-bottom: var(--pnmt-space-3);
}
.organized:not(.narrow) .layout {
  flex: 1 1 0;
  min-height: 16rem;
  align-items: stretch;
}
.organized:not(.narrow) .layout > :is(.results, .article-pane) {
  min-height: 0;
  overflow: auto;
}
.organized:not(.narrow) .layout > .side {
  align-self: start;
  max-height: 100%;
  overflow: auto;
}
.organized.reading:not(.narrow) .layout {
  grid-template-columns: minmax(13rem, 18rem) minmax(0, 1fr);
}
.results {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-2);
  min-width: 0;
}
.results > * {
  flex-shrink: 0;
}
.results-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--pnmt-space-2);
  min-height: 2rem;
}
/* Beside an article, the same gap as below its header. */
.reading .results {
  gap: var(--pnmt-space-3);
}
.reading .results-head {
  align-items: flex-start;
}
.scope {
  font-weight: 600;
  min-width: 0;
  overflow-wrap: anywhere;
}
.results-head .scope.muted {
  font-weight: 400;
}
.article-pane {
  min-width: 0;
}
.organized .article {
  padding: 0;
}
.rows li.selected,
.current-article {
  background: var(--p-highlight-background);
  box-shadow: inset 3px 0 0 var(--p-primary-color);
}
.current-article {
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-radius: var(--p-border-radius-md);
  font-weight: 600;
}
.reading .results :is(.meta, .tags, .summary, .snippet, .status, .source) {
  display: none;
}
.reading .results .line {
  flex-wrap: nowrap;
}
.reading .results .title {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.mobile-nav {
  display: flex;
  gap: 0.5rem;
}
.organized .layout.narrow {
  display: flex;
  align-items: stretch;
  flex-direction: column;
}
.organized.narrow .navigation,
.organized.narrow.show-folders .browse,
.organized.reading.narrow .results {
  display: none;
}
.organized.narrow.show-folders .navigation {
  display: block;
}
@media print {
  .organized:not(.narrow),
  .organized:not(.narrow) .layout {
    display: block;
    height: auto;
  }
  .organized .browse,
  .organized:not(.narrow) .layout > * {
    overflow: visible;
  }
  .organized.reading :is(.results, .filter-bar, .chips, .mobile-nav),
  .organized.reading .browse > .page-header {
    display: none;
  }
}

.layout {
  display: grid;
  grid-template-columns: minmax(0, 1fr) 18rem;
  gap: var(--pnmt-space-3);
  align-items: start;
}

.layout.narrow {
  grid-template-columns: minmax(0, 1fr);
}

.link-filter {
  width: 14rem;
}

.archived {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  white-space: nowrap;
}

.chips {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-2);
}

.chip {
  display: inline-flex;
  align-items: center;
  gap: var(--pnmt-space-1);
  border: 1px solid var(--p-primary-color);
  border-radius: 999px;
  background: transparent;
  color: var(--pnmt-text);
  padding: 0.15rem 0.6rem;
  font: inherit;
  cursor: pointer;
}

.rows {
  list-style: none;
  margin: 0;
  padding: 0;
}

.rows li {
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
}

.rows li:last-child {
  border-bottom: none;
}

.line {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  min-width: 0;
  flex-wrap: wrap;
}

.number {
  color: var(--pnmt-muted);
  white-space: nowrap;
}

.title {
  font-weight: 600;
  min-width: 0;
}

.status {
  font-size: 0.75rem;
}

.reaction .pi {
  font-size: 0.75rem;
}

.meta {
  margin-left: auto;
  font-size: 0.857rem;
  white-space: nowrap;
}

.summary,
.snippet {
  margin: 0;
  font-size: 0.929rem;
  overflow-wrap: anywhere;
}

.snippet mark {
  background: var(--pnmt-warn-soft);
  color: inherit;
  border-radius: 2px;
  padding: 0 1px;
}

.tags {
  display: flex;
  flex-wrap: wrap;
  gap: var(--pnmt-space-1);
}

.tag {
  border: none;
  background: none;
  padding: 0;
  font: inherit;
  font-size: 0.857rem;
  color: var(--p-primary-color);
  cursor: pointer;
  display: inline-flex;
  align-items: center;
  gap: 2px;
}

.tag.on {
  font-weight: 600;
  text-decoration: underline;
}

.tag .pi {
  font-size: 0.75rem;
}

.center {
  display: flex;
  justify-content: center;
  padding: var(--pnmt-space-6);
}
</style>
