<script setup lang="ts">
import { useQuery, useQueryClient } from '@tanstack/vue-query'
import Button from 'primevue/button'
import Dialog from 'primevue/dialog'
import InputText from 'primevue/inputtext'
import Tag from 'primevue/tag'
import Textarea from 'primevue/textarea'
import { computed, ref } from 'vue'
import { checklistScheduleApi, checklistScheduleKeys, type ChecklistAssignment } from '@/api/checklistSchedule'
import { codeKind } from '@/api/statusCodes'
import EmptyState from '@/components/EmptyState.vue'
import ErrorState from '@/components/ErrorState.vue'
import { useNotify } from '@/composables/useNotify'
import { formatDay } from '@/format'
import { useSession } from '@/stores/session'
import AssignmentDialog from './AssignmentDialog.vue'
import { assigneeText, clock, minutesText, stateLabel, stateTone } from './schedule'

/**
 * A checklist's assignments on its Overview (docs/checklists-plan.md §6, §8.2): each with who and when, its next occurrence and who it
 * goes to then, its last run and its sensor. With Checklists: Edit (canEdit) they are made, changed, removed, and an occurrence is
 * skipped; an empty checklist offers the request's case, a morning and an evening check of the day's responsible.
 */
const props = defineProps<{ checklistId: string; canEdit: boolean }>()
const session = useSession()
const notify = useNotify()
const queryClient = useQueryClient()
const list = useQuery({
  queryKey: computed(() => checklistScheduleKeys.assignments(props.checklistId)),
  queryFn: () => checklistScheduleApi.assignments(props.checklistId),
})
const items = computed(() => list.data.value ?? [])
const canSensors = computed(() => session.can('Monitoring', 'View'))

const editing = ref<ChecklistAssignment | null>(null)
const preset = ref<'morning' | 'evening' | null>(null)
const dialog = ref(false)
function open(a: ChecklistAssignment | null, p: 'morning' | 'evening' | null = null) {
  editing.value = a
  preset.value = p
  dialog.value = true
}
async function refresh() {
  await queryClient.invalidateQueries({ queryKey: checklistScheduleKeys.all })
}

const removing = ref<ChecklistAssignment | null>(null)
async function remove() {
  const a = removing.value
  if (!a) return
  try {
    await checklistScheduleApi.removeAssignment(props.checklistId, a.id)
    notify.success(`${a.name} removed`, 'Its runs stay in the log.')
    removing.value = null
    await refresh()
  } catch (e) {
    notify.error(e, 'The assignment could not be removed')
  }
}

const skipping = ref<ChecklistAssignment | null>(null)
const skipDay = ref('')
const skipReason = ref('')
const skipBusy = ref(false)
function skip(a: ChecklistAssignment) {
  skipping.value = a
  skipDay.value = a.next?.date ?? ''
  skipReason.value = ''
}
async function confirmSkip() {
  const a = skipping.value
  if (!a) return
  skipBusy.value = true
  try {
    await checklistScheduleApi.skip(a.id, skipDay.value, skipReason.value.trim())
    notify.success(`${a.name} on ${formatDay(skipDay.value)} skipped`)
    skipping.value = null
    await refresh()
  } catch (e) {
    notify.error(e, 'The occurrence could not be skipped')
  } finally {
    skipBusy.value = false
  }
}

const whoNext = (a: ChecklistAssignment) => {
  const w = a.nextWho
  if (!w) return ''
  if (!w.name) return w.as === 'anyone' ? 'anyone with Checklists: Run' : 'nobody yet'
  return w.as && w.as !== 'person' ? `${w.name} (${w.as})` : w.name
}
const deadline = (a: ChecklistAssignment) => minutesText(a.dueAfterMinutes, 'the end of the working day')
const sensorTone = (code: number | null) =>
  code == null ? 'secondary' : ({ Success: 'success', Warning: 'warn', Failure: 'danger' } as const)[codeKind(code)]
</script>

