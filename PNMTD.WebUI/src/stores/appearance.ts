import { defineStore } from 'pinia'
import { computed, ref, watch, watchEffect } from 'vue'
import { darkClass } from '@/design/preset'
import { designCss, designOf, type Design } from '@/design/designs'
import { usePreferences } from './preferences'
import { useSession } from './session'

/** The attribute on <html> that names a design (docs/user-designs-plan.md §3.1); absent for Default. */
export const designAttribute = 'data-pnmt-design'

/** A design's rule, once per design shown (§3.3): the page holds no CSS for designs never shown. */
function ensureStyle(design: Design | null) {
  if (!design || document.head.querySelector(`style[data-pnmt-design-style='${design.id}']`)) return
  const style = document.createElement('style')
  style.dataset.pnmtDesignStyle = design.id
  style.textContent = designCss(design)
  document.head.appendChild(style)
}

/**
 * What the page looks like (docs/user-designs-plan.md §3.2), the one writer of <html>'s dark class and design attribute: the
 * picker's preview, else the saved design (or its counterpart, when this browser switched to it), else Default in the browser's
 * light, dark or system mode. The saved design comes with the session (/auth/me, the sign-in), so a page never shows another.
 */
export const useAppearance = defineStore('appearance', () => {
  const session = useSession()
  const preferences = usePreferences()

  /** The picker's draft: a design's id or 'default'; undefined while nothing is previewed. */
  const preview = ref<string | undefined>()

  /** The saved design; null for Default, an unknown id and an older server without the field. */
  const saved = computed(() => designOf(session.user?.designId))
  /** This browser shows the saved design's counterpart. */
  const flipped = computed(() => !!saved.value && preferences.designFlip === saved.value.id)
  const active = computed<Design | null>(() => {
    if (preview.value !== undefined) return designOf(preview.value)
    if (flipped.value) return designOf(saved.value!.counterpart)
    return saved.value
  })
  const dark = computed(() => (active.value ? active.value.dark : preferences.isDark()))
  /** Changes with every change of what is shown: for whatever bakes colours in (Monaco, Mermaid). */
  const key = computed(() => `${active.value?.id ?? 'default'}:${dark.value ? 'dark' : 'light'}`)
  /** Where the sun/moon button goes: the other mode under Default, the counterpart (or back) under a design. */
  const toggleTarget = computed(() => {
    if (!saved.value) return null
    return flipped.value ? saved.value : designOf(saved.value.counterpart)
  })

  /** The sun/moon button: Default's light ↔ dark as ever, else the saved design ↔ its counterpart, in this browser only. */
  function toggle() {
    if (!saved.value) {
      preferences.toggleTheme()
    } else {
      preferences.designFlip = flipped.value ? undefined : saved.value.id
    }
  }

  // Signed out, another account, the session over: the draft goes.
  watch(
    () => session.user?.id,
    () => (preview.value = undefined),
    { flush: 'sync' },
  )

  watchEffect(
    () => {
      const design = active.value
      const root = document.documentElement
      ensureStyle(design)
      root.classList.toggle(darkClass, dark.value)
      if (design) {
        root.setAttribute(designAttribute, design.id)
      } else {
        root.removeAttribute(designAttribute)
      }
    },
    { flush: 'sync' },
  )

  return { preview, saved, flipped, active, dark, key, toggleTarget, toggle }
})
