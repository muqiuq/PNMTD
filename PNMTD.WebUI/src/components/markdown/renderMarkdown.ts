import type { Element, ElementContent, Properties, Root, RootContent, Text } from 'hast'
import type { Nodes as MdNodes, Paragraph, Root as MdRoot } from 'mdast'
import bash from 'highlight.js/lib/languages/bash'
import csharp from 'highlight.js/lib/languages/csharp'
import diff from 'highlight.js/lib/languages/diff'
import dockerfile from 'highlight.js/lib/languages/dockerfile'
import ini from 'highlight.js/lib/languages/ini'
import javascript from 'highlight.js/lib/languages/javascript'
import json from 'highlight.js/lib/languages/json'
import nginx from 'highlight.js/lib/languages/nginx'
import powershell from 'highlight.js/lib/languages/powershell'
import python from 'highlight.js/lib/languages/python'
import routeros from 'highlight.js/lib/languages/routeros'
import sql from 'highlight.js/lib/languages/sql'
import xml from 'highlight.js/lib/languages/xml'
import yaml from 'highlight.js/lib/languages/yaml'
import rehypeHighlight from 'rehype-highlight'
import rehypeSanitize, { defaultSchema, type Options as SanitizeSchema } from 'rehype-sanitize'
import remarkGfm from 'remark-gfm'
import remarkParse from 'remark-parse'
import remarkRehype from 'remark-rehype'
import { unified } from 'unified'

/**
 * Markdown to a sanitised HTML tree, for reading (docs/locations-knowledge-plan.md §5.6). The tree is
 * hast; MarkdownView turns it into Vue nodes, so no HTML string is ever put into the page.
 *
 * 1. remark-parse and remark-gfm: CommonMark with tables, task lists, strikethrough, autolinks and
 *    footnotes (§5.1).
 * 2. Raw HTML becomes text before remark-rehype: it is shown as written, never rendered.
 * 3. rehype-sanitize with GitHub's schema, narrowed to what Markdown itself produces: its elements,
 *    their attributes, and http(s), mailto: and tel: links.
 * 4. rehype-highlight for the languages of §5.1, `mermaid` left as plain text.
 * 5. PNMT's steps, on the sanitised tree:
 *    - links: no scheme left → text; external ones open in a new tab; PNMT's pages become router
 *      links; links to /api/v1/files/… that aren't images become attachment chips;
 *    - images: only /api/v1/files/…, lazily, opening the full size; others become a link marked
 *      "external image, not loaded";
 *    - headings get ids with sanitize's prefix (`user-content-`), and #anchors point there;
 *    - code blocks get a copy button, `mermaid` blocks become diagrams (§5.8), tables scroll.
 *
 * The elements of step 5 that are components are `pnmt-*` elements, which only this code creates:
 * `pnmt-code` (properties: source, language), `pnmt-mermaid` (source, index),
 * `pnmt-attachment` (href, fileId, name) and `pnmt-link` (to, the router path).
 *
 * A repository's Markdown (docs/git-repositories-plan.md §8) comes with a {@link RepositoryContext}: relative and root-relative
 * links are resolved against the file's folder (above the root they are text) and lead to a linked file's page or into the
 * browser; relative images come from the copy at the context's commit, through the linked page's route or the browser's raw
 * route; YAML front matter is folded into a small table. Raw HTML stays text, external images stay links. Without a context
 * nothing of this applies.
 */

/** The router's base (vite.config.ts, PNMTD/Hosting/HostingSetup.cs): links under it stay in the app. */
export const appBase = '/pnmt-admin/'

