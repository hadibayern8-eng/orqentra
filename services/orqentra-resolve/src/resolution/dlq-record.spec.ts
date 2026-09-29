import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import { buildDlqPublication, dlqKey, DlqRefusal } from './dlq-record';
import { VALIDATED_EVENT_REQUIRED_FIELDS } from './interfaces/validated-event.interface';
import {
  RESOLVE_FAILURE_DETAIL_CODES,
  RESOLVE_FAILURE_REASONS,
} from './interfaces/dlq-event.interface';

// The CONTRACT itself — contracts/pipeline-dlq-record.schema.json — executed through resolve's OWN ajv.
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
const SOURCE = { topic: 'orqentra.pipeline.validated', partition: 3, offset: HUGE_OFFSET };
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

// ── The contract vectors: one per canonical resolve refusal shape ─────────────────────────────────

const VECTORS: Record<string, DlqRefusal> = {
  'verified organization (body refusal after the organization agreed)': refusal({
    reason: 'SCHEMA_VALIDATION_FAILED', detailCode: 'body.arrival_lag_sec', sourceRequestId: 'req-op-R',
    verifiedOrganizationId: ORG,
  }),
  'unknown organization (missing organization_id header)': refusal({
    reason: 'ENVELOPE_HEADER_MISSING', detailCode: 'organization_id', sourceRequestId: 'req-op-R',
  }),
  'organization mismatch': refusal({
    reason: 'ENVELOPE_ORGANIZATION_MISMATCH', detailCode: 'organization_id', sourceRequestId: 'req-op-R',
  }),
  'malformed JSON': refusal({ reason: 'MESSAGE_NOT_JSON', detailCode: null }),
  'null value': refusal({ reason: 'MESSAGE_VALUE_MISSING', detailCode: null }),
  'unexpected producer': refusal({ reason: 'ENVELOPE_PRODUCER_UNEXPECTED', detailCode: 'service_name' }),
};

