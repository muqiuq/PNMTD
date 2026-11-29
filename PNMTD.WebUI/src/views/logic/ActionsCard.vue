<script setup lang="ts">
import Button from 'primevue/button'
import Menu from 'primevue/menu'
import ToggleSwitch from 'primevue/toggleswitch'
import { computed, ref } from 'vue'
import type { LogicActionKind, LogicBrief } from '@/api/logic'
import ActionCard from './ActionCard.vue'
import { actionKinds, endActionKinds, moveTo, newAction, step, type DraftAction } from './draft'
import { useEditor } from './editorContext'
import { actionIcons, actionLabels } from './labels'

/**
 * Then (docs/logic-plan.md §4.3), or When it's over (§4.4): Add action, a card per action in order, moved by dragging or the arrows.
 * When it's over also has the board actions' Withdraw, the same switch as on their cards.
 */
const actions = defineModel<DraftAction[]>({ required: true })
/** The board actions of Then, for When it's over's withdraw. */
const boards = defineModel<DraftAction[]>('boards', { default: () => [] })
const props = defineProps<{
  end?: boolean
  reactedBy?: LogicBrief[] | null
  sample: { host: string; sensor: string; code: number }
}>()
const { canEdit } = useEditor()

const menu = ref<InstanceType<typeof Menu> | null>(null)
const menuId = computed(() => (props.end ? 'logic-add-end-action' : 'logic-add-action'))
const kinds = computed<LogicActionKind[]>(() => (props.end ? endActionKinds : actionKinds))
const addItems = computed(() =>
  kinds.value.map((k) => ({ label: actionLabels[k], icon: actionIcons[k], command: () => add(k) })),
)
function add(kind: LogicActionKind) {
  const a = newAction(kind, props.end)
  actions.value = [...actions.value, a]
  setTimeout(() =>
    document
      .getElementById(`logic-${props.end ? 'end' : 'action'}-${a.uid}-title`)
      ?.scrollIntoView?.({ block: 'nearest' }),
  )
}
const remove = (a: DraftAction) => (actions.value = actions.value.filter((x) => x.uid !== a.uid))
const move = (a: DraftAction, by: -1 | 1) => (actions.value = step(actions.value, a.uid, by))

const dragging = ref<string | null>(null)
function dragStart(event: DragEvent, a: DraftAction) {
  dragging.value = a.uid
  event.dataTransfer?.setData('text/plain', a.uid)
  if (event.dataTransfer) event.dataTransfer.effectAllowed = 'move'
}
function drop(event: DragEvent, index: number) {
  if (!dragging.value) return
  event.preventDefault()
  const from = actions.value.findIndex((a) => a.uid === dragging.value)
  actions.value = moveTo(actions.value, dragging.value, from < index ? index + 1 : index)
  dragging.value = null
}
const withdrawable = computed(() => boards.value.filter((a) => a.kind === 'BoardMessage'))
</script>

<template>
  <section
    class="panel"
    :aria-labelledby="end ? 'logic-over-title' : 'logic-then-title'"
    :data-test="end ? 'logic-over' : 'logic-then'"
  >
    <div :id="end ? 'logic-over-title' : 'logic-then-title'" class="panel-header">
      <i :class="end ? 'pi pi-flag' : 'pi pi-bolt'" class="muted" aria-hidden="true" />
      {{ end ? "When it's over" : 'Then' }}
      <span class="muted small">{{
        end ? 'the sensor no longer matches: back to OK, another code, or acknowledged' : 'in order; each stands alone'
      }}</span>
    </div>
    <div class="panel-body list">
      <template v-if="end && withdrawable.length">
        <label v-for="b in withdrawable" :key="b.uid" class="switch">
          <ToggleSwitch v-model="b.withdrawWhenOver" :disabled="!canEdit" data-test="over-withdraw" />
          <span>Withdraw the board message of action {{ boards.indexOf(b) + 1 }}</span>
        </label>
      </template>
      <p v-if="!actions.length && !(end && withdrawable.length)" class="muted small">
        {{ end ? "Nothing when it's over." : 'No action yet: add one.' }}
      </p>
      <div
        v-for="(a, i) in actions"
        :key="a.uid"
        :class="{ dragging: dragging === a.uid }"
        @dragover.prevent
        @drop="drop($event, i)"
      >
        <ActionCard
          v-model="actions[i]!"
          :index="i"
          :count="actions.length"
          :end="end"
          :reacted-by="reactedBy"
          :sample="sample"
          @remove="remove(a)"
          @move="(by) => move(a, by)"
          @dragstart="(e) => dragStart(e, a)"
          @dragend="dragging = null"
        />
      </div>
      <div v-if="canEdit">
        <Button
          :label="end ? 'Add an end action' : 'Add action'"
          icon="pi pi-plus"
          size="small"
          severity="secondary"
          aria-haspopup="true"
          :aria-controls="menuId"
          :data-test="end ? 'add-end-action' : 'add-action'"
          @click="(e: Event) => menu?.toggle(e)"
        />
        <Menu :id="menuId" ref="menu" :model="addItems" popup />
      </div>
    </div>
  </section>
</template>

<style scoped>
.list {
  display: flex;
  flex-direction: column;
  gap: var(--pnmt-space-3);
}

.switch {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
}

.dragging {
  opacity: 0.5;
}

.small {
  font-size: 0.857rem;
  font-weight: 400;
}
</style>
