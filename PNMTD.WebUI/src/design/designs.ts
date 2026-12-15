import { palette } from '@primeuix/themes'
import { mix } from './colour'
import type { Design } from './catalogue'

export { designOf, designs, type Design } from './catalogue'

const steps = [50, 100, 200, 300, 400, 500, 600, 700, 800, 900, 950] as const
/** Light: how far each step is from the panel towards the text. */
const lightSteps = [0.03, 0.06, 0.12, 0.22, 0.38, 0.52, 0.64, 0.74, 0.84, 0.92, 0.97]
/** Dark: how far each step up to 800 is from the panel towards the text; 900 is the panel, 950 below it. */
const darkSteps = [0.94, 0.88, 0.78, 0.66, 0.52, 0.4, 0.28, 0.18, 0.09]

/** The surface steps 0…950 as Aura uses them: content on 0 (light) or 900 (dark), text towards 950 (light) or 0 (dark). */
function surface(d: Design): Record<string, string> {
  const { panel, text } = d.page
  if (!d.dark) {
    return { 0: panel, ...Object.fromEntries(steps.map((s, i) => [s, mix(panel, text, lightSteps[i]!)])) }
  }
  return {
    0: text,
    ...Object.fromEntries(darkSteps.map((w, i) => [steps[i], mix(panel, text, w)])),
    900: panel,
    950: mix(panel, '#000000', 0.3),
  }
}

/** Every variable the design sets on <html>, in order. */
export function designVariables(d: Design): [string, string][] {
  const out: [string, string][] = []
  const set = (name: string, value: string | undefined) => value !== undefined && out.push([name, value])
  const primary = palette(d.primary.color) as Record<string, string>
  for (const s of steps) set(`--p-primary-${s}`, primary[s])
  const towards = d.dark ? '#ffffff' : '#000000'
  set('--p-primary-color', d.primary.color)
  set('--p-primary-contrast-color', d.primary.on)
  set('--p-primary-hover-color', mix(d.primary.color, towards, 0.15))
  set('--p-primary-active-color', mix(d.primary.color, towards, 0.28))
  for (const [s, v] of Object.entries(surface(d))) set(`--p-surface-${s}`, v)
  set('--p-text-color', d.page.text)
  set('--p-text-hover-color', d.page.text)
  set('--p-text-muted-color', d.page.muted)
  set('--p-text-hover-muted-color', d.page.text)
  set('--p-content-background', d.page.panel)
  set('--p-content-border-color', d.page.border)
  set('--p-form-field-background', d.field ?? (d.dark ? mix(d.page.panel, '#000000', 0.3) : d.page.panel))
  set('--p-form-field-color', d.page.text)
  // The mixed steps would give a faint placeholder (Aura takes surface 500 or 400): the muted text instead.
  set('--p-form-field-placeholder-color', d.page.muted)
  set('--p-focus-ring-color', d.focus ?? d.primary.color)
  if (d.dark) set('--p-highlight-color', d.page.text)
  set('--p-border-radius-xs', d.radius.control)
  set('--p-border-radius-sm', d.radius.control)
  set('--p-border-radius-md', d.radius.control)
  set('--p-border-radius-lg', d.radius.panel)
  set('--p-border-radius-xl', d.radius.overlay)
  set('--p-form-field-border-radius', d.radius.control)
  set('--p-overlay-select-border-radius', d.radius.control)
  set('--p-overlay-popover-border-radius', d.radius.control)
  set('--p-overlay-modal-border-radius', d.radius.overlay)
  if (d.pill) set('--p-button-border-radius', '999px')
  for (const [name, value] of Object.entries(d.vars ?? {})) {
    const at = out.findIndex(([n]) => n === name)
    if (at >= 0) out.splice(at, 1)
    set(name, value)
  }
  set('--pnmt-bg', d.page.bg)
  set('--pnmt-panel', d.page.panel)
  set('--pnmt-border', d.page.border)
  set('--pnmt-text', d.page.text)
  set('--pnmt-muted', d.page.muted)
  set('--pnmt-panel-radius', d.radius.panel)
  set('--pnmt-font', d.font?.body)
  set('--pnmt-heading-font', d.font?.heading)
  set('--pnmt-mono', d.font?.mono)
  set('--pnmt-bar-bg', d.bar.bg)
  set('--pnmt-bar-text', d.bar.text)
  set('--pnmt-bar-border', d.bar.border ?? d.bar.bg)
  set('--pnmt-bar-stripe', d.bar.stripe ?? 'none')
  set('--pnmt-ok', d.status?.ok)
  set('--pnmt-warn', d.status?.warn)
  set('--pnmt-fail', d.status?.fail)
  return out
}

/** The design's rule (§3.1): 0,2,1 beats PrimeVue's :root and .pnmt-dark, and base.css's :root.pnmt-dark. */
export function designCss(d: Design): string {
  const body = designVariables(d)
    .map(([n, v]) => `  ${n}: ${v};`)
    .join('\n')
  return `html:root[data-pnmt-design='${d.id}'] {\n${body}\n}\n`
}

/** The miniature of a tile: the design's colours and corners as variables of the tile alone. */
export function tileStyle(d: Design | null): Record<string, string> {
  if (!d) return {}
  return {
    '--tile-bg': d.page.bg,
    '--tile-bar': d.bar.bg,
    '--tile-bar-text': d.bar.text,
    '--tile-stripe': d.bar.stripe ?? 'none',
    '--tile-panel': d.page.panel,
    '--tile-border': d.page.border,
    '--tile-text': d.page.text,
    '--tile-accent': d.primary.color,
    '--tile-radius': d.radius.panel,
    '--tile-control-radius': d.pill ? '999px' : d.radius.control,
  }
}
