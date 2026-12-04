<script setup lang="ts">
import { computed } from 'vue'
import { designs } from '@/design/designs'

/** The documentation of the designs (docs/user-designs-plan.md). */
const props = defineProps<{ search: string }>()
const text =
  'design theme look colours colors appearance dark light mode sun moon counterpart default picker save cancel ' +
  designs.map((d) => d.name).join(' ')
const show = computed(() => {
  const q = props.search.trim().toLowerCase()
  return !q || text.toLowerCase().includes(q)
})
</script>

<template>
  <section v-if="show" class="panel" aria-labelledby="designs-docs-title">
    <div id="designs-docs-title" class="panel-header">Designs</div>
    <div class="panel-body prose">
      <p>
        <strong>Each person chooses how PNMT looks</strong>: <em>Design</em> in the user menu (top right) shows a tile
        per design. A click shows the design on the page at once; <em>Save design</em> keeps it on your account, so it
        follows you to every browser; <em>Cancel</em> shows the saved one again. A design changes colours, corners,
        fonts and the app bar, never what a colour means: OK, warning and failure look the same in every design.
      </p>
      <ul>
        <li>
          <strong>Default</strong> is PNMT as it always was. Its light, dark or system mode belongs to the browser, and
          the sun/moon button switches it there.
        </li>
        <li>
          <strong>Every other design is light or dark</strong>, and has a partner of the other kind. The sun/moon button
          switches to the partner and back, in this browser only: the saved design stays as it is.
        </li>
        <li>
          The sign-in page always shows Default. Boards keep their own theme (a board's <em>Look</em> tab), whatever
          design the person editing them has.
        </li>
      </ul>
    </div>
  </section>
</template>
