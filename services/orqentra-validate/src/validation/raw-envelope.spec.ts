import type { IHeaders } from 'kafkajs';
import {
  canonicalInboundRequestId,
  FENCE_GENERATION_MAX,
  isCanonicalFenceGeneration,
  MANDATORY_HEADERS,
  MandatoryHeader,
  verifyRawEnvelope,
} from './raw-envelope';

// KafkaJS's own wire codec for a v2 record, and its decoder: the bytes a broker stores and a consumer decodes.
// eslint-disable-next-line @typescript-eslint/no-var-requires
const encodeRecord = require('kafkajs/src/protocol/recordBatch/record/v0');
// eslint-disable-next-line @typescript-eslint/no-var-requires
const decodeRecord = require('kafkajs/src/protocol/recordBatch/record/v0/decoder');
// eslint-disable-next-line @typescript-eslint/no-var-requires
const KafkaDecoder = require('kafkajs/src/protocol/decoder');

// Every fixture is a real Buffer — exactly what KafkaJS hands a consumer — never a convenient plain string.
const ORG = '0b1c0000-0000-4000-8000-0000000000a1';
const PRODUCED_AT = '2026-09-29T10:00:00.123Z';
const VALID: Record<MandatoryHeader, string> = {
  schema_version: '1',
  organization_id: ORG,
  request_id: 'req_3f1d2c4e-1111-4222-8333-944455556666',
  service_name: 'orqentra-ingest',
  produced_at: PRODUCED_AT,
  // Above Number.MAX_SAFE_INTEGER on purpose: Number('9007199254740993') === 9007199254740992.
  event_type_fence_generation: '9007199254740993',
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
  const v = verifyRawEnvelope(h);
  if (v.ok) throw new Error('expected a refusal');
  return { reason: v.reason, header: v.header };
};

