import { call, client, type Schemas } from './client'

/**
 * Git repositories' calls (docs/git-repositories-plan.md §13): Admin → Git repositories, the browser, and the knowledge base's
 * linked pages. Every call answers 404 repositories_disabled while the git service isn't configured, but unlinking a page.
 */

type S = Schemas
type Id = string

export type RepositoryList = S['RepositoryList']
export type RepositoryListItem = S['RepositoryListItem']
export type RepositoryDetail = S['RepositoryDetail']
export type RepositoryStorage = S['RepositoryStorage']
export type RepositoryAccess = S['RepositoryAccess']
export type RepositoryState = S['RepositoryState']
export type RepositoryCreateRequest = S['RepositoryCreateRequest']
export type RepositoryUpdateRequest = S['RepositoryUpdateRequest']
export type RepositoryTestResult = S['RepositoryTestResult']
export type RepositoryHostKey = S['RepositoryHostKey']
export type RepositoryBranch = S['RepositoryBranch']
export type RepositoryFetchItem = S['RepositoryFetchItem']
export type RepositoryFetchTrigger = S['RepositoryFetchTrigger']
export type RepositoryLinkedPage = S['RepositoryLinkedPage']
export type RepositoryTree = S['RepositoryTree']
export type RepositoryEntry = S['RepositoryEntry']
export type RepositoryFile = S['RepositoryFile']
export type RepositoryFileKind = S['RepositoryFileKind']
export type RepositoryCommit = S['RepositoryCommit']
export type RepositoryLinkedFile = S['RepositoryLinkedFile']
export type KbPageSource = S['KbPageSource']
export type KbSourceState = S['KbSourceState']
export type KbFromRepositoryRequest = S['KbFromRepositoryRequest']

export const repositoriesApi = {
  /** The list, the storage, and the interval choices; it answers while the git service doesn't (serviceAvailable false). */
  list: () => call(client.GET('/api/v1/repositories')),
  get: (id: Id) => call(client.GET('/api/v1/repositories/{id}', { params: { path: { id } } })),
  /** 400 for the URL, 422 host_not_allowed, 409 duplicate_name or too_many_repositories, 503 git_service_unavailable. */
  create: (body: RepositoryCreateRequest) => call(client.POST('/api/v1/repositories', { body })),
  update: (id: Id, body: RepositoryUpdateRequest) =>
    call(client.PUT('/api/v1/repositories/{id}', { params: { path: { id } }, body })),
  /** Unlinks its pages first; they keep their title and text. */
  remove: (id: Id) => call(client.DELETE('/api/v1/repositories/{id}', { params: { path: { id } } })),
  test: (id: Id) => call(client.POST('/api/v1/repositories/{id}/test', { params: { path: { id } } })),
  trustHostKey: (id: Id, key: string) =>
    call(client.POST('/api/v1/repositories/{id}/host-key', { params: { path: { id } }, body: { key } })),
  /** SSH: no fields, a new key pair. Basic auth: a new user name and password. */
  replaceCredentials: (id: Id, username: string | null = null, password: string | null = null) =>
    call(
      client.PUT('/api/v1/repositories/{id}/credentials', { params: { path: { id } }, body: { username, password } }),
    ),
  /** 202, joining a fetch that runs; 409 not_tested before a test passed. */
  fetch: (id: Id) => call(client.POST('/api/v1/repositories/{id}/fetch', { params: { path: { id } } })),
  fetches: (id: Id) => call(client.GET('/api/v1/repositories/{id}/fetches', { params: { path: { id } } })),
  pages: (id: Id) => call(client.GET('/api/v1/repositories/{id}/pages', { params: { path: { id } } })),
  /** A folder at the newest fetched commit; 409 not_fetched before the first fetch. */
  tree: (id: Id, path: string) =>
    call(client.GET('/api/v1/repositories/{id}/tree', { params: { path: { id }, query: { path } } })),
  file: (id: Id, path: string) =>
    call(client.GET('/api/v1/repositories/{id}/file', { params: { path: { id }, query: { path } } })),

  /** A page from a Markdown file; its title is the file's. 409 already_linked. */
  createPage: (body: KbFromRepositoryRequest) => call(client.POST('/api/v1/kb/pages/from-repository', { body })),
  /** An existing page linked to a file: its title and content become the file's. 409 already_linked, edit_conflict. */
  linkPage: (pageId: Id, repositoryId: Id, path: string, revision: number) =>
    call(
      client.PUT('/api/v1/kb/pages/{id}/source', {
        params: { path: { id: pageId } },
        body: { repositoryId, path, revision },
      }),
    ),
  /** The page keeps its title and text and becomes editable here. */
  unlinkPage: (pageId: Id) => call(client.DELETE('/api/v1/kb/pages/{id}/source', { params: { path: { id: pageId } } })),
}

