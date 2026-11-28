import { describe, expect, it } from 'vitest'
import type { S } from '@/api/resources'
import {
  answerStale,
  defaultZoneFile,
  draftErrors,
  draftOf,
  draftValue,
  extraAnswers,
  isMismatch,
  listOf,
  loadAllRecordsOpen,
  ownerName,
  recordValue,
  saveAllRecordsOpen,
} from './dnsState'

const record = (r: Partial<S['DnsRecord']>): S['DnsRecord'] => ({
  id: 'r1',
  name: 'www.example.org',
  recordType: 'A',
  ttl: 3600,
  referenceValue: '203.0.113.11',
  actualValue: '203.0.113.11',
  isMatch: true,
  ignore: false,
  failuresInARow: 0,
  updated: null,
  priority: null,
  actualPriority: null,
  ...r,
})

describe('DNS records edited where they show (docs/fix-run1-plan.md §10)', () => {
  it('shows MX with its priority first, as the zone file has it', () => {
    expect(recordValue('MX', 'mail.example.org.', 10)).toBe('10 mail.example.org.')
    expect(recordValue('A', '203.0.113.10', null)).toBe('203.0.113.10')
  })

  it('takes only records that neither match nor are ignored as mismatches (§10.1)', () => {
    expect(isMismatch(record({ isMatch: false }))).toBe(true)
    expect(isMismatch(record({ isMatch: false, ignore: true }))).toBe(false)
    expect(isMismatch(record({}))).toBe(false)
  })

  it('edits MX, SRV, CAA and TXT in their fields, and sends the value the API takes (§10.3)', () => {
    const mx = draftOf('MX', 'mail.example.org.', 10, 3600)
    expect([mx.priority, mx.target, mx.ttl]).toEqual([10, 'mail.example.org.', 3600])
    expect(draftValue('MX', { ...mx, priority: 20 })).toBe('20 mail.example.org.')

    const srv = draftOf('SRV', '10 5 5060 sip.example.org.', null, 300)
    expect([srv.priority, srv.weight, srv.port, srv.target]).toEqual([10, 5, 5060, 'sip.example.org.'])
    expect(draftValue('SRV', { ...srv, port: 5061 })).toBe('10 5 5061 sip.example.org.')

    const caa = draftOf('CAA', '0 issue "letsencrypt.org"', null, 3600)
    expect([caa.flags, caa.tag, caa.value]).toEqual([0, 'issue', 'letsencrypt.org'])
    expect(draftValue('CAA', { ...caa, value: 'pki.goog' })).toBe('0 issue pki.goog')

    const txt = draftOf('TXT', 'v=spf1 "quoted" mx -all', null, 3600)
    expect(draftValue('TXT', txt)).toBe('v=spf1 "quoted" mx -all')
  })

  it('names what the fields lack before asking the server', () => {
    expect(draftErrors('A', draftOf('A', '', null, 3600))).toEqual({ value: 'The value is required.' })
    expect(draftErrors('A', draftOf('A', '203.0.113.1', null, null))).toHaveProperty('ttl')
    expect(draftErrors('MX', draftOf('MX', 'mail', null, 3600))).toHaveProperty('value')
    expect(draftErrors('SRV', { ...draftOf('SRV', '10 5 70000 sip', null, 60) })).toHaveProperty('value')
    expect(draftErrors('TXT', draftOf('TXT', 'two\nlines', null, 60))).toHaveProperty('value')
    expect(draftErrors('TXT', draftOf('TXT', '', null, 60))).toEqual({})
    expect(draftErrors('CAA', draftOf('CAA', '0 issue "letsencrypt.org"', null, 60))).toEqual({})
  })

  it('reads a name as the server does: @, relative, or full; only in the zone (§10.5)', () => {
    expect(ownerName('@', 'example.org')).toBe('example.org')
    expect(ownerName('www', 'example.org')).toBe('www.example.org')
    expect(ownerName('_sip._tcp', 'example.org')).toBe('_sip._tcp.example.org')
    expect(ownerName('WWW.example.org', 'example.org')).toBe('www.example.org')
    expect(ownerName('www.example.org.', 'example.org')).toBe('www.example.org')
    expect(ownerName('www.example.com.', 'example.org')).toBeNull()
    expect(ownerName(' ', 'example.org')).toBeNull()
  })

  it('accepts only from a check no older than the interval (§10.4)', () => {
    const zone = { answersChecked: '2026-11-28T10:00:00Z', interval: 600 }
    expect(answerStale(zone, Date.parse('2026-11-28T10:10:00Z'))).toBe(false)
    expect(answerStale(zone, Date.parse('2026-11-28T10:10:01Z'))).toBe(true)
    expect(answerStale({ answersChecked: null, interval: 600 }, 0)).toBe(true)
  })

  it('lists the answers the zone file lacks, with their set’s TTL (§10.5)', () => {
    const zone = {
      defaultTtl: 3600,
      records: [record({ ttl: 300 })],
      answers: [
        {
          name: 'www.example.org',
          recordType: 'A' as const,
          failed: false,
          answers: [
            { value: '203.0.113.11', priority: null, inZoneFile: true, extra: false },
            { value: '203.0.113.14', priority: null, inZoneFile: false, extra: true },
          ],
        },
        {
          name: 'example.org',
          recordType: 'MX' as const,
          failed: false,
          answers: [{ value: 'mx.example.net.', priority: 5, inZoneFile: false, extra: true }],
        },
      ],
    }
    expect(extraAnswers(zone)).toEqual([
      { name: 'www.example.org', recordType: 'A', value: '203.0.113.14', priority: null, ttl: 300 },
      { name: 'example.org', recordType: 'MX', value: 'mx.example.net.', priority: 5, ttl: 3600 },
    ])
  })

  it('remembers whether All records is open, per browser (§10.1)', () => {
    const store = new Map<string, string>()
    const storage = {
      getItem: (k: string) => store.get(k) ?? null,
      setItem: (k: string, v: string) => void store.set(k, v),
    }
    expect(loadAllRecordsOpen(storage)).toBe(false)
    saveAllRecordsOpen(true, storage)
    expect(loadAllRecordsOpen(storage)).toBe(true)
    saveAllRecordsOpen(false, storage)
    expect(loadAllRecordsOpen(storage)).toBe(false)
    const broken = {
      getItem: () => {
        throw new Error('off')
      },
      setItem: () => {
        throw new Error('full')
      },
    }
    expect(loadAllRecordsOpen(broken)).toBe(false)
    expect(() => saveAllRecordsOpen(true, broken)).not.toThrow()
  })

  it('names the values to confirm', () => {
    expect(listOf(['a'])).toBe('a')
    expect(listOf(['a', 'b'])).toBe('a and b')
    expect(listOf(['a', 'b', 'c'])).toBe('a, b and c')
  })

  it('starts a new zone with the SOA record the server needs (§10.6)', () => {
    const text = defaultZoneFile(new Date(2026, 10, 28))
    expect(text).toMatch(/^@ +IN SOA +ns1\.example\.org\. hostmaster\.example\.org\. \($/m)
    expect(text).toContain('2026112800 ; serial')
    expect(text.endsWith('\n')).toBe(true)
  })
})
