<script setup lang="ts">
import { computed, ref } from 'vue'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import InputText from 'primevue/inputtext'
import Menu from 'primevue/menu'
import type { MenuItem } from 'primevue/menuitem'
import Select from 'primevue/select'
import { kbApi, kbKeys, type KbFolder, type KbNavigation } from '@/api/kb'
import ColorField from '@/components/ColorField.vue'
import { useActions } from '@/composables/useActions'
import { useSession } from '@/stores/session'

const props = defineProps<{
  navigation: KbNavigation
  allBooks: boolean
  bookId: string
  folderId?: string
  draggedPage?: { id: string; folderId: string } | null
}>()
const emit = defineEmits<{
  select: [bookId: string, folderId?: string]
  movePage: [folderId: string]
}>()
const session = useSession()
const manage = computed(() => session.can('KnowledgeBase', 'Manage'))
const { run, busy } = useActions()
const book = computed(() => props.navigation.books.find((b) => b.id === props.bookId))
const folder = computed(() => props.navigation.folders.find((f) => f.id === props.folderId))
const bookMenu = ref<InstanceType<typeof Menu> | null>(null)
const bookMenuOpen = ref(false)
// Every book has the check, shown only on the current one (bookMenuPt), so the names line up.
const bookItems = computed<MenuItem[]>(() => [
  {
    label: 'All books',
    icon: 'pi pi-check',
    other: !props.allBooks,
    command: () => emit('select', 'all'),
  },
  ...props.navigation.books.map((b) => ({
    label: b.name,
    icon: 'pi pi-check',
    other: props.allBooks || b.id !== props.bookId,
    command: () => emit('select', b.id),
  })),
  ...(manage.value
    ? [
        { separator: true },
        { label: 'Add book', icon: 'pi pi-plus', command: () => open('Add book') },
        ...(props.allBooks ? [] : [{ label: 'Rename book', icon: 'pi pi-pencil', command: () => open('Rename book') }]),
      ]
    : []),
])
const bookMenuPt = {
  itemIcon: ({ context }: { context: { item: MenuItem } }) => ({
    style: context.item.other ? 'visibility: hidden' : undefined,
  }),
}
const roots = computed(() =>
  props.navigation.folders.filter(
    (f) => !f.parentId && (props.allBooks || !props.navigation.settings.booksEnabled || f.bookId === props.bookId),
  ),
)
const children = computed(() => {
  const groups = new Map<string, KbFolder[]>()
  for (const f of props.navigation.folders) {
    if (!f.parentId) continue
    if (!groups.has(f.parentId)) groups.set(f.parentId, [])
    groups.get(f.parentId)!.push(f)
  }
  return groups
})
const rows = computed(() => roots.value.flatMap((root) => [root, ...(children.value.get(root.id) ?? [])]))
const showBookName = computed(
  () => (props.allBooks || !props.navigation.settings.booksEnabled) && props.navigation.books.length > 1,
)
const bookName = (id: string) => props.navigation.books.find((b) => b.id === id)?.name

const draggedFolder = ref<KbFolder | null>(null)
const dropTarget = ref<string | null>(null)
const defaultFolder = (bookId: string) => props.navigation.folders.find((f) => f.bookId === bookId && f.isDefault)?.id
function allowDrop(bookId: string, target?: KbFolder) {
  // A page dropped where it already is would only send a move that changes nothing.
  if (props.draggedPage) return (target?.id ?? defaultFolder(bookId)) !== props.draggedPage.folderId
  const f = draggedFolder.value
  return (
    !!f &&
    !f.isDefault &&
    (!target || (!target.parentId && f.id !== target.id && !children.value.has(f.id))) &&
    (f.bookId !== bookId || (f.parentId ?? null) !== (target?.id ?? null))
  )
}
function over(e: DragEvent, bookId: string, target?: KbFolder) {
  if (!allowDrop(bookId, target)) return
  e.preventDefault()
  dropTarget.value = target?.id ?? bookId
}
async function drop(bookId: string, target?: KbFolder) {
  dropTarget.value = null
  if (!allowDrop(bookId, target)) return
  if (props.draggedPage) {
    const id = target?.id ?? defaultFolder(bookId)
    if (id) emit('movePage', id)
  } else if (draggedFolder.value) {
    const f = draggedFolder.value
    await run(() => kbApi.saveFolder(f.id, { name: f.name, color: f.color, bookId, parentId: target?.id ?? null }), {
      invalidate: [kbKeys.all],
      success: 'Folder moved',
    })
  }
  draggedFolder.value = null
}
function startFolder(e: DragEvent, f: KbFolder) {
  draggedFolder.value = f
  e.dataTransfer?.setData('text/plain', f.path)
}
function endFolder() {
  draggedFolder.value = null
  dropTarget.value = null
}