/** Query keys: everything of the repositories under one prefix. */
export const repositoryKeys = {
  all: ['repositories'] as const,
  list: ['repositories', 'list'] as const,
  detail: (id: Id) => ['repositories', 'detail', id] as const,
  fetches: (id: Id) => ['repositories', 'fetches', id] as const,
  pages: (id: Id) => ['repositories', 'pages', id] as const,
  tree: (id: Id, path: string) => ['repositories', 'tree', id, path] as const,
  file: (id: Id, path: string) => ['repositories', 'file', id, path] as const,
}

/** A git path in a URL: each segment encoded, the slashes kept. */
export function encodePath(path: string): string {
  return path
    .split('/')
    .filter((s) => s !== '')
    .map(encodeURIComponent)
    .join('/')
}

/** A file's bytes at a commit (§15.5): inline only an image, anything else an attachment. */
export const rawUrl = (repositoryId: Id, commit: string, path: string) =>
  `/api/v1/repositories/${repositoryId}/raw/${encodeURIComponent(commit)}/${encodePath(path)}`

/** A linked page's image at a commit (§8): for Knowledge base: View, only images of its own repository. */
export const pageSourceUrl = (pageId: Id, commit: string, path: string) =>
  `/api/v1/kb/pages/${pageId}/source/${encodeURIComponent(commit)}/${encodePath(path)}`

/** The browser's routes for a path: a folder (tree) or a file (blob). */
export function treeRoute(repositoryId: Id, path: string) {
  const segments = path.split('/').filter((s) => s !== '')
  return { name: 'repository-tree', params: { id: repositoryId, path: segments } }
}

export function blobRoute(repositoryId: Id, path: string) {
  return { name: 'repository-blob', params: { id: repositoryId, path: path.split('/').filter((s) => s !== '') } }
}

/** The route's path parameter (a repeatable param: an array of segments, or a string) as a git path. */
export function pathParam(value: unknown): string {
  if (Array.isArray(value)) return value.filter((s) => typeof s === 'string' && s !== '').join('/')
  return typeof value === 'string' ? value.replace(/^\/+|\/+$/g, '') : ''
}

export const accessLabel: Record<RepositoryAccess, string> = {
  SshKey: 'SSH key',
  HttpsPublic: 'HTTPS, public',
  HttpsBasic: 'HTTPS, user name and password',
}

export const accessIcon: Record<RepositoryAccess, string> = {
  SshKey: 'pi pi-key',
  HttpsPublic: 'pi pi-globe',
  HttpsBasic: 'pi pi-lock',
}

export const sourceStateLabel: Record<KbSourceState, string> = {
  Ok: 'Follows the file',
  Missing: 'File gone',
  Refused: 'File refused',
}

export const fetchTriggerLabel: Record<RepositoryFetchTrigger, string> = {
  Interval: 'Interval',
  Manual: 'Fetch now',
  Changed: 'Branch or first fetch',
}

/** "abc1234": a commit as people read it. */
export const shortCommit = (sha: string | null | undefined) => (sha ? sha.slice(0, 7) : '')

/** A repository's state for people (§5.9): *Cloning…* while the first fetch runs. */
export function stateText(r: Pick<RepositoryListItem, 'state' | 'fetching' | 'headCommit'>): string {
  if (r.fetching) return r.headCommit ? 'Fetching…' : 'Cloning…'
  switch (r.state) {
    case 'NotTested':
      return 'Not tested yet'
    case 'Ready':
      return 'Ready, not fetched yet'
    case 'Ok':
      return 'Up to date'
    case 'Failing':
      return 'Failing'
  }
}

export function stateSeverity(
  r: Pick<RepositoryListItem, 'state' | 'fetching'>,
): 'success' | 'warn' | 'danger' | 'info' | 'secondary' {
  if (r.fetching) return 'info'
  switch (r.state) {
    case 'Ok':
      return 'success'
    case 'Failing':
      return 'danger'
    case 'NotTested':
      return 'warn'
    default:
      return 'secondary'
  }
}

/** "5 min", "1 h", "24 h", "7 days" (§5.6). */
export function intervalLabel(minutes: number): string {
  if (minutes < 60) return `${minutes} min`
  if (minutes % 1440 === 0 && minutes > 1440) return `${minutes / 1440} days`
  if (minutes % 60 === 0) return `${minutes / 60} h`
  return `${minutes} min`
}

/** What a URL is (§5.1): SSH (ssh://… or user@host:path), HTTPS, or not allowed, with why. */
export type UrlKind = { kind: 'ssh' | 'https'; host: string } | { kind: 'invalid'; reason: string } | { kind: 'empty' }

