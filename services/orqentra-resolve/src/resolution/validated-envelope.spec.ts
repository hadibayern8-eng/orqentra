import type { IHeaders } from 'kafkajs';
import {
  canonicalInboundRequestId,
  MANDATORY_HEADERS,
  MandatoryHeader,
  verifyValidatedEnvelope,
} from './validated-envelope';

// Every fixture is a real Buffer — exactly what KafkaJS hands a consumer — never a convenient plain string.
const ORG = '0b1c0000-0000-4000-8000-0000000000a1';
const PRODUCED_AT = '2026-09-29T10:00:00.123Z';
const VALID: Record<MandatoryHeader, string> = {
  schema_version: '1',
  organization_id: ORG,
  request_id: 'req_3f1d2c4e-1111-4222-8333-944455556666',
  service_name: 'orqentra-validate',
  produced_at: PRODUCED_AT,
};

const buf = (s: string) => Buffer.from(s, 'utf8');
const INVALID_UTF8 = Buffer.from([0x31, 0xff, 0xfe]);

function headers(overrides: Partial<Record<MandatoryHeader, unknown>> = {}, omit: MandatoryHeader[] = []): IHeaders {
  const h: Record<string, unknown> = {};
  for (const name of MANDATORY_HEADERS) {
    if (omit.includes(name)) continue;
    h[name] = name in overrides ? overrides[name] : buf(VALID[name]);
  }
  h.event_id = buf('evt-1'); // an optional header is ignored
  return h as IHeaders;
}

const refusal = (h: IHeaders | undefined) => {
  const v = verifyValidatedEnvelope(h);
  if (v.ok) throw new Error('expected a refusal');
  return { reason: v.reason, header: v.header };
};

