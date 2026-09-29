import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import { buildDlqPublication, dlqKey, DlqRefusal } from './dlq-record';
import { RAW_EVENT_REQUIRED_FIELDS } from './interfaces/raw-event.interface';
import {
  VALIDATE_FAILURE_DETAIL_CODES,
  VALIDATE_FAILURE_REASONS,
} from './interfaces/dlq-event.interface';

// The CONTRACT itself — contracts/pipeline-dlq-record.schema.json — executed, not paraphrased.
const SCHEMA_PATH = join(__dirname, '..', '..', '..', '..', 'contracts', 'pipeline-dlq-record.schema.json');
const schema = JSON.parse(readFileSync(SCHEMA_PATH, 'utf8'));
const validateRecord = new Ajv({ allErrors: true, strict: true, allowUnionTypes: true }).compile(schema);
const conforms = (value: unknown) => {
  const ok = validateRecord(value);
  return { ok, errors: ok ? [] : (validateRecord.errors ?? []).map((e) => `${e.instancePath} ${e.message}`) };
};

const ORG = '0b1c0000-0000-4000-8000-0000000000a1';
const CONNECTOR = '0b1c0000-0000-4000-8000-0000000000c1';
const EVENT = '0b1c0000-0000-4000-8000-0000000000e1';
const IDEMPOTENCY = 'a'.repeat(64);
const HUGE_OFFSET = '9007199254740993'; // Number.MAX_SAFE_INTEGER + 2: not representable as a JS number
const SOURCE = { topic: 'orqentra.raw.events.erp', partition: 3, offset: HUGE_OFFSET };
const FIXED_NOW = () => new Date('2026-09-29T10:00:00.123Z');
let ids = 0;
const mint = () => `0b1c0000-0000-4000-8000-${String(++ids).padStart(12, '0')}`;

const refusal = (overrides: Partial<DlqRefusal> = {}): DlqRefusal => ({
  reason: 'ENVELOPE_HEADER_MISSING',
  detailCode: 'request_id',
  source: SOURCE,
  sourceRequestId: null,
  verifiedOrganizationId: null,
  verifiedEventMetadata: null,
  ...overrides,
});

// ── The contract vectors: one per canonical refusal shape ──────────────────────────────────────────

const VECTORS: Record<string, DlqRefusal> = {
  'verified organization (body refusal after the organization agreed)': refusal({
    reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE', detailCode: 'connector_contract', sourceRequestId: 'req-op-R',
    verifiedOrganizationId: ORG,
    verifiedEventMetadata: { connectorId: CONNECTOR, eventId: EVENT, idempotencyKey: IDEMPOTENCY },
  }),
  'unknown organization (missing organization_id header)': refusal({
    reason: 'ENVELOPE_HEADER_MISSING', detailCode: 'organization_id', sourceRequestId: 'req-op-R',
  }),
  'organization mismatch': refusal({
    reason: 'ENVELOPE_ORGANIZATION_MISMATCH', detailCode: 'organization_id', sourceRequestId: 'req-op-R',
  }),
  'malformed JSON': refusal({ reason: 'MESSAGE_NOT_JSON', detailCode: null }),
  'null value': refusal({ reason: 'MESSAGE_VALUE_MISSING', detailCode: null }),
};

