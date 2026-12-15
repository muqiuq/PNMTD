import { designOf, designs, type Design } from '@/design/catalogue'
import { mix } from '@/design/colour'

/**
 * The roadboard's designs (docs/roadboard-plan.md §11.1): the admin UI's catalogue, turned into the roadboard's own variables, so a phone
 * can look like the GUI its person knows. Chosen per browser, kept apart from the app's data so a disconnect doesn't reset it.
 */
export const designKey = 'pnmt-road-design'

export { designs }

export function savedDesign(): Design | null {
  try {
    return designOf(localStorage.getItem(designKey))
  } catch {
    return null
  }
}

export function saveDesign(id: string | null): void {
  try {
    if (id) localStorage.setItem(designKey, id)
    else localStorage.removeItem(designKey)
  } catch {
    // Private mode: the choice lasts this visit.
  }
}

/** The design as the roadboard's variables; nothing for Default, whose colours are road.css's own. */
export function roadVariables(d: Design | null): Record<string, string> {
  if (!d) return {}
  const ok = d.status?.ok ?? (d.dark ? '#6fd39c' : '#146c3a')
  const warn = d.status?.warn ?? (d.dark ? '#f5c451' : '#7a4f00')
  const fail = d.status?.fail ?? (d.dark ? '#ff8a80' : '#a1241c')
  return {
    '--road-bg': d.page.bg,
    '--road-surface': d.page.panel,
    '--road-text': d.page.text,
    '--road-muted': d.page.muted,
    '--road-line': d.page.border,
    '--road-accent': d.primary.color,
    '--road-on-accent': d.primary.on,
    '--road-ok': ok,
    '--road-warn': warn,
    '--road-fail': fail,
    '--road-ok-bg': mix(d.page.panel, ok, 0.14),
    '--road-warn-bg': mix(d.page.panel, warn, 0.16),
    '--road-fail-bg': mix(d.page.panel, fail, 0.14),
    '--road-info-bg': mix(d.page.panel, d.primary.color, 0.12),
    '--road-maint-bg': mix(d.page.panel, '#7c4dff', 0.14),
    '--road-radius': d.radius.panel,
    '--road-control-radius': d.pill ? '999px' : d.radius.control,
    '--road-bar-bg': d.bar.bg,
    '--road-bar-text': d.bar.text,
    '--road-bar-stripe': d.bar.stripe ?? 'none',
    '--road-brand': d.bar.text,
    ...(d.font?.body ? { '--road-font': d.font.body } : {}),
    'color-scheme': d.dark ? 'dark' : 'light',
  }
}

/** A tile's miniature in the picker: the design's own colours. */
export function swatch(d: Design | null): Record<string, string> {
  if (!d) return {}
  return {
    '--sw-bg': d.page.bg,
    '--sw-bar': d.bar.bg,
    '--sw-panel': d.page.panel,
    '--sw-text': d.page.text,
    '--sw-accent': d.primary.color,
  }
}