<template>
  <section class="panel" aria-labelledby="assignments-title">
    <header id="assignments-title" class="panel-header">
      Assignments
      <Button
        v-if="canEdit && items.length"
        label="New"
        icon="pi pi-plus"
        size="small"
        text
        class="end"
        @click="open(null)"
      />
    </header>
    <ErrorState v-if="list.isError.value" :error="list.error.value" what="the assignments" @retry="list.refetch()" />
    <ul v-else-if="items.length" class="assignments" aria-label="Assignments">
      <li v-for="a in items" :key="a.id" class="assignment" :class="{ off: !a.enabled }">
        <div class="head">
          <span class="name">{{ a.name }}</span>
          <Tag v-if="!a.enabled" value="Off" severity="secondary" />
          <span class="muted small"
            >{{ a.scheduleText }}, due {{ a.dueAfterMinutes ? `in ${deadline(a)}` : `at ${deadline(a)}` }}</span
          >
          <span v-if="canEdit" class="actions">
            <Button
              v-if="a.next"
              icon="pi pi-forward"
              size="small"
              text
              :aria-label="`Skip an occurrence of ${a.name}`"
              title="Skip an occurrence"
              @click="skip(a)"
            />
            <Button
              icon="pi pi-pencil"
              size="small"
              text
              :aria-label="`Edit ${a.name}`"
              title="Edit"
              @click="open(a)"
            />
            <Button
              icon="pi pi-trash"
              size="small"
              text
              severity="danger"
              :aria-label="`Remove ${a.name}`"
              title="Remove"
              @click="removing = a"
            />
          </span>
        </div>
        <dl class="facts small">
          <dt>For</dt>
          <dd>{{ assigneeText(a) }}</dd>
          <template v-if="a.next">
            <dt>Next</dt>
            <dd>
              {{ formatDay(a.next.date) }}, {{ clock(a.next.opensAt) }} to {{ clock(a.next.dueAt) }}
              <span v-if="whoNext(a)" class="muted">· {{ whoNext(a) }}</span>
            </dd>
          </template>
          <template v-if="a.lastRun">
            <dt>Last run</dt>
            <dd>
              <RouterLink :to="{ name: 'checklist-run', params: { runId: a.lastRun.id } }">{{
                a.lastRun.date ? formatDay(a.lastRun.date) : 'a run'
              }}</RouterLink>
              <Tag
                :value="stateLabel(a.lastRun.state, a.lastRun.late)"
                :severity="stateTone(a.lastRun.state, a.lastRun.late)"
                class="tag"
              />
              <span v-if="a.lastRun.completedByName" class="muted">{{ a.lastRun.completedByName }}</span>
            </dd>
          </template>
          <template v-if="a.sensor">
            <dt>Sensor</dt>
            <dd>
              <RouterLink v-if="canSensors" :to="{ name: 'sensor', params: { id: a.sensor.id } }">{{
                a.sensor.hostName
              }}</RouterLink>
              <span v-else>{{ a.sensor.hostName }}</span>
              <Tag
                v-if="a.sensor.code != null"
                :value="String(a.sensor.code)"
                :severity="sensorTone(a.sensor.code)"
                class="tag"
              />
              <span class="muted ellipsis">{{ a.sensor.message }}</span>
            </dd>
          </template>
          <template v-else-if="a.alertLevel === 'Off' && a.schedule.kind !== 'WhenNeeded'">
            <dt>Sensor</dt>
            <dd class="muted">Off</dd>
          </template>
        </dl>
      </li>
    </ul>
    <EmptyState
      v-else-if="!list.isLoading.value"
      icon="pi pi-calendar-clock"
      title="Nobody is assigned."
      text="Filled when needed, or assign it: who fills it and when."
    >
      <div v-if="canEdit" class="presets">
        <Button label="Morning check" icon="pi pi-sun" size="small" outlined @click="open(null, 'morning')" />
        <Button label="Evening check" icon="pi pi-moon" size="small" outlined @click="open(null, 'evening')" />
        <Button label="Other…" size="small" text @click="open(null)" />
      </div>
    </EmptyState>

    <AssignmentDialog
      v-if="canEdit"
      v-model:visible="dialog"
      :checklist-id="checklistId"
      :assignment="editing"
      :preset="preset"
      @saved="refresh"
    />

    <Dialog
      :visible="!!removing"
      modal
      header="Remove the assignment"
      :style="{ width: '28rem' }"
      @update:visible="(v: boolean) => !v && (removing = null)"
    >
      <p>
        Remove <strong>{{ removing?.name }}</strong>? It makes no more runs and its sensor goes; its runs stay in the
        log.
      </p>
      <div class="form-actions end">
        <Button label="Cancel" text severity="secondary" @click="removing = null" />
        <Button label="Remove" severity="danger" @click="remove" />
      </div>
    </Dialog>

    <Dialog
      :visible="!!skipping"
      modal
      header="Skip an occurrence"
      :style="{ width: '28rem' }"
      @update:visible="(v: boolean) => !v && (skipping = null)"
    >
      <form class="form" novalidate @submit.prevent="confirmSkip">
        <div class="field">
          <label for="skip-day">Day</label>
          <InputText id="skip-day" v-model="skipDay" type="date" />
        </div>
        <div class="field">
          <label for="skip-reason">Why</label>
          <Textarea id="skip-reason" v-model="skipReason" rows="2" maxlength="500" auto-resize />
        </div>
        <div class="form-actions end">
          <Button label="Cancel" text severity="secondary" type="button" @click="skipping = null" />
          <Button type="submit" label="Skip" :disabled="!skipDay || !skipReason.trim()" :loading="skipBusy" />
        </div>
      </form>
    </Dialog>
  </section>
</template>

<style scoped>
.end {
  margin-left: auto;
  justify-content: flex-end;
}

.assignments {
  list-style: none;
  margin: 0;
  padding: 0;
}

.assignment {
  padding: var(--pnmt-space-2) var(--pnmt-space-3);
  border-bottom: 1px solid var(--pnmt-border);
}

.assignment:last-child {
  border-bottom: 0;
}

.assignment.off {
  opacity: 0.7;
}

.head {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}

.name {
  font-weight: 600;
}

.actions {
  margin-left: auto;
  display: inline-flex;
}

.facts {
  margin-top: var(--pnmt-space-1);
  gap: var(--pnmt-space-1) var(--pnmt-space-3);
}

.facts dd {
  display: flex;
  align-items: center;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}

.tag {
  font-size: 0.75rem;
}

.presets {
  display: flex;
  gap: var(--pnmt-space-2);
  flex-wrap: wrap;
}
</style>