describe('resolve pipeline DLQ contract vectors (contracts/pipeline-dlq-record.schema.json)', () => {
  it.each(Object.entries(VECTORS))('%s — the built record conforms to the schema', (_label, r) => {
    const { value } = buildDlqPublication(r, FIXED_NOW, mint);
    expect(conforms(value)).toEqual({ ok: true, errors: [] });
  });

  const valid = () => ({ ...buildDlqPublication(VECTORS['organization mismatch'], FIXED_NOW, mint).value }) as Record<string, unknown>;
  const verifiedValid = () =>
    ({ ...buildDlqPublication(VECTORS['verified organization (body refusal after the organization agreed)'], FIXED_NOW, mint).value }) as Record<string, unknown>;

  it.each<[string, () => Record<string, unknown>]>([
    ['a raw_event property (even null)', () => ({ ...valid(), raw_event: null })],
    ['a copied payload', () => ({ ...valid(), payload: { name: 'x' } })],
    ['a copied source_raw', () => ({ ...valid(), source_raw: 'Customer: Acme' })],
    ['a numeric source_offset', () => ({ ...valid(), source_offset: 1234 })],
    ['organization_verified=false with an organization', () => ({ ...valid(), organization_id: ORG })],
    ['organization_verified=true with a null organization', () => ({ ...valid(), organization_verified: true })],
    ['unverified but carrying a connector id', () => ({ ...valid(), connector_id: CONNECTOR })],
    ['a missing source_topic', () => { const v = valid(); delete v.source_topic; return v; }],
    ['a missing source_offset', () => { const v = valid(); delete v.source_offset; return v; }],
    ['a free-form failure_details string', () => ({ ...valid(), failure_details: 'entity ent_1 for org x' })],
    ['a resolve detail code outside its closed set (validate\'s connector_contract)', () => ({ ...valid(), failure_detail_code: 'connector_contract' })],
    ['a resolve detail code outside its closed set (body.payload)', () => ({ ...valid(), failure_detail_code: 'body.payload' })],
    ['a validate-only reason under refused_by orqentra-resolve', () => ({ ...valid(), failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE' })],
    ['a domain reason resolve does not have', () => ({ ...valid(), failure_reason: 'ENTITY_RESOLUTION_FAILED' })],
    ['dlq_schema_version 2', () => ({ ...valid(), dlq_schema_version: 2 })],
    ['a malformed source_request_id', () => ({ ...valid(), source_request_id: 'bad id, x' })],
    ['an uppercase verified organization', () => ({ ...verifiedValid(), organization_id: ORG.toUpperCase() })],
  ])('REJECTS %s', (_label, build) => {
    expect(conforms(build()).ok).toBe(false);
  });

  it('pins resolve\'s closed vocabularies in the schema to the code (no drift either way)', () => {
    const branch = schema.allOf.find((b: any) => b.if?.properties?.refused_by?.const === 'orqentra-resolve');
    expect(branch.then.properties.failure_reason.enum).toEqual([...RESOLVE_FAILURE_REASONS]);
    expect(branch.then.properties.failure_detail_code.enum).toEqual([null, ...RESOLVE_FAILURE_DETAIL_CODES]);
    expect(schema.additionalProperties).toBe(false);
    expect(schema.properties).not.toHaveProperty('raw_event');
    expect(schema.properties.dlq_schema_version.const).toBe(1);
  });

  it('the additive resolve branch leaves validate\'s branch in force (a validate record still conforms, a resolve reason under validate does not)', () => {
    const asValidate = { ...valid(), refused_by: 'orqentra-validate' };
    expect(conforms(asValidate).ok).toBe(true);
    expect(conforms({ ...asValidate, failure_detail_code: 'body.is_late_arrival' }).ok).toBe(false);
  });

  it('every required body field has a closed detail code', () => {
    for (const field of VALIDATED_EVENT_REQUIRED_FIELDS) {
      expect(RESOLVE_FAILURE_DETAIL_CODES).toContain(`body.${field}`);
    }
  });
});

describe('buildDlqPublication (resolve)', () => {
  it('builds the canonical headers: the envelope version, THIS record\'s id, orqentra-resolve, THIS time', () => {
    const { headers, value } = buildDlqPublication(VECTORS['organization mismatch'], FIXED_NOW, mint);
    expect(headers).toEqual({
      schema_version: '1',
      request_id: 'req-op-R',
      service_name: 'orqentra-resolve',
      produced_at: '2026-09-29T10:00:00.123Z',
      failure_reason: 'ENVELOPE_ORGANIZATION_MISMATCH',
    });
    expect(value.refused_at).toBe(headers.produced_at);
    expect(value.refused_by).toBe('orqentra-resolve');
  });

  it('a VERIFIED organization is in the header and the body', () => {
    const { headers, value } = buildDlqPublication(VECTORS['verified organization (body refusal after the organization agreed)'], FIXED_NOW, mint);
    expect(headers.organization_id).toBe(ORG);
    expect(value).toMatchObject({ organization_id: ORG, organization_verified: true });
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

  it('verified metadata is carried only in canonical form, field by field', () => {
    const good = buildDlqPublication(refusal({
      verifiedOrganizationId: ORG, verifiedEventMetadata: { connectorId: CONNECTOR, eventId: EVENT, idempotencyKey: IDEMPOTENCY },
    }), FIXED_NOW, mint).value;
    expect(good).toMatchObject({ connector_id: CONNECTOR, source_event_id: EVENT, source_idempotency_key: IDEMPOTENCY });
    const bad = buildDlqPublication(refusal({
      verifiedOrganizationId: ORG, verifiedEventMetadata: { connectorId: 'conn-1', eventId: 42, idempotencyKey: 'short' },
    }), FIXED_NOW, mint).value;
    expect(bad).toMatchObject({ connector_id: null, source_event_id: null, source_idempotency_key: null });
  });

  it.each([null, '', 'bad id, with spaces', 'a'.repeat(129)])(
    'a missing or malformed source request id (%p) is never copied; the DLQ record mints its own',
    (id) => {
      const { headers, value } = buildDlqPublication(refusal({ sourceRequestId: id as string | null }), FIXED_NOW, mint);
      expect(value.source_request_id).toBeNull();
      expect(headers.request_id).toMatch(/^0b1c0000-0000-4000-8000-\d{12}$/);
    },
  );

  it(`keeps a source offset above Number.MAX_SAFE_INTEGER (${HUGE_OFFSET}) EXACT, as a string`, () => {
    const { value, key } = buildDlqPublication(refusal(), FIXED_NOW, mint);
    expect(value.source_offset).toBe(HUGE_OFFSET);
    expect(String(Number(HUGE_OFFSET))).not.toBe(HUGE_OFFSET);
    expect(key).toBe(`orqentra.pipeline.validated:3:${HUGE_OFFSET}`);
    expect(JSON.parse(JSON.stringify(value)).source_offset).toBe(HUGE_OFFSET);
  });

  it('the key is exactly the source coordinates: same coordinates → same key, another offset → another key, organization irrelevant', () => {
    const a = buildDlqPublication(refusal({ verifiedOrganizationId: ORG }), FIXED_NOW, mint).key;
    const b = buildDlqPublication(refusal({ reason: 'MESSAGE_NOT_JSON' }), FIXED_NOW, mint).key;
    const c = buildDlqPublication(refusal({ source: { ...SOURCE, offset: '9007199254740994' } }), FIXED_NOW, mint).key;
    expect(a).toBe(b);
    expect(a).not.toBe(c);
    expect(dlqKey(SOURCE)).toBe(`${SOURCE.topic}:${SOURCE.partition}:${SOURCE.offset}`);
  });

  it('carries no source key, and exactly the sixteen canonical fields', () => {
    const { value } = buildDlqPublication(VECTORS['null value'], FIXED_NOW, mint);
    expect(value.source_key).toBeNull();
    expect(Object.keys(value)).toHaveLength(16);
  });
});
