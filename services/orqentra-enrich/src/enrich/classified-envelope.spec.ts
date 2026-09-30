import type { IHeaders } from 'kafkajs';
import {
  canonicalInboundRequestId,
  MANDATORY_HEADERS,
  MandatoryHeader,
  verifyClassifiedEnvelope,
} from './classified-envelope';

/**
 * The classified-topic envelope verifier (contracts/kafka-message-headers.md). Header values are given in the shapes
 * KafkaJS actually delivers: Buffers (one per header), an array of Buffers for a repeated key, null for a null
 * value — plus plain strings.
 */

const ORG = '0e1c0000-0000-4000-8000-0000000000a1';
const PRODUCED_AT = '2026-09-30T10:00:00.123Z';

const canonicalHeaders = (): Record<MandatoryHeader, string> => ({
  schema_version: '1',
  organization_id: ORG,
  request_id: 'req-enrich-1',
  service_name: 'orqentra-classify',
  produced_at: PRODUCED_AT,
});

/** As KafkaJS delivers them: each value a Buffer. */
const asBuffers = (h: Record<string, unknown>): IHeaders =>
  Object.fromEntries(Object.entries(h).map(([k, v]) => [k, typeof v === 'string' ? Buffer.from(v, 'utf8') : v])) as IHeaders;

const withHeader = (name: MandatoryHeader, value: unknown): IHeaders => asBuffers({ ...canonicalHeaders(), [name]: value });
const without = (name: MandatoryHeader): IHeaders => {
  const h: Record<string, unknown> = canonicalHeaders();
  delete h[name];
  return asBuffers(h);
};

const INVALID_UTF8 = Buffer.from([0xc3, 0x28]);

describe('verifyClassifiedEnvelope — the canonical envelope', () => {
  it('accepts the canonical five headers as Buffers and returns them verbatim', () => {
    expect(verifyClassifiedEnvelope(asBuffers(canonicalHeaders()))).toEqual({
      ok: true,
      envelope: {
        schemaVersion: '1',
        organizationId: ORG,
        requestId: 'req-enrich-1',
        serviceName: 'orqentra-classify',
        producedAt: PRODUCED_AT,
      },
    });
  });

  it('accepts plain string values too', () => {
    expect(verifyClassifiedEnvelope(canonicalHeaders() as IHeaders).ok).toBe(true);
  });

  it('ignores optional headers (event_id, preliminary_severity, classified_route)', () => {
    const h = asBuffers({ ...canonicalHeaders(), event_id: 'x', preliminary_severity: 'info', classified_route: 'bulk' });
    expect(verifyClassifiedEnvelope(h).ok).toBe(true);
  });

  it('undefined headers: the first mandatory header is MISSING', () => {
    expect(verifyClassifiedEnvelope(undefined)).toEqual({ ok: false, reason: 'ENVELOPE_HEADER_MISSING', header: 'schema_version' });
  });
});

describe.each(MANDATORY_HEADERS.map((h) => [h]))('verifyClassifiedEnvelope — every mandatory header: %s', (name) => {
  it('a missing key is ENVELOPE_HEADER_MISSING', () => {
    expect(verifyClassifiedEnvelope(without(name))).toEqual({ ok: false, reason: 'ENVELOPE_HEADER_MISSING', header: name });
  });

  it.each<[string, unknown]>([
    ['null', null],
    ['empty', Buffer.alloc(0)],
    ['empty string', ''],
    ['repeated (an array, as KafkaJS folds a repeated key)', [Buffer.from('a'), Buffer.from('b')]],
    ['a repeated identical value', [Buffer.from(canonicalHeaders()[name]), Buffer.from(canonicalHeaders()[name])]],
    ['invalid UTF-8', INVALID_UTF8],
    ['leading whitespace', ` ${canonicalHeaders()[name]}`],
    ['trailing whitespace', `${canonicalHeaders()[name]} `],
    ['a trailing newline', `${canonicalHeaders()[name]}\n`],
    ['a number', 1],
  ])('%s is ENVELOPE_HEADER_MALFORMED', (_label, value) => {
    expect(verifyClassifiedEnvelope(withHeader(name, value))).toEqual({ ok: false, reason: 'ENVELOPE_HEADER_MALFORMED', header: name });
  });
});

describe('verifyClassifiedEnvelope — schema_version', () => {
  it('"1" is accepted', () => expect(verifyClassifiedEnvelope(withHeader('schema_version', '1')).ok).toBe(true));
  it.each(['1.0', '1.0.0', '2'])('a well-formed other version %p is ENVELOPE_VERSION_UNSUPPORTED', (v) => {
    expect(verifyClassifiedEnvelope(withHeader('schema_version', v))).toEqual({
      ok: false, reason: 'ENVELOPE_VERSION_UNSUPPORTED', header: 'schema_version',
    });
  });
  it.each(['v1', '1.', 'one'])('a malformed version %p is ENVELOPE_HEADER_MALFORMED', (v) => {
    expect(verifyClassifiedEnvelope(withHeader('schema_version', v))).toMatchObject({ reason: 'ENVELOPE_HEADER_MALFORMED' });
  });
});