describe('verifyValidatedEnvelope', () => {
  it('accepts the five canonical headers and returns them VERBATIM', () => {
    const v = verifyValidatedEnvelope(headers());
    expect(v).toEqual({
      ok: true,
      envelope: {
        schemaVersion: '1',
        organizationId: ORG,
        requestId: VALID.request_id,
        serviceName: 'orqentra-validate',
        producedAt: PRODUCED_AT,
      },
    });
  });

  it('accepts string values too (the in-process seam), with identical rules', () => {
    const h = Object.fromEntries(MANDATORY_HEADERS.map((n) => [n, VALID[n]])) as IHeaders;
    expect(verifyValidatedEnvelope(h).ok).toBe(true);
  });

  it('refuses absent headers entirely', () => {
    expect(refusal(undefined)).toEqual({ reason: 'ENVELOPE_HEADER_MISSING', header: 'schema_version' });
    expect(refusal({})).toEqual({ reason: 'ENVELOPE_HEADER_MISSING', header: 'schema_version' });
  });

  describe.each(MANDATORY_HEADERS)('%s — every structurally broken shape is refused', (name) => {
    it('missing → ENVELOPE_HEADER_MISSING', () => {
      expect(refusal(headers({}, [name]))).toEqual({ reason: 'ENVELOPE_HEADER_MISSING', header: name });
    });
    it('explicitly undefined → ENVELOPE_HEADER_MISSING', () => {
      expect(refusal(headers({ [name]: undefined }))).toEqual({ reason: 'ENVELOPE_HEADER_MISSING', header: name });
    });
    it.each<[string, unknown]>([
      ['an empty Buffer', Buffer.alloc(0)],
      ['a null value', null],
      ['a repeated key (array)', [buf(VALID[name]), buf(VALID[name])]],
      ['invalid UTF-8', INVALID_UTF8],
      ['leading whitespace', buf(` ${VALID[name]}`)],
      ['trailing whitespace', buf(`${VALID[name]} `)],
      ['an arbitrary object', { toString: () => VALID[name] }],
      ['a number', 1],
    ])('%s → ENVELOPE_HEADER_MALFORMED', (_label, value) => {
      expect(refusal(headers({ [name]: value }))).toEqual({ reason: 'ENVELOPE_HEADER_MALFORMED', header: name });
    });
  });

  describe('schema_version', () => {
    it('accepts exactly "1"', () => expect(verifyValidatedEnvelope(headers({ schema_version: buf('1') })).ok).toBe(true));
    it.each(['1.0', '1.0.0', '2'])('a well-formed but unsupported "%s" → ENVELOPE_VERSION_UNSUPPORTED', (v) => {
      expect(refusal(headers({ schema_version: buf(v) }))).toEqual({
        reason: 'ENVELOPE_VERSION_UNSUPPORTED', header: 'schema_version',
      });
    });
    it.each(['v1', '1.', 'one'])('a non-version token "%s" → ENVELOPE_HEADER_MALFORMED', (v) => {
      expect(refusal(headers({ schema_version: buf(v) })).reason).toBe('ENVELOPE_HEADER_MALFORMED');
    });
  });

  describe('organization_id', () => {
    it('accepts canonical lowercase UUID text', () => {
      expect(verifyValidatedEnvelope(headers({ organization_id: buf(ORG) })).ok).toBe(true);
    });
    it.each([
      ['uppercase', ORG.toUpperCase()],
      ['braced', `{${ORG}}`],
      ['no hyphens', ORG.replace(/-/g, '')],
      ['not a UUID', 'org-test-001'],
    ])('%s → ENVELOPE_HEADER_MALFORMED (never normalized)', (_label, v) => {
      expect(refusal(headers({ organization_id: buf(v) }))).toEqual({
        reason: 'ENVELOPE_HEADER_MALFORMED', header: 'organization_id',
      });
    });
  });

  describe('request_id', () => {
    it.each([
      ['an opaque id', 'my-trace-id-123'],
      ['a mixed-case id', 'My-Trace.ID:42'],
      ['exactly 128 characters', 'a'.repeat(128)],
    ])('%s is returned verbatim', (_label, id) => {
      const v = verifyValidatedEnvelope(headers({ request_id: buf(id) }));
      expect(v.ok && v.envelope.requestId).toBe(id);
    });
    it.each([
      ['129 characters', 'a'.repeat(129)],
      ['a comma', 'A,B'],
      ['comma-joined duplicates', 'A, B'],
      ['a tab', 'a\tb'],
      ['non-ASCII', 'café'],
    ])('%s → ENVELOPE_HEADER_MALFORMED, never replaced', (_label, id) => {
      expect(refusal(headers({ request_id: buf(id) }))).toEqual({ reason: 'ENVELOPE_HEADER_MALFORMED', header: 'request_id' });
    });
  });

  describe('service_name', () => {
    it('accepts exactly orqentra-validate', () => {
      expect(verifyValidatedEnvelope(headers({ service_name: buf('orqentra-validate') })).ok).toBe(true);
    });
    it.each(['orqentra-ingest', 'orqentra-resolve', 'Orqentra-Validate', 'ORQENTRA-VALIDATE', 'orqentra-validate-2'])(
      'another producer "%s" → ENVELOPE_PRODUCER_UNEXPECTED',
      (v) => {
        expect(refusal(headers({ service_name: buf(v) }))).toEqual({
          reason: 'ENVELOPE_PRODUCER_UNEXPECTED', header: 'service_name',
        });
      },
    );
  });

  describe('produced_at', () => {
    it('accepts the producer form YYYY-MM-DDTHH:mm:ss.sssZ', () => {
      expect(verifyValidatedEnvelope(headers({ produced_at: buf(PRODUCED_AT) })).ok).toBe(true);
    });
    it.each([
      ['no Z', '2026-09-29T10:00:00.123'],
      ['an offset', '2026-09-29T10:00:00.123+00:00'],
      ['no milliseconds', '2026-09-29T10:00:00Z'],
      ['an impossible date', '2026-02-30T10:00:00.000Z'],
      ['an impossible hour', '2026-09-29T24:00:00.000Z'],
      ['not a date', 'yesterday'],
    ])('%s → ENVELOPE_HEADER_MALFORMED', (_label, v) => {
      expect(refusal(headers({ produced_at: buf(v) }))).toEqual({ reason: 'ENVELOPE_HEADER_MALFORMED', header: 'produced_at' });
    });
  });

  it('reads ONLY the five mandatory keys — no body, no payload, no other header', () => {
    const allowed = new Set<string>(MANDATORY_HEADERS);
    const touched: string[] = [];
    const trap = new Proxy(headers() as Record<string, unknown>, {
      get(target, key) {
        if (typeof key === 'string') touched.push(key);
        if (typeof key === 'string' && !allowed.has(key)) throw new Error(`read a non-envelope key: ${key}`);
        return target[key as string];
      },
      getOwnPropertyDescriptor(target, key) {
        if (typeof key === 'string' && !allowed.has(key)) throw new Error(`probed a non-envelope key: ${key}`);
        return Reflect.getOwnPropertyDescriptor(target, key);
      },
    });
    expect(verifyValidatedEnvelope(trap as IHeaders).ok).toBe(true);
    expect(new Set(touched)).toEqual(allowed);
  });

  it('never throws for hostile input', () => {
    const hostile = new Proxy({}, { getOwnPropertyDescriptor: () => ({ value: Symbol('x'), configurable: true, enumerable: true }) });
    expect(() => verifyValidatedEnvelope(hostile as IHeaders)).not.toThrow();
  });
});

describe('canonicalInboundRequestId', () => {
  it('returns a canonical inbound id even when ANOTHER header is broken', () => {
    expect(canonicalInboundRequestId(headers({ schema_version: buf('2') }))).toBe(VALID.request_id);
  });
  it.each<[string, unknown]>([
    ['missing', undefined],
    ['null', null],
    ['repeated', [buf('a'), buf('b')]],
    ['empty', Buffer.alloc(0)],
    ['invalid', buf('a b')],
  ])('%s → null (the caller mints for its OWN DLQ record only)', (_label, value) => {
    expect(canonicalInboundRequestId(headers({ request_id: value }))).toBeNull();
  });
});
