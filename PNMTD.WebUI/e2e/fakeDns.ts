import { createSocket } from 'node:dgram'

/**
 * A resolver of the test's own for the DNS zone specs (docs/fix-run1-plan.md §10): UDP on port 53 of the app container's
 * loopback, which the Playwright container shares (tools/e2e.sh runs it in that network), so the key value DNS_SERVERS can
 * name 127.0.0.1 and PNMT's checks and *Look up* ask it. It answers A, AAAA, NS, CNAME, MX and TXT from a table the test
 * changes as it goes; any other question gets an empty answer.
 */
export type FakeRecord = { type: 'A' | 'AAAA' | 'NS' | 'CNAME' | 'MX' | 'TXT'; value: string; priority?: number }

const TYPES: Record<FakeRecord['type'], number> = { A: 1, NS: 2, CNAME: 5, MX: 15, TXT: 16, AAAA: 28 }

function encodeName(name: string): Buffer {
  const labels = name
    .replace(/\.$/, '')
    .split('.')
    .filter((l) => l.length > 0)
  return Buffer.concat([
    ...labels.map((l) => Buffer.concat([Buffer.from([l.length]), Buffer.from(l, 'ascii')])),
    Buffer.from([0]),
  ])
}

function u16(n: number): Buffer {
  const b = Buffer.alloc(2)
  b.writeUInt16BE(n)
  return b
}

function ipv6(address: string): Buffer {
  const [head, tail] = address.includes('::') ? address.split('::') : [address, undefined]
  const left = head ? head.split(':') : []
  const right = tail ? tail.split(':') : []
  const groups = [...left, ...Array(8 - left.length - right.length).fill('0'), ...right]
  return Buffer.concat(groups.map((g) => u16(parseInt(g || '0', 16))))
}

function data(r: FakeRecord): Buffer {
  switch (r.type) {
    case 'A':
      return Buffer.from(r.value.split('.').map(Number))
    case 'AAAA':
      return ipv6(r.value)
    case 'NS':
    case 'CNAME':
      return encodeName(r.value)
    case 'MX':
      return Buffer.concat([u16(r.priority ?? 0), encodeName(r.value)])
    case 'TXT': {
      const text = Buffer.from(r.value, 'utf8')
      return Buffer.concat([Buffer.from([text.length]), text])
    }
  }
}

/** The answer to one query: its id and question, the records of the asked name and type, the rest left out. */
function answer(query: Buffer, records: Map<string, FakeRecord[]>): Buffer {
  let offset = 12
  const labels: string[] = []
  while (query[offset]! !== 0) {
    const length = query[offset]!
    labels.push(query.subarray(offset + 1, offset + 1 + length).toString('ascii'))
    offset += length + 1
  }
  const qtype = query.readUInt16BE(offset + 1)
  const question = query.subarray(12, offset + 5)
  const name = labels.join('.').toLowerCase()
  const found = (records.get(name) ?? []).filter((r) => TYPES[r.type] === qtype)
  const header = Buffer.alloc(12)
  header.writeUInt16BE(query.readUInt16BE(0), 0)
  // A response, authoritative, recursion desired as asked and available, no error.
  header.writeUInt16BE(0x8400 | (query.readUInt16BE(2) & 0x0100) | 0x0080, 2)
  header.writeUInt16BE(1, 4)
  header.writeUInt16BE(found.length, 6)
  const rrs = found.map((r) => {
    const rdata = data(r)
    const rr = Buffer.alloc(12)
    rr.writeUInt16BE(0xc00c, 0) // the question's name
    rr.writeUInt16BE(TYPES[r.type], 2)
    rr.writeUInt16BE(1, 4) // IN
    rr.writeUInt32BE(300, 6)
    rr.writeUInt16BE(rdata.length, 10)
    return Buffer.concat([rr, rdata])
  })
  return Buffer.concat([header, question, ...rrs])
}

export interface FakeDns {
  /** Sets what a name answers, replacing its records. */
  set(name: string, records: FakeRecord[]): void
  close(): Promise<void>
}

export async function startFakeDns(port = 53): Promise<FakeDns> {
  const records = new Map<string, FakeRecord[]>()
  const socket = createSocket('udp4')
  socket.on('message', (query, from) => {
    try {
      socket.send(answer(query, records), from.port, from.address)
    } catch {
      // A query this resolver doesn't read: no answer, as a lost packet.
    }
  })
  await new Promise<void>((resolve, reject) => {
    socket.once('error', (e) =>
      reject(
        new Error(
          `The fake resolver can't listen on 127.0.0.1:${port} (tools/e2e.sh runs Playwright as root in the app's network): ${e.message}`,
        ),
      ),
    )
    socket.bind(port, '127.0.0.1', () => resolve())
  })
  return {
    set: (name, list) => records.set(name.replace(/\.$/, '').toLowerCase(), list),
    close: () => new Promise<void>((resolve) => socket.close(() => resolve())),
  }
}
