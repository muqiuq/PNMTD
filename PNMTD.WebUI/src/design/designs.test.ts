import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { Theme } from '@primeuix/styled'
import { describe, expect, it } from 'vitest'
import { contrast } from './colour'
import { designCss, designs, designVariables } from './designs'
import { PnmtPreset, darkClass } from './preset'

/** docs/user-designs-plan.md §7.2: what the designs must hold, checked once for all of them. */

/** Every variable PrimeUIX writes for PNMT's preset, its components' included, and every one base.css and decor.css name. */
function knownVariables(): Set<string> {
  Theme.setTheme({ preset: PnmtPreset, options: { darkModeSelector: `.${darkClass}`, cssLayer: false } })
  const common = Theme.getCommon('common', {}) as Record<string, { css?: string }>
  const css = [common.primitive?.css, common.semantic?.css, common.global?.css]
  const components = Object.keys((PnmtPreset as { components?: Record<string, unknown> }).components ?? {})
  for (const name of components) css.push((Theme.getComponent(name, {}) as { css?: string } | undefined)?.css)
  for (const file of ['src/design/base.css', 'src/design/decor.css', 'src/layouts/AppLayout.vue']) {
    css.push(readFileSync(join(process.cwd(), file), 'utf8'))
  }
  return new Set(css.join('\n').match(/--[a-z][a-z0-9-]*/g))
}

describe('designs', () => {
  it('have unique ids, each with a counterpart of the other scheme; a dark one and its light one name each other', () => {
    const ids = designs.map((d) => d.id)
    expect(new Set(ids).size).toBe(ids.length)
    expect(ids).toHaveLength(20)
    for (const d of designs) {
      expect(d.id).toMatch(/^[a-z0-9]+(-[a-z0-9]+)*$/)
      const other = designs.find((x) => x.id === d.counterpart)
      expect(other, `${d.id}'s counterpart`).toBeDefined()
      expect(other!.dark, `${d.id}'s counterpart's scheme`).toBe(!d.dark)
      if (d.dark) expect(other!.counterpart, `${d.id} ↔ ${other!.id}`).toBe(d.id)
    }
  })

  it('give colours as #rrggbb (Monaco reads no other) and readable text', () => {
    for (const d of designs) {
      const colours = [
        ...Object.values(d.page),
        d.primary.color,
        d.primary.on,
        d.bar.bg,
        d.bar.text,
        ...[d.bar.border, d.field, d.focus, ...Object.values(d.status ?? {})].filter((c) => c !== undefined),
      ]
      for (const c of colours) expect(c, `${d.id}: ${c}`).toMatch(/^#[0-9a-f]{6}$/)
      const least = d.id.startsWith('high-contrast') ? 7 : 4.5
      const pairs: [string, string, string, number][] = [
        ['text on the page', d.page.text, d.page.bg, least],
        ['text on a panel', d.page.text, d.page.panel, least],
        ['muted text on a panel', d.page.muted, d.page.panel, 4.5],
        ['the bar', d.bar.text, d.bar.bg, 4.5],
        ['a filled button', d.primary.on, d.primary.color, 4.5],
        ['a link on a panel', d.primary.color, d.page.panel, 4.5],
      ]
      for (const [what, fg, bg, ratio] of pairs) {
        expect(contrast(fg, bg), `${d.id}: ${what} (${fg} on ${bg})`).toBeGreaterThanOrEqual(ratio)
      }
    }
  })

  it('set only variables PrimeVue, base.css or decor.css know', () => {
    const known = knownVariables()
    expect(known.has('--p-button-border-radius')).toBe(true)
    for (const d of designs) {
      for (const [name] of designVariables(d)) expect(known.has(name), `${d.id}: ${name}`).toBe(true)
    }
  })

  it('are one rule each on <html>, above PrimeVue and base.css', () => {
    const css = designCss(designs.find((d) => d.id === 'suse')!)
    expect(css.startsWith("html:root[data-pnmt-design='suse'] {")).toBe(true)
    expect(css.match(/\{/g)).toHaveLength(1)
  })
})
