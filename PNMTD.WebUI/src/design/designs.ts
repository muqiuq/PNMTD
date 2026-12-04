import { palette } from '@primeuix/themes'
import { mix } from './colour'

/**
 * The designs of the admin UI (docs/user-designs-plan.md §3.3, §4): Default is not one of them (no attribute, the preset as it is).
 * Each design is written as one rule on <html>, `html:root[data-pnmt-design='id']`, that sets PrimeVue's palette, semantic and a few
 * component variables plus base.css's; PrimeVue declares its variables on <html> too, so every component follows. decor.css adds
 * what variables can't say (bevels, gloss, stripes). The server keeps the same ids (UserDesigns.Ids), and a test compares them.
 */
export interface Design {
  id: string
  name: string
  line: string
  dark: boolean
  /** The design of the other scheme the sun/moon button shows (§2.2). */
  counterpart: string
  page: { bg: string; panel: string; border: string; text: string; muted: string }
  /** Filled buttons, links, the focus ring; `on` is the text on a filled button. */
  primary: { color: string; on: string }
  /** The app bar; `stripe` a CSS image drawn along its bottom edge. */
  bar: { bg: string; text: string; border?: string; stripe?: string }
  radius: { control: string; panel: string; overlay: string }
  /** Buttons as pills. */
  pill?: boolean
  /** The background of inputs, when it isn't the panel's. */
  field?: string
  focus?: string
  font?: { body?: string; heading?: string; mono?: string }
  /** High contrast only: a status colour's shade, never its hue (§2.1, decision 5). */
  status?: { ok?: string; warn?: string; fail?: string }
  /** Further PrimeVue variables. */
  vars?: Record<string, string>
}

const fonts = {
  system: "system-ui, -apple-system, 'Segoe UI', Roboto, 'Helvetica Neue', Arial, sans-serif",
  helvetica: "'Helvetica Neue', Helvetica, Arial, 'Nimbus Sans', 'Liberation Sans', sans-serif",
  mono: "'JetBrains Mono Variable', ui-monospace, 'SFMono-Regular', Menlo, monospace",
  tahoma: "Tahoma, 'Trebuchet MS', Verdana, 'DejaVu Sans', sans-serif",
  win95: "'MS Sans Serif', 'Microsoft Sans Serif', Tahoma, Geneva, Verdana, sans-serif",
  ubuntu: "Ubuntu, 'Ubuntu Sans', 'Segoe UI', system-ui, -apple-system, sans-serif",
  futura: "Futura, 'Futura PT', 'Century Gothic', 'Avenir Next', 'URW Gothic', 'Trebuchet MS', sans-serif",
  comic: "'Comic Sans MS', 'Comic Sans', 'Comic Neue', 'Chalkboard SE', 'Comic Relief', cursive",
  aqua: "-apple-system, 'Lucida Grande', 'Helvetica Neue', Helvetica, Arial, sans-serif",
}

const solid = (colour: string) => `linear-gradient(${colour}, ${colour})`
const pride =
  'linear-gradient(90deg, #e40303 16.6%, #ff8c00 16.6% 33.3%, #ffed00 33.3% 50%, #008026 50% 66.6%, #24408e 66.6% 83.3%, #732982 83.3%)'
const square = { control: '0', panel: '0', overlay: '0' }