export function urlKind(raw: string): UrlKind {
  const url = raw.trim()
  if (!url) return { kind: 'empty' }
  if (/^(http|git|file):\/\//i.test(url) || /^ext::/i.test(url)) {
    return {
      kind: 'invalid',
      reason: /^http:/i.test(url)
        ? 'Plain http:// isn’t allowed: use https://, or SSH.'
        : 'Only ssh://…, user@host:path and https://… are allowed.',
    }
  }
  const https = url.match(/^https:\/\/([^/]+)(\/.*)?$/i)
  if (https) {
    const authority = https[1]
    if (authority.includes('@'))
      return { kind: 'invalid', reason: 'No user name or password in the URL: enter them below.' }
    if (!https[2] || https[2] === '/') return { kind: 'invalid', reason: 'The URL needs the repository’s path.' }
    return { kind: 'https', host: authority.replace(/:\d+$/, '').toLowerCase() }
  }
  const ssh = url.match(/^ssh:\/\/(?:[^@/]+@)?([^/:]+)(?::\d+)?\/.+$/i)
  if (ssh) {
    if (ssh[1].startsWith('-')) return { kind: 'invalid', reason: 'A host can’t start with a dash.' }
    return { kind: 'ssh', host: ssh[1].toLowerCase() }
  }
  const scp = url.match(/^(?:[^@/:\s]+@)?([^/:\s]+):(?!\/\/).+$/)
  if (scp && !/^[a-z][a-z0-9+.-]*:\/\//i.test(url)) {
    if (scp[1].startsWith('-')) return { kind: 'invalid', reason: 'A host can’t start with a dash.' }
    return { kind: 'ssh', host: scp[1].toLowerCase() }
  }
  return { kind: 'invalid', reason: 'Only ssh://…, user@host:path and https://… are allowed.' }
}

/** A name from the URL's last segment: `…/network-docs.git` → *Network docs*. */
export function suggestName(raw: string): string {
  const last = raw.trim().replace(/\/+$/, '').split(/[/:]/).pop() ?? ''
  const base = last
    .replace(/\.git$/i, '')
    .replace(/[-_.]+/g, ' ')
    .trim()
  return base ? base[0].toUpperCase() + base.slice(1) : ''
}

/** Where the common hosts take a deploy key (§5.1), by the URL's host. */
export function deployKeyHint(host: string): string {
  if (host === 'github.com' || host === 'ssh.github.com')
    return 'GitHub: the repository’s Settings → Deploy keys → Add deploy key.'
  if (host === 'gitlab.com') return 'GitLab: the project’s Settings → Repository → Deploy keys.'
  if (host === 'bitbucket.org') return 'Bitbucket: Repository settings → Access keys.'
  return 'GitHub: Settings → Deploy keys · GitLab: Settings → Repository → Deploy keys · Gitea: Settings → Deploy keys · Bitbucket: Repository settings → Access keys.'
}

/** Markdown by its name, as the server decides (.md, .markdown). */
export const isMarkdownName = (name: string) => /\.(md|markdown)$/i.test(name)

/** Whether a Markdown text has a heading (ATX or underlined) outside code fences, so the title came from it (§7.2). */
export function hasHeading(markdown: string | null | undefined): boolean {
  if (!markdown) return false
  let fenced = false
  let previous = ''
  for (const line of markdown.replace(/^---\r?\n[\s\S]*?\r?\n(---|\.\.\.)\r?\n/, '').split(/\r?\n/)) {
    if (/^ {0,3}(`{3,}|~{3,})/.test(line)) {
      fenced = !fenced
      previous = ''
      continue
    }
    if (fenced) continue
    if (/^ {0,3}#{1,6}(\s+\S|\s*$)/.test(line) && /\S/.test(line.replace(/^ {0,3}#+/, ''))) return true
    if (/^ {0,3}(=+|-+)\s*$/.test(line) && previous.trim() && !/^\s*[-*+]\s/.test(previous)) return true
    previous = line
  }
  return false
}

/** The language a file's name suggests, for highlighting (the renderer's languages, §6). */
export function languageOf(name: string): string {
  const lower = name.toLowerCase()
  if (lower === 'dockerfile' || lower.endsWith('.dockerfile')) return 'dockerfile'
  const ext = lower.includes('.') ? lower.slice(lower.lastIndexOf('.') + 1) : ''
  const byExt: Record<string, string> = {
    sh: 'bash',
    bash: 'bash',
    zsh: 'bash',
    cs: 'csharp',
    diff: 'diff',
    patch: 'diff',
    ini: 'ini',
    cfg: 'ini',
    conf: 'ini',
    toml: 'ini',
    js: 'javascript',
    mjs: 'javascript',
    ts: 'javascript',
    json: 'json',
    ps1: 'powershell',
    psm1: 'powershell',
    py: 'python',
    rsc: 'routeros',
    sql: 'sql',
    xml: 'xml',
    html: 'xml',
    svg: 'xml',
    yml: 'yaml',
    yaml: 'yaml',
  }
  return byExt[ext] ?? ''
}

/** The warning before *Skip certificate verification* (§5.3); with basic auth it names the password too. */
export function skipTlsWarning(access: RepositoryAccess): string {
  return access === 'HttpsBasic'
    ? 'Anyone between PNMT and the server can read and change what PNMT fetches, and read the password. Only for a server of your own whose certificate PNMT can’t check.'
    : 'Anyone between PNMT and the server can read and change what PNMT fetches. Only for a server of your own whose certificate PNMT can’t check.'
}

/** The warning before *Replace key* (§5.2). */
export const replaceKeyWarning =
  'A new key pair is made at once and the old one deleted: fetching fails until the new key is added on the host. Remove the old key there too.'