describe('pipeline DLQ contract vectors (contracts/pipeline-dlq-record.schema.json)', () => {
  it.each(Object.entries(VECTORS))('%s — the built record conforms to the schema', (_label, r) => {
    const { value } = buildDlqPublication(r, FIXED_NOW, mint);
    expect(conforms(value)).toEqual({ ok: true, errors: [] });
  });

  const valid = () => ({ ...buildDlqPublication(VECTORS['organization mismatch'], FIXED_NOW, mint).value }) as Record<string, unknown>;
  const verifiedValid = () =>
    ({ ...buildDlqPublication(VECTORS['verified organization (body refusal after the organization agreed)'], FIXED_NOW, mint).value }) as Record<string, unknown>;

  it.each<[string, () => Record<string, unknown>]>([
    ['a raw_event property (even null)', () => ({ ...valid(), raw_event: null })],
    ['a copied raw_event', () => ({ ...valid(), raw_event: { payload: { name: 'x' } } })],
    ['a numeric source_offset', () => ({ ...valid(), source_offset: 1234 })],
    ['a non-decimal source_offset', () => ({ ...valid(), source_offset: '12a' })],
    ['organization_verified=false with an organization', () => ({ ...valid(), organization_id: ORG })],
    ['organization_verified=true with a null organization', () => ({ ...valid(), organization_verified: true })],
    ['unverified but carrying a connector id', () => ({ ...valid(), connector_id: CONNECTOR })],
    ['a missing source_topic', () => { const v = valid(); delete v.source_topic; return v; }],
    ['a missing source_partition', () => { const v = valid(); delete v.source_partition; return v; }],
    ['a missing source_offset', () => { const v = valid(); delete v.source_offset; return v; }],
    ['a free-form failure_details string', () => ({ ...valid(), failure_details: 'connector conn-1 org x' })],
    ['a free-form failure_detail_code', () => ({ ...valid(), failure_detail_code: 'bad value: CANARY' })],
    ['a validate detail code outside the closed set', () => ({ ...valid(), failure_detail_code: 'body.department' })],
    ['a validate reason outside the closed set', () => ({ ...valid(), failure_reason: 'UES_VALIDATION_FAILURE' })],
    ['dlq_schema_version 2', () => ({ ...valid(), dlq_schema_version: 2 })],
    ['dlq_schema_version "1"', () => ({ ...valid(), dlq_schema_version: '1' })],
    ['a non-integer partition', () => ({ ...valid(), source_partition: 1.5 })],
    ['a malformed source_request_id', () => ({ ...valid(), source_request_id: 'bad id, x' })],
    ['a refused_at with an offset', () => ({ ...valid(), refused_at: '2026-09-29T10:00:00.123+00:00' })],
    ['an uppercase verified organization', () => ({ ...verifiedValid(), organization_id: ORG.toUpperCase() })],
  ])('REJECTS %s', (_label, build) => {
    expect(conforms(build()).ok).toBe(false);
  });

  it('pins validate\'s closed vocabularies in the schema to the code (no drift either way)', () => {
    const validateBranch = schema.allOf.find((b: any) => b.if?.properties?.refused_by?.const === 'orqentra-validate');
    expect(validateBranch.then.properties.failure_reason.enum).toEqual([...VALIDATE_FAILURE_REASONS]);
    expect(validateBranch.then.properties.failure_detail_code.enum).toEqual([null, ...VALIDATE_FAILURE_DETAIL_CODES]);
    expect(schema.additionalProperties).toBe(false);
    expect(schema.properties).not.toHaveProperty('raw_event');
    expect(schema.properties).not.toHaveProperty('failure_details');
  });

  it('every required body field has a closed detail code', () => {
    for (const field of RAW_EVENT_REQUIRED_FIELDS) {
      expect(VALIDATE_FAILURE_DETAIL_CODES).toContain(`body.${field}`);
    }
  });
});

