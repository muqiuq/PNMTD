import { describe, expect, it } from 'vitest'
import {
  hasHeading,
  intervalLabel,
  languageOf,
  pathParam,
  rawUrl,
  stateText,
  suggestName,
  urlKind,
} from './repositories'

// docs/git-repositories-plan.md §5.1, §5.6, §7.2: what the UI decides by itself before the server checks it again.
describe('git repositories in the UI', () => {
  it('tells SSH from HTTPS, and refuses what isn’t allowed, saying why', () => {
    expect(urlKind('git@git.example.com:infra/network-docs.git')).toEqual({ kind: 'ssh', host: 'git.example.com' })
    expect(urlKind('ssh://git@ssh.github.com:443/acme/docs.git')).toEqual({ kind: 'ssh', host: 'ssh.github.com' })
    expect(urlKind('https://gitlab.com/acme/docs.git')).toEqual({ kind: 'https', host: 'gitlab.com' })
    expect(urlKind('https://git.lab.local:8443/acme/docs')).toEqual({ kind: 'https', host: 'git.lab.local' })
    expect(urlKind('')).toEqual({ kind: 'empty' })
    for (const bad of ['http://git.example.com/a.git', 'git://host/a.git', 'file:///srv/a.git', 'ext::sh -c id']) {
      expect(urlKind(bad).kind, bad).toBe('invalid')
    }
    expect(urlKind('http://host/a.git')).toMatchObject({ reason: expect.stringContaining('https://') })
    expect(urlKind('https://me:secret@github.com/acme/docs.git')).toMatchObject({
      kind: 'invalid',
      reason: expect.stringContaining('enter them below'),
    })
    expect(urlKind('https://github.com')).toMatchObject({ kind: 'invalid' })
    expect(urlKind('-oProxyCommand=x:path')).toMatchObject({ kind: 'invalid' })
  })

  it('suggests a name from the URL', () => {
    expect(suggestName('git@github.com:acme/network-docs.git')).toBe('Network docs')
    expect(suggestName('https://gitlab.com/acme/runbooks/')).toBe('Runbooks')
    expect(suggestName('')).toBe('')
  })

  it('names the intervals as people read them', () => {
    expect([5, 60, 180, 1440, 10080].map(intervalLabel)).toEqual(['5 min', '1 h', '3 h', '24 h', '7 days'])
  })

  it('says whether a title came from a heading, outside code fences and front matter', () => {
    expect(hasHeading('# VPN setup\n\ntext')).toBe(true)
    expect(hasHeading('Title\n=====\n')).toBe(true)
    expect(hasHeading('just text')).toBe(false)
    expect(hasHeading('```\n# not a heading\n```')).toBe(false)
    expect(hasHeading('---\ntitle: x\n---\nno heading')).toBe(false)
    expect(hasHeading(null)).toBe(false)
  })

  it('reads the browser’s path from the route, and builds raw URLs with the slashes kept', () => {
    expect(pathParam(['docs', 'runbooks', 'vpn.md'])).toBe('docs/runbooks/vpn.md')
    expect(pathParam('docs/vpn.md')).toBe('docs/vpn.md')
    expect(pathParam(undefined)).toBe('')
    expect(rawUrl('r1', 'abc', 'docs/net map.png')).toBe('/api/v1/repositories/r1/raw/abc/docs/net%20map.png')
  })

  it('says Cloning… while the first fetch runs, and picks languages by name', () => {
    expect(stateText({ state: 'Ready', fetching: true, headCommit: null })).toBe('Cloning…')
    expect(stateText({ state: 'Ok', fetching: true, headCommit: 'abc' })).toBe('Fetching…')
    expect(stateText({ state: 'NotTested', fetching: false, headCommit: null })).toBe('Not tested yet')
    expect(languageOf('backup.sh')).toBe('bash')
    expect(languageOf('Dockerfile')).toBe('dockerfile')
    expect(languageOf('README')).toBe('')
  })
})