type Editor = 'Add book' | 'Rename book' | 'Add folder' | 'Edit folder'
const editor = ref<Editor | null>(null)
const name = ref('')
const color = ref<string | null>(null)
const targetBook = ref('')
const parentId = ref<string | null>(null)
const editingId = ref<string | null>(null)
const editingBook = computed(() => editor.value === 'Add book' || editor.value === 'Rename book')
const lockedRoot = computed(() => editor.value === 'Edit folder' && folder.value?.isDefault)
const canNest = computed(() => !lockedRoot.value && !(editingId.value && children.value.has(editingId.value)))
const bookChoices = computed(() => props.navigation.books.map((b) => ({ label: b.name, value: b.id })))
// Top level is no parent (null), which the select shows as its placeholder.
const parentChoices = computed(() => [
  { label: 'Top level', value: null as string | null },
  ...props.navigation.folders
    .filter(
      (f) =>
        (!props.navigation.settings.booksEnabled || f.bookId === targetBook.value) &&
        !f.parentId &&
        f.id !== editingId.value,
    )
    .map((f) => ({ label: props.navigation.settings.booksEnabled ? f.name : f.path, value: f.id as string | null })),
])
function open(which: Editor) {
  const f = which === 'Edit folder' ? folder.value : undefined
  editor.value = which
  editingId.value = f?.id ?? (which === 'Rename book' ? (book.value?.id ?? null) : null)
  name.value = f?.name ?? (which === 'Rename book' ? (book.value?.name ?? '') : '')
  color.value = f?.color ?? null
  parentId.value = f?.parentId ?? null
  targetBook.value =
    which === 'Add folder' && !props.navigation.settings.booksEnabled
      ? props.navigation.defaultBookId
      : (folder.value?.bookId ?? props.bookId)
}
async function save() {
  if (!name.value.trim()) return
  const destinationBook = props.navigation.folders.find((f) => f.id === parentId.value)?.bookId ?? targetBook.value
  const id = editingBook.value
    ? await run(() => kbApi.saveBook(editingId.value, name.value.trim()), { invalidate: [kbKeys.all] })
    : await run(
        () =>
          kbApi.saveFolder(editingId.value, {
            name: name.value.trim(),
            color: color.value || null,
            bookId: destinationBook,
            parentId: parentId.value,
          }),
        { invalidate: [kbKeys.all] },
      )
  if (id) {
    emit('select', editingBook.value ? id : destinationBook, editingBook.value ? undefined : id)
    editor.value = null
  }
}
</script>