/** A file of PNMT's store (§5.1): /api/v1/files/{id}/{name}. */
export const fileUrl = /^\/api\/v1\/files\/([0-9A-Za-z-]+)\/[^/?#]+$/

/** The prefix of every id from a page, so that a heading can't clobber the app's ids (§5.6). */
export const clobberPrefix = 'user-content-'

/**
 * Where a repository's Markdown lives (docs/git-repositories-plan.md §8): the repository, the commit it was read at, the file's
 * path, for a linked page its id (its images come through its own route), and the repository's linked files with their pages.
 */
export interface RepositoryContext {
  repositoryId: string
  commit: string
  path: string
  pageId?: string | null
  linkedFiles?: readonly { path: string; number: number }[]
}

/** An image of a repository's copy (§8): the browser's raw route, or a linked page's. Only a context's images get these. */
export const repositoryImageUrl =
  /^\/api\/v1\/(repositories\/[0-9A-Za-z-]+\/raw|kb\/pages\/[0-9A-Za-z-]+\/source)\/[^/]+\/./

/** At most this many diagrams per page draw by themselves; the rest wait for *Show diagram* (§5.8). */
export const maxAutoDiagrams = 50

/** The highlighted languages of §5.1, with the names fences commonly use. */
const languages = {
  bash,
  csharp,
  diff,
  dockerfile,
  ini,
  javascript,
  json,
  nginx,
  powershell,
  python,
  routeros,
  sql,
  xml,
  yaml,
}
const aliases = { bash: ['shell', 'console'], ini: ['toml'], powershell: ['pwsh'], routeros: ['mikrotik'] }

// The elements and attributes mdast-util-to-hast writes for GFM, and nothing else: raw HTML never
// gets here, so GitHub's wider list (div, details, kbd, …) is narrowed to these.
const tagNames = [
  'a',
  'blockquote',
  'br',
  'code',
  'del',
  'em',
  'h1',
  'h2',
  'h3',
  'h4',
  'h5',
  'h6',
  'hr',
  'img',
  'input',
  'li',
  'ol',
  'p',
  'pre',
  'section',
  'strong',
  'sup',
  'table',
  'tbody',
  'td',
  'th',
  'thead',
  'tr',
  'ul',
]
const githubAttributes = defaultSchema.attributes ?? {}
export const sanitizeSchema: SanitizeSchema = {
  ...defaultSchema,
  tagNames,
  attributes: {
    a: githubAttributes.a,
    code: githubAttributes.code,
    h2: githubAttributes.h2,
    img: ['src'],
    input: githubAttributes.input,
    li: githubAttributes.li,
    ol: githubAttributes.ol,
    section: githubAttributes.section,
    ul: githubAttributes.ul,
    '*': ['align', 'alt', 'checked', 'id', 'start', 'title'],
  },
  protocols: {
    href: ['http', 'https', 'mailto', 'tel'],
    src: ['http', 'https'],
  },
  clobberPrefix,
}

/**
 * A bare `<br>` (no attributes), as Milkdown's own pattern reads it: the visual editor writes every empty line the
 * person typed as `<br />`, and GitHub and VS Code render one as a line break.
 */
const bareBreak = /^<br\s*\/?\s*>$/i

/**
 * Raw HTML as text (§5.1): an inline tag stays inline, a block of HTML becomes a paragraph. The one exception is a
 * bare `<br>`, which becomes Markdown's own line break (an empty line where it stands alone), never HTML.
 */
function htmlAsText() {
  return (tree: MdRoot) => {
    const walk = (node: MdNodes) => {
      if (!('children' in node)) {
        return
      }
      const block = node.type === 'root' || node.type === 'blockquote' || node.type === 'listItem'
      node.children = node.children.map((child) => {
        if (child.type !== 'html') {
          walk(child)
          return child
        }
        if (bareBreak.test(child.value.trim())) {
          const lineBreak = { type: 'break' as const, position: child.position }
          return block
            ? ({ type: 'paragraph', children: [lineBreak], position: child.position } as Paragraph)
            : lineBreak
        }
        const text = { type: 'text' as const, value: child.value, position: child.position }
        return block ? ({ type: 'paragraph', children: [text], position: child.position } as Paragraph) : text
      }) as typeof node.children
    }
    walk(tree)
  }
}

const isElement = (node: RootContent | ElementContent | Root): node is Element => node.type === 'element'

function textOf(node: Root | RootContent | ElementContent): string {
  if (node.type === 'text') {
    return node.value
  }
  if ('children' in node) {
    return node.children.map(textOf).join('')
  }
  return ''
}

const text = (value: string): Text => ({ type: 'text', value })

function element(tagName: string, properties: Properties, children: ElementContent[] = []): Element {
  return { type: 'element', tagName, properties, children }
}

/** GitHub's heading slugs: lower case, punctuation dropped, spaces as dashes; repeats get -1, -2, … */
export function slugger() {
  const seen = new Map<string, number>()
  return (value: string) => {
    const base =
      value
        .toLowerCase()
        .trim()
        .replace(/[^\p{L}\p{M}\p{N}\p{Pc}\- ]/gu, '')
        .replace(/ /g, '-') || 'section'
    const count = seen.get(base) ?? 0
    seen.set(base, count + 1)
    return count ? `${base}-${count}` : base
  }
}

/** Another site: http(s), or protocol-relative (//host/…), which sanitize lets through as relative. */
const external = (href: string) => /^(https?:)?\/\//i.test(href)
const externalRel = 'noopener noreferrer nofollow'

/** A git path in a URL: each segment encoded, the slashes kept. */
const encodeGitPath = (path: string) => path.split('/').filter(Boolean).map(encodeURIComponent).join('/')

/**
 * A link or image target of a repository's file, resolved against the file's folder (`from`): relative (`setup.md`,
 * `../img/net.png`) or from the root (`/docs/setup.md`, as on GitHub). Null above the root. Percent-escapes are decoded.
 */
export function resolveRepositoryPath(from: string, target: string): string | null {
  const dir = from.includes('/') ? from.slice(0, from.lastIndexOf('/')) : ''
  const parts = target.startsWith('/') ? [] : dir.split('/').filter(Boolean)
  for (const raw of target.split('/')) {
    let segment: string
    try {
      segment = decodeURIComponent(raw)
    } catch {
      segment = raw
    }
    if (segment === '' || segment === '.') continue
    if (segment === '..') {
      if (!parts.length) return null
      parts.pop()
      continue
    }
    parts.push(segment)
  }
  return parts.join('/')
}

/** Whether a target is the repository's own: no scheme, not another site, not one of PNMT's own paths. */
const repositoryRelative = (target: string) =>
  target !== '' &&
  !target.startsWith('#') &&
  !external(target) &&
  !/^[a-z][a-z0-9+.-]*:/i.test(target) &&
  !target.startsWith(appBase) &&
  target !== appBase.slice(0, -1) &&
  !target.startsWith('/api/')

/** The YAML front matter of a repository's file (§8): its text, and the Markdown after it. */
export function splitFrontMatter(markdown: string): { frontMatter: string | null; body: string } {
  const match = markdown.match(/^---[ \t]*\r?\n([\s\S]*?)\r?\n(?:---|\.\.\.)[ \t]*(?:\r?\n|$)/)
  if (!match) return { frontMatter: null, body: markdown }
  return { frontMatter: match[1], body: markdown.slice(match[0].length) }
}

/**
 * Front matter as rows (§8): `key: value`, a list under a key (`- a`) or inline (`[a, b]`) joined with commas, quotes dropped.
 * Null when no line reads as a key, so the text is shown as it is.
 */
export function frontMatterRows(yaml: string): { key: string; value: string }[] | null {
  const rows: { key: string; value: string }[] = []
  const unquote = (v: string) => v.trim().replace(/^(['"])(.*)\1$/, '$2')
  for (const line of yaml.split(/\r?\n/)) {
    if (!line.trim() || /^\s*#/.test(line)) continue
    const pair = line.match(/^([A-Za-z0-9_][\w .-]*?)\s*:(?:\s+(.*))?$/)
    if (pair) {
      let value = (pair[2] ?? '').trim()
      const inline = value.match(/^\[(.*)\]$/)
      if (inline) value = inline[1].split(',').map(unquote).filter(Boolean).join(', ')
      rows.push({ key: pair[1], value: unquote(value) })
      continue
    }
    const last = rows[rows.length - 1]
    if (!last) return null
    const item = line.match(/^\s+-\s+(.*)$/)
    last.value = item
      ? [last.value, unquote(item[1])].filter(Boolean).join(', ')
      : `${last.value} ${line.trim()}`.trim()
  }
  return rows.length ? rows : null
}

/** The context of the text being rendered: set around one synchronous run of the processor, never kept. */
let repository: RepositoryContext | null = null

/** Where a repository's link leads (§8): its page if linked, the same file's anchor, the browser otherwise; null above the root. */
function repositoryLink(context: RepositoryContext, href: string): { to: string } | { anchor: string } | null {
  const [beforeHash, ...hashParts] = href.split('#')
  const hash = hashParts.join('#')
  const target = beforeHash.split('?')[0]
  if (target === '') return hash ? { anchor: hash } : null
  const path = resolveRepositoryPath(context.path, target)
  if (path === null) return null
  if (path === context.path && hash) return { anchor: hash }
  const linked = context.linkedFiles?.find((f) => f.path === path)
  if (linked) return { to: `/kb/${linked.number}${hash ? `#${clobberPrefix}${hash}` : ''}` }
  const base = `/admin/repositories/${context.repositoryId}`
  if (path === '') return { to: `${base}/tree` }
  return { to: `${base}/${target.endsWith('/') ? 'tree' : 'blob'}/${encodeGitPath(path)}` }
}

/** A repository's image at the context's commit (§8), or null above the root. */
function repositoryImage(context: RepositoryContext, src: string): string | null {
  const path = resolveRepositoryPath(context.path, src.split('#')[0].split('?')[0])
  if (!path) return null
  const commit = encodeURIComponent(context.commit)
  return context.pageId
    ? `/api/v1/kb/pages/${context.pageId}/source/${commit}/${encodeGitPath(path)}`
    : `/api/v1/repositories/${context.repositoryId}/raw/${commit}/${encodeGitPath(path)}`
}

/** PNMT's steps (5. above), on the sanitised and highlighted tree. */
function pnmtSteps() {
  return (tree: Root) => {
    const slug = slugger()
    let diagrams = 0

    const rewrite = (node: Element, parents: Element[]): ElementContent[] => {
      const props = node.properties
      switch (node.tagName) {
        case 'a': {
          const href = typeof props.href === 'string' ? props.href : null
          if (href === null) {
            // A scheme sanitize doesn't allow (javascript:, data:, …): the text, not a link.
            return node.children
          }
          if (href.startsWith('#') && !href.startsWith(`#${clobberPrefix}`)) {
            props.href = `#${clobberPrefix}${href.slice(1)}`
          } else if (repository && repositoryRelative(href)) {
            const target = repositoryLink(repository, href)
            if (target === null) {
              // Above the repository's root: nothing to open.
              return node.children
            }
            if ('anchor' in target) {
              props.href = `#${clobberPrefix}${target.anchor}`
              return [node]
            }
            return [element('pnmt-link', { to: target.to }, node.children)]
          } else if (fileUrl.test(href) && !node.children.some((c) => isElement(c) && c.tagName === 'img')) {
            const [, fileId] = href.match(fileUrl)!
            return [element('pnmt-attachment', { href, fileId, name: textOf(node) })]
          } else if (href === appBase.slice(0, -1) || href.startsWith(appBase)) {
            return [element('pnmt-link', { to: `/${href.slice(appBase.length)}` }, node.children)]
          } else if (external(href)) {
            props.target = '_blank'
            props.rel = externalRel
          }
          return [node]
        }
        case 'img': {
          const src = typeof props.src === 'string' ? props.src : ''
          const alt = typeof props.alt === 'string' ? props.alt : ''
          if (repository && repositoryRelative(src)) {
            const url = repositoryImage(repository, src)
            if (url === null) {
              return [element('span', { className: ['md-external-image'] }, [text(alt || 'image')])]
            }
            props.src = url
            props.loading = 'lazy'
            props.decoding = 'async'
            if (parents.some((p) => p.tagName === 'a')) {
              return [node]
            }
            return [element('a', { href: url, target: '_blank', rel: 'noopener', className: ['md-image'] }, [node])]
          }
          if (fileUrl.test(src)) {
            props.loading = 'lazy'
            props.decoding = 'async'
            if (parents.some((p) => p.tagName === 'a')) {
              return [node]
            }
            return [element('a', { href: src, target: '_blank', rel: 'noopener', className: ['md-image'] }, [node])]
          }
          const label = alt ? `external image, not loaded: ${alt}` : 'external image, not loaded'
          if (external(src) && !parents.some((p) => p.tagName === 'a')) {
            return [
              element('a', { href: src, target: '_blank', rel: externalRel, className: ['md-external-image'] }, [
                text(label),
              ]),
            ]
          }
          return [element('span', { className: ['md-external-image'] }, [text(src ? label : alt || 'image')])]
        }
        case 'pre': {
          const code = node.children.find((c): c is Element => isElement(c) && c.tagName === 'code')
          const classes = (code?.properties.className as string[] | undefined) ?? []
          const language = classes.find((c) => c.startsWith('language-'))?.slice('language-'.length) ?? ''
          const source = code ? textOf(code) : textOf(node)
          if (language.toLowerCase() === 'mermaid') {
            return [element('pnmt-mermaid', { source, index: diagrams++ })]
          }
          return [element('pnmt-code', { source, language }, [node])]
        }
        case 'table':
          return [element('div', { className: ['md-table'] }, [node])]
        case 'input':
          props.disabled = true
          return [node]
        case 'h1':
        case 'h2':
        case 'h3':
        case 'h4':
        case 'h5':
        case 'h6':
          if (!props.id) {
            props.id = clobberPrefix + slug(textOf(node))
          }
          return [node]
        default:
          return [node]
      }
    }

    const walk = (parent: Root | Element, parents: Element[]) => {
      const next: ElementContent[] = []
      for (const child of parent.children as ElementContent[]) {
        if (!isElement(child)) {
          next.push(child)
          continue
        }
        const inner = [...parents, child]
        walk(child, inner)
        next.push(...rewrite(child, parents))
      }
      parent.children = next as typeof parent.children
    }
    walk(tree, [])
  }
}

const processor = unified()
  .use(remarkParse)
  .use(remarkGfm)
  .use(htmlAsText)
  // Footnote ids without a prefix: sanitize adds it, and the #anchors are pointed there (5. above).
  .use(remarkRehype, { clobberPrefix: '' })
  .use(rehypeSanitize, sanitizeSchema)
  .use(rehypeHighlight, { languages, aliases, plainText: ['mermaid'], detect: false })
  .use(pnmtSteps)
  .freeze()

/**
 * The sanitised tree of a Markdown text (§5.6). With a repository's context (docs/git-repositories-plan.md §8), its relative
 * links and images resolve into the repository, and its front matter is folded into a table.
 */
export function renderMarkdown(markdown: string, context: RepositoryContext | null = null): Root {
  const { frontMatter, body } = context ? splitFrontMatter(markdown) : { frontMatter: null, body: markdown }
  repository = context
  let tree: Root
  try {
    tree = processor.runSync(processor.parse(body)) as Root
  } finally {
    repository = null
  }
  if (frontMatter !== null) {
    const rows = frontMatterRows(frontMatter)
    const table = rows
      ? element('div', { className: ['md-table'] }, [
          element('table', {}, [
            element(
              'tbody',
              {},
              rows.map((r) =>
                element('tr', {}, [element('th', {}, [text(r.key)]), element('td', {}, [text(r.value)])]),
              ),
            ),
          ]),
        ])
      : element('pre', {}, [element('code', {}, [text(frontMatter)])])
    tree.children.unshift(
      element('details', { className: ['md-front-matter'] }, [element('summary', {}, [text('Front matter')]), table]),
    )
  }
  return tree
}

/** Whether a Markdown text has a diagram, so a view can say so before Mermaid loads (§5.8). */
export function hasDiagram(markdown: string): boolean {
  return /^ {0,3}(`{3,}|~{3,})\s*mermaid\b/im.test(markdown)
}