describe('verifyRawEnvelope', () => {
  it('accepts the six canonical headers and returns them VERBATIM', () => {
    const v = verifyRawEnvelope(headers());
    expect(v).toEqual({
      ok: true,
      envelope: {
        schemaVersion: '1',
        organizationId: ORG,
        requestId: VALID.request_id,
        serviceName: 'orqentra-ingest',
        producedAt: PRODUCED_AT,
        fenceGeneration: '9007199254740993',
      },
    });
  });

  it('accepts string values too (the in-process seam), with identical rules', () => {
    const h = Object.fromEntries(MANDATORY_HEADERS.map((n) => [n, VALID[n]])) as IHeaders;
    expect(verifyRawEnvelope(h).ok).toBe(true);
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
    it('accepts exactly "1"', () => expect(verifyRawEnvelope(headers({ schema_version: buf('1') })).ok).toBe(true));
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
      expect(verifyRawEnvelope(headers({ organization_id: buf(ORG) })).ok).toBe(true);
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
      const v = verifyRawEnvelope(headers({ request_id: buf(id) }));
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
    it('accepts exactly orqentra-ingest', () => {
      expect(verifyRawEnvelope(headers({ service_name: buf('orqentra-ingest') })).ok).toBe(true);
    });
    it.each(['orqentra-validate', 'Orqentra-Ingest', 'ORQENTRA-INGEST', 'orqentra-ingest-2'])(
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
      expect(verifyRawEnvelope(headers({ produced_at: buf(PRODUCED_AT) })).ok).toBe(true);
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

  describe('event_type_fence_generation (H1c-F5) — a canonical positive BIGINT decimal, exact', () => {
    const fence = (v: string) => verifyRawEnvelope(headers({ event_type_fence_generation: buf(v) }));

    it.each([
      ['1', '1'],
      ['2^53 - 1', '9007199254740991'],
      ['2^53 + 1 (a Number would round it to 9007199254740992)', '9007199254740993'],
      ['BIGINT max', '9223372036854775807'],
    ])('accepts %s and carries it as the exact decimal string', (_label, v) => {
      const verdict = fence(v);
      expect(verdict.ok && verdict.envelope.fenceGeneration).toBe(v);
      expect(verdict.ok && typeof verdict.envelope.fenceGeneration).toBe('string');
    });

    it('9007199254740993 survives exactly — the value a Number-based parser would corrupt', () => {
      const verdict = fence('9007199254740993');
      expect(Number('9007199254740993')).toBe(9007199254740992); // the hazard this parser avoids
      expect(verdict.ok && verdict.envelope.fenceGeneration).toBe('9007199254740993');
      expect(verdict.ok && verdict.envelope.fenceGeneration).not.toBe(String(Number('9007199254740993')));
    });

    it.each([
      ['empty', ''],
      ['zero', '0'],
      ['negative', '-1'],
      ['a plus sign', '+1'],
      ['a leading zero', '01'],
      ['leading whitespace', ' 1'],
      ['trailing whitespace', '1 '],
      ['an inner space', '1 2'],
      ['a trailing newline', '1\n'],
      ['a decimal point', '1.0'],
      ['an exponent', '1e3'],
      ['hex', '0x10'],
      ['a separator', '1_000'],
      ['comma-joined duplicates', '1,2'],
      ['Arabic-Indic digits', '١٢'],
      ['full-width digits', '１２'],
      ['BIGINT max + 1', '9223372036854775808'],
      ['twenty digits', '10000000000000000000'],
      ['far above BIGINT', '99999999999999999999999'],
      ['Infinity', 'Infinity'],
      ['NaN', 'NaN'],
    ])('%s → ENVELOPE_HEADER_MALFORMED, header named, value never echoed', (_label, v) => {
      const verdict = fence(v);
      expect(verdict).toEqual({ ok: false, reason: 'ENVELOPE_HEADER_MALFORMED', header: 'event_type_fence_generation' });
    });

    it('missing → ENVELOPE_HEADER_MISSING (an unfenced pre-F4 record is refused, never "generation 1")', () => {
      expect(refusal(headers({}, ['event_type_fence_generation']))).toEqual({
        reason: 'ENVELOPE_HEADER_MISSING', header: 'event_type_fence_generation',
      });
    });

    it('is checked after the five E3 headers: an earlier defect of the same stage is reported first', () => {
      expect(refusal(headers({}, ['produced_at', 'event_type_fence_generation']))).toEqual({
        reason: 'ENVELOPE_HEADER_MISSING', header: 'produced_at',
      });
      expect(refusal(headers({ produced_at: buf('x'), event_type_fence_generation: buf('0') }))).toEqual({
        reason: 'ENVELOPE_HEADER_MALFORMED', header: 'produced_at',
      });
    });

    it('a REPEATED fence in a genuinely Kafka-encoded record is decoded as an array by KafkaJS and refused', () => {
      const valid = Object.fromEntries(MANDATORY_HEADERS.map((n) => [n, buf(VALID[n])]));
      const encode = (h: Record<string, Buffer | Buffer[]>) => {
        const bytes: Buffer = encodeRecord({ key: buf('k'), value: buf('{}'), headers: h }).buffer;
        const decoder = new KafkaDecoder(bytes);
        decoder.readVarInt(); // the record length prefix, read by the batch decoder in production
        return decodeRecord(decoder, { firstOffset: '0', firstTimestamp: '0', magicByte: 2 }).headers as IHeaders;
      };

      // Same value twice, and two different values: neither is collapsed to one, neither is chosen.
      for (const values of [[buf('7'), buf('7')], [buf('7'), buf('8')]]) {
        const decoded = encode({ ...valid, event_type_fence_generation: values });
        expect(Array.isArray(decoded.event_type_fence_generation)).toBe(true);
        expect(decoded.event_type_fence_generation).toHaveLength(2);
        expect(verifyRawEnvelope(decoded)).toEqual({
          ok: false, reason: 'ENVELOPE_HEADER_MALFORMED', header: 'event_type_fence_generation',
        });
      }

      // Control: the SAME codec with one fence decodes a single Buffer and verifies.
      const single = encode({ ...valid });
      expect(Buffer.isBuffer(single.event_type_fence_generation)).toBe(true);
      expect(verifyRawEnvelope(single).ok).toBe(true);
    });
  });

  describe('isCanonicalFenceGeneration', () => {
    it('the upper bound is exactly PostgreSQL BIGINT max, held as a BigInt', () => {
      expect(FENCE_GENERATION_MAX).toBe(9223372036854775807n);
      expect(isCanonicalFenceGeneration('9223372036854775807')).toBe(true);
      expect(isCanonicalFenceGeneration('9223372036854775808')).toBe(false);
    });
    it.each<unknown>([1, 1n, null, undefined, {}, ['1']])('a non-string %p is never canonical', (v) => {
      expect(isCanonicalFenceGeneration(v)).toBe(false);
    });
    it('the parser source never converts the fence through Number/parseInt/parseFloat/unary plus', () => {
      // eslint-disable-next-line @typescript-eslint/no-var-requires
      const source: string = require('fs').readFileSync(require('path').join(__dirname, 'raw-envelope.ts'), 'utf8');
      const fn = source.slice(source.indexOf('export function isCanonicalFenceGeneration'), source.indexOf('/** A well-formed version token'));
      expect(fn).toContain('BigInt(value)');
      expect(fn).not.toMatch(/Number\(|parseInt|parseFloat|\+value|Number\.isSafeInteger/);
    });
  });

  it('reads ONLY the six mandatory keys — no body, no payload, no other header', () => {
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
    expect(verifyRawEnvelope(trap as IHeaders).ok).toBe(true);
    expect(new Set(touched)).toEqual(allowed);
  });

  it('never throws for hostile input', () => {
    const hostile = new Proxy({}, { getOwnPropertyDescriptor: () => ({ value: Symbol('x'), configurable: true, enumerable: true }) });
    expect(() => verifyRawEnvelope(hostile as IHeaders)).not.toThrow();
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