<template>
  <nav aria-label="Knowledge base navigation" class="tree" @dragend="endFolder">
    <div v-if="navigation.settings.booksEnabled" class="book-bar">
      <button
        type="button"
        class="book-switch"
        aria-haspopup="menu"
        :aria-expanded="bookMenuOpen"
        title="Choose a book"
        @click="bookMenu?.toggle($event)"
      >
        <i class="pi pi-book book-icon" aria-hidden="true" />
        <span class="book-name">{{ allBooks ? 'All books' : book?.name }}</span>
        <i class="pi pi-chevron-down chevron" aria-hidden="true" />
      </button>
      <Menu
        ref="bookMenu"
        :model="bookItems"
        :pt="bookMenuPt"
        popup
        aria-label="Books"
        @show="bookMenuOpen = true"
        @hide="bookMenuOpen = false"
      />
    </div>

    <template v-if="navigation.settings.foldersEnabled">
      <button v-if="manage" type="button" class="add" @click="open('Add folder')">
        <i class="pi pi-plus" aria-hidden="true" /> Add folder
      </button>
      <ul class="folders">
        <li class="item">
          <button
            type="button"
            class="row"
            :aria-current="!folderId ? 'true' : undefined"
            @click="emit('select', allBooks ? 'all' : bookId)"
          >
            <span class="tab all" aria-hidden="true"></span>
            <span class="folder-name">All pages</span>
          </button>
        </li>
        <li v-for="f in rows" :key="f.id" class="item" :class="{ child: f.parentId, target: dropTarget === f.id }">
          <button
            type="button"
            class="row"
            :aria-current="f.id === folderId ? 'true' : undefined"
            :title="f.path"
            :draggable="manage && !f.isDefault"
            @dragstart="startFolder($event, f)"
            @dragover="over($event, f.bookId, f)"
            @dragleave="dropTarget = null"
            @drop.prevent="drop(f.bookId, f)"
            @click="emit('select', f.bookId, f.id)"
          >
            <span class="tab bar" :style="f.color ? { background: f.color } : undefined" aria-hidden="true"></span>
            <span class="folder-name"
              ><span class="ellipsis">{{ f.name }}</span
              ><small v-if="showBookName" class="muted ellipsis">{{ bookName(f.bookId) }}</small></span
            >
          </button>
          <Button
            v-if="manage && f.id === folderId"
            icon="pi pi-pencil"
            text
            rounded
            size="small"
            severity="secondary"
            class="edit"
            aria-label="Edit folder"
            title="Edit folder"
            @click="open('Edit folder')"
          />
        </li>
      </ul>
    </template>

    <div
      v-if="(draggedPage || draggedFolder) && (navigation.settings.booksEnabled || draggedFolder)"
      class="drop-books"
    >
      <div class="drop-title muted">Move to a book</div>
      <div
        v-for="b in navigation.books.filter((b) => navigation.settings.booksEnabled || b.id === draggedFolder?.bookId)"
        :key="b.id"
        class="book-target"
        :class="{ target: dropTarget === b.id }"
        @dragover="over($event, b.id)"
        @dragleave="dropTarget = null"
        @drop.prevent="drop(b.id)"
      >
        <i class="pi pi-book" aria-hidden="true" /> {{ b.name }}
      </div>
    </div>

    <Dialog
      :visible="!!editor"
      modal
      :header="editor ?? ''"
      :style="{ width: '26rem' }"
      :breakpoints="{ '480px': '95vw' }"
      @update:visible="editor = null"
    >
      <form id="kb-nav-editor" class="form" novalidate @submit.prevent="save">
        <div class="field">
          <label for="kb-nav-name">Name</label>
          <InputText id="kb-nav-name" v-model="name" maxlength="120" autofocus fluid />
        </div>
        <template v-if="!editingBook">
          <div v-if="navigation.settings.booksEnabled" class="field">
            <label for="kb-nav-book">Book</label>
            <Select
              v-model="targetBook"
              :options="bookChoices"
              option-label="label"
              option-value="value"
              input-id="kb-nav-book"
              aria-label="Book of the folder"
              :disabled="lockedRoot"
              fluid
              @change="parentId = null"
            />
          </div>
          <div class="field">
            <label for="kb-nav-parent">Parent folder</label>
            <Select
              v-model="parentId"
              :options="parentChoices"
              option-label="label"
              option-value="value"
              input-id="kb-nav-parent"
              aria-label="Parent folder"
              placeholder="Top level"
              :disabled="!canNest"
              fluid
            />
            <small v-if="!canNest" class="field-hint">{{
              lockedRoot ? 'The book’s first folder stays at the top.' : 'It has subfolders: it stays at the top.'
            }}</small>
          </div>
          <div class="field">
            <label for="kb-nav-colour">Colour</label>
            <ColorField v-model="color" label="Folder colour" input-id="kb-nav-colour" clearable />
          </div>
        </template>
      </form>
      <template #footer>
        <Button label="Cancel" severity="secondary" text @click="editor = null" />
        <Button type="submit" form="kb-nav-editor" label="Save" :loading="busy" :disabled="!name.trim()" />
      </template>
    </Dialog>
  </nav>