describe('verifyClassifiedEnvelope — organization_id', () => {
  it('canonical lowercase UUID is accepted', () => expect(verifyClassifiedEnvelope(withHeader('organization_id', ORG)).ok).toBe(true));
  it.each([ORG.toUpperCase(), 'org-abc', ORG.replace(/-/g, ''), `{${ORG}}`, 'unknown'])(
    'non-canonical %p is ENVELOPE_HEADER_MALFORMED (never normalized)',
    (v) => {
      expect(verifyClassifiedEnvelope(withHeader('organization_id', v))).toEqual({
        ok: false, reason: 'ENVELOPE_HEADER_MALFORMED', header: 'organization_id',
      });
    },
  );
  it('a canonical organization different from the body is NOT this module\'s concern (the mismatch is a body-stage refusal)', () => {
    expect(verifyClassifiedEnvelope(withHeader('organization_id', '0e1c0000-0000-4000-8000-0000000000b2')).ok).toBe(true);
  });
});

describe('verifyClassifiedEnvelope — request_id', () => {
  it.each(['req-enrich-1', 'My-Trace.ID:42', '550e8400-e29b-41d4-a716-446655440000', 'a'.repeat(128)])(
    'valid %p passes through verbatim',
    (v) => {
      const verdict = verifyClassifiedEnvelope(withHeader('request_id', v));
      expect(verdict).toMatchObject({ ok: true, envelope: { requestId: v } });
    },
  );
  it.each(['a'.repeat(129), 'a,b', 'a\tb', 'a b', 'réq'])('invalid %p is ENVELOPE_HEADER_MALFORMED (never minted)', (v) => {
    expect(verifyClassifiedEnvelope(withHeader('request_id', v))).toEqual({
      ok: false, reason: 'ENVELOPE_HEADER_MALFORMED', header: 'request_id',
    });
  });
});

describe('verifyClassifiedEnvelope — service_name', () => {
  it('exactly orqentra-classify is accepted', () => expect(verifyClassifiedEnvelope(withHeader('service_name', 'orqentra-classify')).ok).toBe(true));
  it.each(['orqentra-resolve', 'orqentra-validate', 'orqentra-enrich', 'Orqentra-Classify', 'ORQENTRA-CLASSIFY'])(
    'a well-formed other producer %p is ENVELOPE_PRODUCER_UNEXPECTED',
    (v) => {
      expect(verifyClassifiedEnvelope(withHeader('service_name', v))).toEqual({
        ok: false, reason: 'ENVELOPE_PRODUCER_UNEXPECTED', header: 'service_name',
      });
    },
  );
  it.each(['orqentra classify', 'orqentra/classify', 'x'.repeat(65)])('a malformed name %p is ENVELOPE_HEADER_MALFORMED', (v) => {
    expect(verifyClassifiedEnvelope(withHeader('service_name', v))).toMatchObject({ reason: 'ENVELOPE_HEADER_MALFORMED' });
  });
});

describe('verifyClassifiedEnvelope — produced_at', () => {
  it('canonical YYYY-MM-DDTHH:mm:ss.sssZ is accepted', () => expect(verifyClassifiedEnvelope(withHeader('produced_at', PRODUCED_AT)).ok).toBe(true));
  it.each([
    ['missing milliseconds', '2026-09-30T10:00:00Z'],
    ['an offset timezone', '2026-09-30T10:00:00.123+00:00'],
    ['an impossible date', '2026-02-30T10:00:00.000Z'],
    ['an impossible hour', '2026-09-30T24:00:00.000Z'],
    ['a lowercase z', '2026-09-30T10:00:00.123z'],
    ['epoch milliseconds', '1790000000000'],
  ])('%s is ENVELOPE_HEADER_MALFORMED (no skew or age policy either way)', (_label, v) => {
    expect(verifyClassifiedEnvelope(withHeader('produced_at', v))).toEqual({
      ok: false, reason: 'ENVELOPE_HEADER_MALFORMED', header: 'produced_at',
    });
  });
  it('a far-past canonical instant is accepted (no age policy)', () => {
    expect(verifyClassifiedEnvelope(withHeader('produced_at', '2001-01-01T00:00:00.000Z')).ok).toBe(true);
  });
});

describe('verifyClassifiedEnvelope — order and purity', () => {
  it('headers are checked in a fixed order: the first defect wins', () => {
    const h = asBuffers({ ...canonicalHeaders(), schema_version: '2', service_name: 'orqentra-resolve' });
    expect(verifyClassifiedEnvelope(h)).toMatchObject({ reason: 'ENVELOPE_VERSION_UNSUPPORTED', header: 'schema_version' });
  });
  it('never throws for hostile input', () => {
    for (const h of [null, {}, { schema_version: Symbol('x') }, { schema_version: { toString: () => { throw new Error('x'); } } }]) {
      expect(() => verifyClassifiedEnvelope(h as unknown as IHeaders)).not.toThrow();
    }
  });
});

describe('canonicalInboundRequestId', () => {
  it('returns the canonical request id verbatim', () => {
    expect(canonicalInboundRequestId(asBuffers(canonicalHeaders()))).toBe('req-enrich-1');
  });
  it.each<[string, unknown]>([
    ['missing', undefined],
    ['null', null],
    ['repeated', [Buffer.from('a'), Buffer.from('b')]],
    ['invalid UTF-8', INVALID_UTF8],
    ['malformed', 'bad id, x'],
    ['too long', 'a'.repeat(129)],
  ])('%s → null (never minted, never repaired)', (_label, v) => {
    const h = v === undefined ? without('request_id') : withHeader('request_id', v);
    expect(canonicalInboundRequestId(h)).toBeNull();
  });
});
