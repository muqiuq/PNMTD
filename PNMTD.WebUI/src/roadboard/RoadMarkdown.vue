<script lang="ts">
import { defineComponent, h } from 'vue'
import { noteNodes } from '@/shared/markdownNodes'

/** A text element's Markdown (docs/roadboard-plan.md §7.1): the boards' renderer, as Vue nodes, never an HTML string. */
export default defineComponent({
  props: { markdown: { type: String, required: true } },
  setup(props) {
    return () => h('div', { class: 'road-md' }, noteNodes(props.markdown))
  },
})
</script>
