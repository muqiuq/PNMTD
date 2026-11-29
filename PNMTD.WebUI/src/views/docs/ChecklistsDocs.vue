<script setup lang="ts">
import { computed } from 'vue'
import CodeTag from '@/components/CodeTag.vue'

/**
 * The documentation of checklists (docs/checklists-plan.md): what a checklist, a run, an assignment and an occurrence are; filling one
 * out, the states, the day's responsible in the morning and the evening, reminders and the sensor's codes, the shift log and the handover,
 * where checklists show elsewhere (the calendar, each item's history, the board element, the knowledge map, the search), the rights, and
 * what MCP and Cookie may do: read, never fill a run.
 */
const props = defineProps<{ search: string }>()
const text =
  'checklists checklist routine run runs fill out filling tick ticked sections items check value text unit range photo help page ' +
  'required not applicable n/a problem comment revision revisions history key assignment assignments occurrence occurrences ' +
  'morning evening day responsible availability plan start of the working day end of the working day at a time weekly monthly ' +
  'when needed deadline due window late missed skipped cancelled waiting open in progress done done with problems completed late ' +
  'reopen reminder reminders escalation stand-in sensor checklist_done checklist_overdue checklist_problem checklist_missed 236 436 ' +
  '437 438 936 937 938 shift log handover handover note today calendar item history board checklists today knowledge map search ' +
  'operations rights view run edit manage mcp cookie checklists_list checklist_get checklists_today checklist_runs_list ' +
  'checklist_run_get checklist_log checklist_create checklist_update checklist_link checklist_unlink checklist_assignment_set ' +
  'checklist_assignment_remove print import task list'
const show = computed(() => {
  const q = props.search.trim().toLowerCase()
  return !q || text.includes(q)
})
</script>

<template>
  <section v-if="show" class="panel" aria-labelledby="checklists-docs-title" data-test="checklists-docs">
    <div id="checklists-docs-title" class="panel-header">Checklists</div>
    <div class="panel-body prose">
      <p>
        <strong>A checklist is a routine, set up once and done often</strong> (Operations → Checklists): sections of
        items to tick, such as the morning check of the day's responsible. Each time it is filled out is a <em>run</em>,
        kept with who ticked what and when; that is the record, and it can be looked at later.
      </p>
      <ul>
        <li>
          <strong>Items</strong> are <em>Check</em> (a checkbox), <em>Value</em> (a number with a unit and an expected
          range: a value outside it is a problem) or <em>Text</em> (a short answer). Each can be required, allow
          <em>not applicable</em> with a reason, ask for a photo, have help and a knowledge base page beside it, and
          take a one-line comment in a run. <em>Problem…</em> marks one, always with a note.
        </li>
        <li>
          <strong>Every saved change is a revision.</strong> A run keeps the revision it began with, so an old run shows
          what was asked then; an item keeps its key across revisions, so a reworded item keeps its history.
        </li>
        <li>
          <strong>An assignment says who fills it and when:</strong> the availability plan's responsible of the day
          (then the plan's chain), a responsibility's responsible, a person, a group's members who work that day, or
          anyone; at the start or the end of the working day, at a time, weekly, monthly, or when needed. Each due date
          is an <em>occurrence</em> with a run of its own. The request's case is two: <em>Morning</em> and
          <em>Evening</em>. Closed days have no runs unless the assignment says <em>also on closed days</em>.
        </li>
        <li>
          <strong>A run's states:</strong> waiting, open, in progress, done, done with problems, missed (its window
          ended; it can still be completed, as <em>completed late</em>), skipped and cancelled. Completed after its
          deadline, it is <em>late</em>.
        </li>
        <li>
          <strong>When a run isn't done,</strong> its person is reminded before the deadline and told at it, and the
          next one in the chain after the escalation time. An assignment's sensor tells the team through the
          notification rules: <CodeTag :code="236" compact /> done, <CodeTag :code="436" compact /> overdue,
          <CodeTag :code="437" compact /> done with problems, <CodeTag :code="438" compact /> missed, each with its
          warning twin (936, 937, 938) when the assignment's level is <em>Warning</em>.
        </li>
        <li>
          <strong>The shift log</strong> is a day per row: the day's responsible, the day's runs in time order with who,
          the times, the state and the problems, and the handover notes in full. The last handover note shows at the top
          of the next run: the evening's in the next working day's morning check.
        </li>
        <li>
          <strong>A checklist's <em>Runs</em> tab</strong> has a calendar, a month per row with a line per assignment
          and a square per occurrence: green done, amber late or with problems, red missed, grey skipped, outlined open
          or waiting, each with its glyph; runs when needed are dots. Below it, <strong>each item's history</strong>: a
          Value item as a small line with its expected range as a band, a Check or Text item as a row of outcomes. Each
          square and point opens its run.
        </li>
        <li>
          <strong>Elsewhere:</strong> the board element <em>Checklists today</em> shows today's runs of the checklists
          or assignments chosen, with their state, who and when (it needs <em>Checklists: View</em> to add); the
          knowledge map shows checklists linked to their pages, hosts and locations and to their items' help pages
          (<code>focus=checklist:…</code>); the global search finds checklists by name, summary and an item's text.
        </li>
        <li>
          <strong>Rights</strong> (<em>Checklists</em>): View sees checklists, runs, the log and the history; Run starts
          and fills out any run; Edit changes checklists, assignments and links, and skips an occurrence; Manage
          archives and deletes, reopens runs and keeps the settings. Whoever a run is for fills it without any right.
        </li>
        <li>
          <strong>Over MCP and for Cookie:</strong> <code>checklists_list</code>, <code>checklist_get</code>,
          <code>checklists_today</code>, <code>checklist_runs_list</code>, <code>checklist_run_get</code> and
          <code>checklist_log</code> read them, what people wrote in runs as untrusted text. Over MCP with
          <em>Edit</em>, <code>checklist_create</code>, <code>checklist_update</code>, <code>checklist_link</code>,
          <code>checklist_unlink</code>, <code>checklist_assignment_set</code> and
          <code>checklist_assignment_remove</code> change them. No tool fills out a run: a checklist's worth is that a
          person looked.
        </li>
      </ul>
    </div>
  </section>
</template>
