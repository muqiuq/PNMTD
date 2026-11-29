<script setup lang="ts">
import type { ChecklistItemView, ChecklistRun, ChecklistRunItem, ChecklistSectionView } from '@/api/checklists'
import { formatAbsolute, formatDay, formatTime } from '@/format'
import { outcomeLabels, rangeText, stateText } from './checklists'

/**
 * The printed checklist (docs/checklists-plan.md §4.3): a plain page with empty boxes and lines, for a clipboard in the server room;
 * with a run, its ticks, values and comments, who and when. Only on paper: on the screen the page itself shows. The page hides the
 * drawer, the bar and its screen content (`.checklist-screen`) while printing.
 */
defineProps<{
  name: string
  summary?: string | null
  revision: number
  sections: readonly (
    ChecklistSectionView | { key: string; title: string; help?: string | null; items: readonly ChecklistRunItem[] }
  )[]
  run?: ChecklistRun | null
}>()

const entryOf = (item: ChecklistItemView | ChecklistRunItem) => ('entry' in item ? item.entry : null)
const mark = (item: ChecklistItemView | ChecklistRunItem) => {
  const outcome = entryOf(item)?.outcome
  return outcome === 'Done' ? '☑' : outcome === 'NotApplicable' ? '–' : outcome === 'Problem' ? '⚠' : '☐'
}
</script>

<template>
  <div class="checklist-print" aria-hidden="true">
    <h1>{{ name }}</h1>
    <p v-if="summary" class="summary">{{ summary }}</p>
    <p class="meta">
      <template v-if="run">
        {{ formatDay(run.day) }}<template v-if="run.assignment"> · {{ run.assignment.name }}</template> ·
        {{ stateText(run.state, run.late)
        }}<template v-if="run.completedAt">
          · completed {{ formatAbsolute(run.completedAt) }} by {{ run.completedByName }}</template
        >
        · revision {{ run.revisionNumber }}
      </template>
      <template v-else>Revision {{ revision }} · Date ____________ · Done by ______________________</template>
    </p>
    <section v-for="s in sections" :key="s.key">
      <h2>{{ s.title }}</h2>
      <p v-if="s.help" class="help">{{ s.help }}</p>
      <table>
        <tbody>
          <tr v-for="i in s.items" :key="i.key">
            <td class="box">{{ mark(i) }}</td>
            <td class="text">
              {{ i.text }}<span v-if="!i.required" class="optional"> (optional)</span>
              <span v-if="i.kind === 'Value' && rangeText(i)" class="optional"> · {{ rangeText(i) }}</span>
              <div v-if="entryOf(i)?.comment" class="comment">{{ entryOf(i)?.comment }}</div>
            </td>
            <td class="answer">
              <template v-if="entryOf(i)">
                <span v-if="entryOf(i)?.value">{{ entryOf(i)?.value }}{{ i.unit ? ` ${i.unit}` : '' }}</span>
                <span v-else-if="entryOf(i)?.outcome && entryOf(i)?.outcome !== 'Done'">{{
                  outcomeLabels[entryOf(i)!.outcome!]
                }}</span>
              </template>
              <template v-else-if="i.kind !== 'Check'">______________{{ i.unit ? ` ${i.unit}` : '' }}</template>
            </td>
            <td class="who">
              <template v-if="entryOf(i)?.outcome">{{ entryOf(i)?.byName }} {{ formatTime(entryOf(i)!.at) }}</template>
            </td>
          </tr>
        </tbody>
      </table>
    </section>
    <template v-if="run">
      <h2 v-if="run.handoverNote">Handover note</h2>
      <p v-if="run.handoverNote" class="note">{{ run.handoverNote }}</p>
      <h2 v-if="run.note">Note</h2>
      <p v-if="run.note" class="note">{{ run.note }}</p>
    </template>
    <p v-else class="sign">Problems and notes:<br /><br /><br />Signature ______________________</p>
  </div>
</template>

<style>
.checklist-print {
  display: none;
}

@media print {
  body:has(.checklist-print) .drawer,
  body:has(.checklist-print) .app-bar,
  body:has(.checklist-print) .checklist-screen {
    display: none !important;
  }

  .checklist-print {
    display: block;
    color: #000;
    font-size: 11pt;
  }

  .checklist-print h1 {
    font-size: 16pt;
    margin: 0 0 4pt;
  }

  .checklist-print h2 {
    font-size: 12pt;
    margin: 12pt 0 4pt;
    break-after: avoid;
  }

  .checklist-print .meta,
  .checklist-print .summary,
  .checklist-print .help {
    margin: 0 0 6pt;
  }

  .checklist-print table {
    width: 100%;
    border-collapse: collapse;
  }

  .checklist-print tr {
    break-inside: avoid;
  }

  .checklist-print td {
    border-bottom: 0.5pt solid #999;
    padding: 4pt 4pt;
    vertical-align: top;
  }

  .checklist-print .box {
    width: 1.5em;
    font-size: 14pt;
    line-height: 1;
  }

  .checklist-print .answer {
    width: 28%;
  }

  .checklist-print .who {
    width: 18%;
    font-size: 9pt;
  }

  .checklist-print .optional,
  .checklist-print .comment {
    font-size: 9pt;
  }

  .checklist-print .note {
    white-space: pre-wrap;
  }
}
</style>