describe('buildDlqPublication', () => {
  it('builds the canonical headers: the envelope version, THIS record\'s id, the refusing service, THIS time', () => {
    const { headers, value } = buildDlqPublication(VECTORS['organization mismatch'], FIXED_NOW, mint);
    expect(headers).toEqual({
      schema_version: '1',
      request_id: 'req-op-R',
      service_name: 'orqentra-validate',
      produced_at: '2026-09-29T10:00:00.123Z',
      failure_reason: 'ENVELOPE_ORGANIZATION_MISMATCH',
    });
    expect(value.refused_at).toBe(headers.produced_at);
    expect(value.refused_by).toBe('orqentra-validate');
    expect(value.dlq_schema_version).toBe(1);
  });

  it('a VERIFIED organization is in the header and the body; the verified metadata is carried', () => {
    const { headers, value } = buildDlqPublication(VECTORS['verified organization (body refusal after the organization agreed)'], FIXED_NOW, mint);
    expect(headers.organization_id).toBe(ORG);
    expect(value).toMatchObject({
      organization_id: ORG, organization_verified: true,
      connector_id: CONNECTOR, source_event_id: EVENT, source_idempotency_key: IDEMPOTENCY,
    });
  });

  it.each<[string, unknown]>([
    ['absent', null],
    ['non-canonical', 'org-xyz'],
    ['uppercase', ORG.toUpperCase()],
    ['the magic string "unknown"', 'unknown'],
  ])('an organization that is %s is OMITTED from the headers and null in the body', (_label, org) => {
    const { headers, value, key } = buildDlqPublication(refusal({ verifiedOrganizationId: org as string | null }), FIXED_NOW, mint);
    expect(headers).not.toHaveProperty('organization_id');
    expect(value.organization_id).toBeNull();
    expect(value.organization_verified).toBe(false);
    expect(key).not.toContain('unknown');
  });

  it('non-canonical verified metadata is nulled field by field, never promoted', () => {
    const { value } = buildDlqPublication(refusal({
      verifiedOrganizationId: ORG,
      verifiedEventMetadata: { connectorId: 'conn-1', eventId: 42, idempotencyKey: 'short' },
    }), FIXED_NOW, mint);
    expect(value).toMatchObject({ connector_id: null, source_event_id: null, source_idempotency_key: null });
  });

  it('a canonical source request id is reused as the DLQ request_id and recorded as source_request_id', () => {
    const { headers, value } = buildDlqPublication(refusal({ sourceRequestId: 'My-Trace.ID:42' }), FIXED_NOW, mint);
    expect(headers.request_id).toBe('My-Trace.ID:42');
    expect(value.source_request_id).toBe('My-Trace.ID:42');
  });

  it.each([null, '', 'bad id, with spaces', 'a'.repeat(129)])(
    'a missing or malformed source request id (%p) is never copied; the DLQ record mints its own',
    (id) => {
      const { headers, value } = buildDlqPublication(refusal({ sourceRequestId: id as string | null }), FIXED_NOW, mint);
      expect(value.source_request_id).toBeNull();
      expect(headers.request_id).toMatch(/^0b1c0000-0000-4000-8000-\d{12}$/);
      expect(JSON.stringify({ headers, value })).not.toContain('bad id');
    },
  );

  it(`keeps a source offset above Number.MAX_SAFE_INTEGER (${HUGE_OFFSET}) EXACT, as a string`, () => {
    const { value, key } = buildDlqPublication(refusal(), FIXED_NOW, mint);
    expect(value.source_offset).toBe(HUGE_OFFSET);
    expect(typeof value.source_offset).toBe('string');
    expect(String(Number(HUGE_OFFSET))).not.toBe(HUGE_OFFSET); // proof the value really is beyond a double
    expect(key).toBe(`orqentra.raw.events.erp:3:${HUGE_OFFSET}`);
    expect(JSON.parse(JSON.stringify(value)).source_offset).toBe(HUGE_OFFSET);
  });

  it('the key is exactly the source coordinates: same coordinates → same key, another offset → another key, organization irrelevant', () => {
    const a = buildDlqPublication(refusal({ verifiedOrganizationId: ORG }), FIXED_NOW, mint).key;
    const b = buildDlqPublication(refusal({ verifiedOrganizationId: null, reason: 'MESSAGE_NOT_JSON' }), FIXED_NOW, mint).key;
    const c = buildDlqPublication(refusal({ source: { ...SOURCE, offset: '9007199254740994' } }), FIXED_NOW, mint).key;
    expect(a).toBe(b);
    expect(a).not.toBe(c);
    expect(dlqKey(SOURCE)).toBe(`${SOURCE.topic}:${SOURCE.partition}:${SOURCE.offset}`);
    expect(a).not.toContain(ORG);
  });

  it('carries no source key, and nothing but the sixteen canonical fields', () => {
    const { value } = buildDlqPublication(VECTORS['verified organization (body refusal after the organization agreed)'], FIXED_NOW, mint);
    expect(value.source_key).toBeNull();
    expect(Object.keys(value)).toHaveLength(16);
  });
});