export const designs: readonly Design[] = [
  {
    id: 'panag-classic',
    name: 'PANAG Classic',
    line: 'PANAG red on light grey, blue actions',
    dark: false,
    counterpart: 'dark',
    page: { bg: '#f5f7fb', panel: '#ffffff', border: '#ced4da', text: '#212529', muted: '#495057' },
    primary: { color: '#0b5ed7', on: '#ffffff' },
    bar: { bg: '#c82333', text: '#ffffff' },
    radius: { control: '5px', panel: '6px', overlay: '8px' },
    font: { body: fonts.system },
  },
  {
    id: 'dark',
    name: 'Dark mode',
    line: 'Dark surfaces with PANAG red, easy on the eyes at night',
    dark: true,
    counterpart: 'panag-classic',
    page: { bg: '#16191d', panel: '#212529', border: '#495057', text: '#dee2e6', muted: '#adb5bd' },
    primary: { color: '#6ea8fe', on: '#0b1220' },
    bar: { bg: '#9b1c2c', text: '#ffffff', border: '#9b1c2c' },
    radius: { control: '5px', panel: '6px', overlay: '8px' },
    font: { body: fonts.system },
  },
  {
    id: 'high-contrast',
    name: 'High contrast',
    line: 'Black on white, strong borders and focus outlines (WCAG AAA)',
    dark: false,
    counterpart: 'high-contrast-dark',
    page: { bg: '#ffffff', panel: '#ffffff', border: '#000000', text: '#000000', muted: '#262626' },
    primary: { color: '#0000c8', on: '#ffffff' },
    bar: { bg: '#000000', text: '#ffffff' },
    radius: { control: '2px', panel: '2px', overlay: '2px' },
    focus: '#0000c8',
    status: { ok: '#0b5a1c', warn: '#7c4a03', fail: '#a30000' },
    vars: { '--p-form-field-border-color': '#000000', '--p-focus-ring-width': '3px' },
  },
  {
    id: 'high-contrast-dark',
    name: 'High contrast dark',
    line: 'White and yellow on black (WCAG AAA)',
    dark: true,
    counterpart: 'high-contrast',
    page: { bg: '#000000', panel: '#000000', border: '#ffffff', text: '#ffffff', muted: '#e6e6e6' },
    primary: { color: '#ffff00', on: '#000000' },
    bar: { bg: '#000000', text: '#ffffff', border: '#ffffff' },
    radius: { control: '2px', panel: '2px', overlay: '2px' },
    focus: '#ffff00',
    field: '#000000',
    status: { ok: '#7dff8a', warn: '#ffd60a', fail: '#ff8a8a' },
    vars: { '--p-form-field-border-color': '#ffffff', '--p-focus-ring-width': '3px', '--p-highlight-color': '#ffff00' },
  },
  {
    id: 'slay',
    name: 'Slay',
    line: 'Violet glam with a pride stripe ✨',
    dark: false,
    counterpart: 'solaris-cde',
    page: { bg: '#f7f0ff', panel: '#ffffff', border: '#d4b8ef', text: '#2a1240', muted: '#5e4a73' },
    primary: { color: '#7b2cbf', on: '#ffffff' },
    bar: { bg: '#5a189a', text: '#ffffff', stripe: pride },
    radius: { control: '8px', panel: '14px', overlay: '16px' },
    pill: true,
  },
  {
    id: 'switzerland',
    name: 'Switzerland',
    line: 'Swiss red and white, Helvetica, flat and strict',
    dark: false,
    counterpart: 'dark',
    page: { bg: '#ffffff', panel: '#ffffff', border: '#cfcfcf', text: '#111111', muted: '#555555' },
    primary: { color: '#d00000', on: '#ffffff' },
    bar: { bg: '#d00000', text: '#ffffff' },
    radius: square,
    font: { body: fonts.helvetica },
    vars: {
      '--p-overlay-select-shadow': 'none',
      '--p-overlay-popover-shadow': 'none',
      '--p-overlay-modal-shadow': 'none',
      '--p-overlay-navigation-shadow': 'none',
    },
  },
  {
    id: 'terminal',
    name: 'Terminal',
    line: 'Green on black, monospace, $ prompts',
    dark: true,
    counterpart: 'game-boy-pocket',
    page: { bg: '#000000', panel: '#000000', border: '#1a7a1a', text: '#33ff33', muted: '#22c422' },
    primary: { color: '#33ff33', on: '#000000' },
    bar: { bg: '#000000', text: '#33ff33', border: '#1a7a1a' },
    radius: square,
    field: '#000000',
    font: { body: fonts.mono, mono: fonts.mono },
    vars: { '--p-highlight-color': '#a6ff8f', '--p-form-field-border-color': '#1a7a1a' },
  },
  {
    id: 'brasil',
    name: 'Brasil',
    line: 'Verde, amarelo e azul – green, yellow and blue',
    dark: false,
    counterpart: 'terminal',
    page: { bg: '#f4fbf6', panel: '#ffffff', border: '#b9d6c3', text: '#1e2b38', muted: '#46564e' },
    primary: { color: '#002776', on: '#ffffff' },
    bar: { bg: '#00703a', text: '#ffffff', stripe: solid('#ffdf00') },
    radius: { control: '6px', panel: '8px', overlay: '10px' },
  },
  {
    id: 'atomic-age',
    name: 'Atomic age',
    line: '1950s retro-futurism: teal, mustard and starbursts',
    dark: false,
    counterpart: 'amiga',
    page: { bg: '#f7efdc', panel: '#fffaf0', border: '#d9c49a', text: '#2b2118', muted: '#5e4a3a' },
    primary: { color: '#a8361a', on: '#fffaf0' },
    bar: { bg: '#0e5e66', text: '#fff7e6', stripe: solid('#e8a33d') },
    radius: { control: '8px', panel: '16px', overlay: '18px' },
    pill: true,
    font: { heading: fonts.futura },
  },
  {
    id: 'wtf',
    name: 'WTF',
    line: 'Comic Sans, clashing neon, wonky cards. Why? Why not.',
    dark: false,
    counterpart: 'high-contrast-dark',
    page: { bg: '#fff0f8', panel: '#ffffff', border: '#000000', text: '#1a1a1a', muted: '#474747' },
    primary: { color: '#6a00f4', on: '#ffffff' },
    bar: {
      bg: '#ffe600',
      text: '#000000',
      border: '#000000',
      stripe: 'linear-gradient(90deg, #39ff14, #ff2bd6, #00e5ff, #39ff14)',
    },
    radius: { control: '10px 3px 12px 4px', panel: '18px 4px 22px 6px', overlay: '22px 6px 18px 4px' },
    font: { heading: fonts.comic },
  },
  {
    id: 'suse',
    name: 'SUSE Linux',
    line: 'Pine and jungle green on fog grey',
    dark: false,
    counterpart: 'terminal',
    page: { bg: '#efefef', panel: '#ffffff', border: '#c3cfcb', text: '#0c322c', muted: '#46574f' },
    primary: { color: '#0a6640', on: '#ffffff' },
    bar: { bg: '#0c322c', text: '#ffffff', stripe: solid('#30ba78') },
    radius: { control: '6px', panel: '8px', overlay: '10px' },
  },
  {
    id: 'win95',
    name: 'Windows 95',
    line: 'Teal desktop, grey bevelled windows, navy title bars',
    dark: false,
    counterpart: 'amiga',
    page: { bg: '#008585', panel: '#c0c0c0', border: '#808080', text: '#000000', muted: '#1f1f1f' },
    primary: { color: '#000080', on: '#ffffff' },
    bar: { bg: '#000080', text: '#ffffff' },
    radius: square,
    field: '#ffffff',
    font: { body: fonts.win95 },
    vars: {
      '--p-overlay-select-shadow': 'none',
      '--p-overlay-popover-shadow': 'none',
      '--p-overlay-modal-shadow': 'none',
      '--p-overlay-navigation-shadow': 'none',
    },
  },
  {
    id: 'winxp',
    name: 'Windows XP',
    line: 'Blue title bars, green start button, beige windows',
    dark: false,
    counterpart: 'blueprint',
    page: { bg: '#b4d2f5', panel: '#ece9d8', border: '#7f9db9', text: '#000000', muted: '#3d3d3d' },
    primary: { color: '#1e6b1e', on: '#ffffff' },
    bar: { bg: '#2459d2', text: '#ffffff' },
    radius: { control: '3px', panel: '8px 8px 3px 3px', overlay: '8px 8px 3px 3px' },
    field: '#ffffff',
    font: { body: fonts.tahoma },
  },
  {
    id: 'ubuntu',
    name: 'Ubuntu',
    line: 'Aubergine and orange',
    dark: false,
    counterpart: 'solaris-cde',
    page: { bg: '#f7f7f7', panel: '#ffffff', border: '#d0d0d0', text: '#2b2b2b', muted: '#575757' },
    primary: { color: '#b33a10', on: '#ffffff' },
    bar: { bg: '#4c0f34', text: '#ffffff', stripe: solid('#e95420') },
    radius: { control: '6px', panel: '10px', overlay: '12px' },
    font: { body: fonts.ubuntu },
  },
  {
    id: 'amiga',
    name: 'Amiga',
    line: 'Workbench blue, white and orange – failures as Guru Meditation',
    dark: true,
    counterpart: 'win95',
    page: { bg: '#0055aa', panel: '#003a75', border: '#ffffff', text: '#ffffff', muted: '#d6e5ff' },
    primary: { color: '#ff8800', on: '#000000' },
    bar: { bg: '#ffffff', text: '#0055aa', border: '#ffffff' },
    radius: square,
    field: '#002f5f',
    font: { body: fonts.mono, mono: fonts.mono },
  },
  {
    id: 'aqua',
    name: 'Aqua',
    line: 'Ice blue and pearl, cobalt pills, a little gloss',
    dark: false,
    counterpart: 'blueprint',
    page: { bg: '#e8f1fb', panel: '#fbfdff', border: '#b9cde4', text: '#0f2742', muted: '#3e5876' },
    primary: { color: '#0047ab', on: '#ffffff' },
    bar: { bg: '#cfe6fb', text: '#0f2742', border: '#9fbfe0' },
    radius: { control: '8px', panel: '14px', overlay: '14px' },
    pill: true,
    font: { body: fonts.aqua },
  },
  {
    id: 'solaris-cde',
    name: 'Solaris CDE',
    line: 'Plum title bars, charcoal work areas, bronze accents',
    dark: true,
    counterpart: 'ubuntu',
    page: { bg: '#2e2e34', panel: '#3c3c44', border: '#6c6c78', text: '#f0ece4', muted: '#cfc8ba' },
    primary: { color: '#d4ad6e', on: '#1a1a1a' },
    bar: { bg: '#5b3a5e', text: '#ffffff', border: '#7a527e' },
    radius: square,
    font: { body: fonts.helvetica },
  },
  {
    id: 'blueprint',
    name: 'Blueprint',
    line: 'Prussian blue, ivory lines, cyan rules',
    dark: true,
    counterpart: 'aqua',
    page: { bg: '#0f2a4a', panel: '#133459', border: '#3f87b8', text: '#f3ecd8', muted: '#c9d6e3' },
    primary: { color: '#5fd3f3', on: '#0f2a4a' },
    bar: { bg: '#0b2240', text: '#f3ecd8', border: '#5fd3f3' },
    radius: square,
    font: { heading: fonts.mono },
  },
  {
    id: 'game-boy-pocket',
    name: 'Game Boy Pocket',
    line: 'Silver shell, pale sage screen, olive buttons',
    dark: false,
    counterpart: 'terminal',
    page: { bg: '#cfd1cb', panel: '#dfe6cf', border: '#7d8763', text: '#22261d', muted: '#454b3b' },
    primary: { color: '#5b6b2e', on: '#ffffff' },
    bar: { bg: '#b8b9bd', text: '#1f1f2e', border: '#8e8f94' },
    radius: { control: '2px', panel: '2px 2px 14px 2px', overlay: '2px 2px 14px 2px' },
    field: '#eef2e4',
    font: { heading: fonts.mono },
  },
  {
    id: 'peach-melba',
    name: 'Peach Melba',
    line: 'Cream and peach, raspberry and plum',
    dark: false,
    counterpart: 'solaris-cde',
    page: { bg: '#fff6ec', panel: '#ffe9da', border: '#e8b597', text: '#4a1f3d', muted: '#6b3a59' },
    primary: { color: '#b0164f', on: '#ffffff' },
    bar: { bg: '#f7b79a', text: '#4a1f3d' },
    radius: { control: '8px', panel: '16px', overlay: '16px' },
    field: '#fffaf5',
  },
]

const byId = new Map(designs.map((d) => [d.id, d]))

/** A design by id; null for Default, an unknown id (a newer server's, a retired one) or none. */
export function designOf(id: string | null | undefined): Design | null {
  return (id && byId.get(id)) || null
}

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