</template>

<style scoped>
.tree {
  --kb-nav-hover: color-mix(in srgb, var(--pnmt-text) 5%, transparent);
  --kb-nav-current: color-mix(in srgb, var(--pnmt-text) 10%, transparent);
  display: flex;
  flex-direction: column;
  min-width: 0;
  overflow: auto;
  background: var(--pnmt-panel);
}

.book-bar {
  position: sticky;
  top: 0;
  z-index: 1;
  border-bottom: 1px solid var(--pnmt-border);
  background: var(--pnmt-bg);
}

.book-switch {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  width: 100%;
  min-height: 3.25rem;
  padding: 0 var(--pnmt-space-3);
  border: 0;
  background: transparent;
  color: inherit;
  font: inherit;
  font-size: 1.071rem;
  font-weight: 600;
  text-align: left;
  cursor: pointer;
}

.book-switch:hover {
  background: var(--kb-nav-hover);
}

.book-icon {
  color: var(--p-primary-color);
  font-size: 1.15rem;
}

.book-name {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.chevron {
  color: var(--pnmt-muted);
  font-size: 0.75rem;
}

.add {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  min-height: 2.75rem;
  padding: 0 var(--pnmt-space-3);
  border: 0;
  border-bottom: 1px solid var(--pnmt-border);
  background: transparent;
  color: var(--p-primary-color);
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.add:hover {
  background: var(--kb-nav-hover);
}

.folders {
  list-style: none;
  margin: 0;
  padding: 0;
}

.item {
  position: relative;
}

.row {
  position: relative;
  display: flex;
  align-items: center;
  width: 100%;
  min-height: 2.75rem;
  padding: 0.4rem var(--pnmt-space-3) 0.4rem 1.75rem;
  border: 0;
  background: transparent;
  color: inherit;
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.item.child .row {
  padding-left: 2.75rem;
}

.item:has(.edit) .row {
  padding-right: 2.5rem;
}

.row:hover {
  background: var(--kb-nav-hover);
}

.row[aria-current='true'] {
  background: var(--kb-nav-current);
  font-weight: 600;
}

.item.target .row,
.book-target.target {
  outline: 2px dashed var(--p-primary-color);
  outline-offset: -2px;
}

/* The folder's coloured tab at the row's left edge, grey without a colour. */
.tab {
  position: absolute;
  top: 0.6rem;
  bottom: 0.6rem;
  left: 0.5rem;
  width: 0.4rem;
  border-radius: 0.2rem;
  background: color-mix(in srgb, var(--pnmt-muted) 45%, transparent);
}

.item.child .tab {
  left: 1.5rem;
}

.tab.all {
  background: transparent;
}

.folder-name {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.folder-name small {
  font-weight: 400;
}

.edit {
  position: absolute;
  top: 50%;
  right: 0.25rem;
  transform: translateY(-50%);
}

.drop-books {
  position: sticky;
  bottom: 0;
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-1);
  max-height: 40%;
  margin-top: auto;
  padding: var(--pnmt-space-2) var(--pnmt-space-3) var(--pnmt-space-3);
  overflow: auto;
  border-top: 1px solid var(--pnmt-border);
  background: var(--pnmt-panel);
}

.drop-title {
  font-size: 0.857rem;
}

.book-target {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  padding: var(--pnmt-space-2);
  border: 1px dashed var(--pnmt-border);
  border-radius: var(--p-border-radius-sm);
}

.book-target .pi {
  color: var(--pnmt-muted);
}
</style>
