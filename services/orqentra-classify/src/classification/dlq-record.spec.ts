import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import { buildDlqPublication, dlqKey, DlqRefusal } from './dlq-record';
import { RESOLVED_EVENT_REQUIRED_FIELDS } from './interfaces/resolved-event.interface';
import {
  CLASSIFY_FAILURE_DETAIL_CODES,
  CLASSIFY_FAILURE_REASONS,
} from './interfaces/dlq-event.interface';

// The CONTRACT itself — contracts/pipeline-dlq-record.schema.json — executed through classify's OWN ajv.
const SCHEMA_PATH = join(__dirname, '..', '..', '..', '..', 'contracts', 'pipeline-dlq-record.schema.json');
const schema = JSON.parse(readFileSync(SCHEMA_PATH, 'utf8'));
const validateRecord = new Ajv({ allErrors: true, strict: true, allowUnionTypes: true }).compile(schema);
const conforms = (value: unknown) => {
  const ok = validateRecord(value);
  return { ok, errors: ok ? [] : (validateRecord.errors ?? []).map((e) => `${e.instancePath} ${e.message}`) };
};

const ORG = '0c1a0000-0000-4000-8000-0000000000a1';
const CONNECTOR = '0c1a0000-0000-4000-8000-0000000000c1';
const EVENT = '0c1a0000-0000-4000-8000-0000000000e1';
const IDEMPOTENCY = 'b'.repeat(64);
const HUGE_OFFSET = '9007199254740993'; // Number.MAX_SAFE_INTEGER + 2: not representable as a JS number
const SOURCE = { topic: 'orqentra.pipeline.resolved', partition: 5, offset: HUGE_OFFSET };
const FIXED_NOW = () => new Date('2026-09-30T10:00:00.123Z');
let ids = 0;
const mint = () => `0c1a0000-0000-4000-8000-${String(++ids).padStart(12, '0')}`;

const refusal = (overrides: Partial<DlqRefusal> = {}): DlqRefusal => ({
  reason: 'ENVELOPE_HEADER_MISSING',
  detailCode: 'request_id',
  source: SOURCE,
  sourceRequestId: null,
  verifiedOrganizationId: null,
  verifiedEventMetadata: null,
  ...overrides,
});

const VERIFIED_META = { connectorId: CONNECTOR, eventId: EVENT, idempotencyKey: IDEMPOTENCY };
const VERIFIED_BUILDER_CASE = refusal({
  reason: 'SCHEMA_VALIDATION_FAILED', detailCode: 'body.routing_config', sourceRequestId: 'req-op-C',
  verifiedOrganizationId: ORG, verifiedEventMetadata: VERIFIED_META,
});

// ── The contract vectors: one per canonical classify refusal shape ─────────────────────────────────

const VECTORS: Record<string, DlqRefusal> = {
  'body schema failure (organization NOT verified)': refusal({
    reason: 'SCHEMA_VALIDATION_FAILED', detailCode: 'body.routing_config', sourceRequestId: 'req-op-C',
  }),
  'non-object body': refusal({ reason: 'SCHEMA_VALIDATION_FAILED', detailCode: 'body', sourceRequestId: 'req-op-C' }),
  'unknown organization (missing organization_id header)': refusal({
    reason: 'ENVELOPE_HEADER_MISSING', detailCode: 'organization_id', sourceRequestId: 'req-op-C',
  }),
  'organization mismatch': refusal({
    reason: 'ENVELOPE_ORGANIZATION_MISMATCH', detailCode: 'organization_id', sourceRequestId: 'req-op-C',
  }),
  'unsupported version': refusal({ reason: 'ENVELOPE_VERSION_UNSUPPORTED', detailCode: 'schema_version' }),
  'malformed JSON': refusal({ reason: 'MESSAGE_NOT_JSON', detailCode: null }),
  'null value': refusal({ reason: 'MESSAGE_VALUE_MISSING', detailCode: null }),
  'unexpected producer': refusal({ reason: 'ENVELOPE_PRODUCER_UNEXPECTED', detailCode: 'service_name' }),
};

describe('classify pipeline DLQ contract vectors (contracts/pipeline-dlq-record.schema.json)', () => {
  it.each(Object.entries(VECTORS))('%s — the built record conforms to the schema', (_label, r) => {
    const { value } = buildDlqPublication(r, FIXED_NOW, mint);
    expect(conforms(value)).toEqual({ ok: true, errors: [] });
  });

  it.each(CLASSIFY_FAILURE_REASONS.map((r) => [r]))('reason %s conforms under refused_by orqentra-classify', (reason) => {
    expect(conforms(buildDlqPublication(refusal({ reason, detailCode: null }), FIXED_NOW, mint).value).ok).toBe(true);
  });

  it.each(CLASSIFY_FAILURE_DETAIL_CODES.map((c) => [c]))('detail code %s conforms under refused_by orqentra-classify', (code) => {
    expect(conforms(buildDlqPublication(refusal({ detailCode: code }), FIXED_NOW, mint).value).ok).toBe(true);
  });

  const valid = () => ({ ...buildDlqPublication(VECTORS['organization mismatch'], FIXED_NOW, mint).value }) as Record<string, unknown>;
  // Builder capability only: no current classify reason carries a verified organization (E4 retired the one that did).
  const verifiedValid = () =>
    ({ ...buildDlqPublication(VERIFIED_BUILDER_CASE, FIXED_NOW, mint).value }) as Record<string, unknown>;

  it.each<[string, () => Record<string, unknown>]>([
    ['a raw_event property (even null)', () => ({ ...valid(), raw_event: null })],
    ['a copied payload', () => ({ ...valid(), payload: { name: 'x' } })],
    ['a copied source_raw', () => ({ ...valid(), source_raw: 'Customer: Acme' })],
    ['a submitted event type', () => ({ ...verifiedValid(), event_type: 'customer_snapshot' })],
    ['a numeric source_offset', () => ({ ...valid(), source_offset: 1234 })],
    ['organization_verified=false with an organization', () => ({ ...valid(), organization_id: ORG })],
    ['organization_verified=true with a null organization', () => ({ ...valid(), organization_verified: true })],
    ['unverified but carrying a connector id', () => ({ ...valid(), connector_id: CONNECTOR })],
    ['unverified but carrying a source event id', () => ({ ...valid(), source_event_id: EVENT })],
    ['a missing source_topic', () => { const v = valid(); delete v.source_topic; return v; }],
    ['a missing source_offset', () => { const v = valid(); delete v.source_offset; return v; }],
    ['a free-form failure_details string', () => ({ ...valid(), failure_details: "event type 'x' is not declared for connector 'y'" })],
    ['a classify detail code outside its closed set (validate\'s connector_contract)', () => ({ ...valid(), failure_detail_code: 'connector_contract' })],
    ['a classify detail code outside its closed set (body.payload)', () => ({ ...valid(), failure_detail_code: 'body.payload' })],
    ['a nested detail path (body.routing_config.kafka_topic_mode)', () => ({ ...valid(), failure_detail_code: 'body.routing_config.kafka_topic_mode' })],
    ['a validate-only reason under refused_by orqentra-classify', () => ({ ...valid(), failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE' })],
    ['a domain reason classify does not have', () => ({ ...valid(), failure_reason: 'CLASSIFICATION_FAILED' })],
    ['dlq_schema_version 2', () => ({ ...valid(), dlq_schema_version: 2 })],
    ['a malformed source_request_id', () => ({ ...valid(), source_request_id: 'bad id, x' })],
    ['an uppercase verified organization', () => ({ ...verifiedValid(), organization_id: ORG.toUpperCase() })],
    ['the magic organization "unknown"', () => ({ ...verifiedValid(), organization_id: 'unknown' })],
  ])('REJECTS %s', (_label, build) => {
    expect(conforms(build()).ok).toBe(false);
  });

  it('pins classify\'s closed vocabularies in the schema to the code (no drift either way)', () => {
    const branch = schema.allOf.find((b: any) => b.if?.properties?.refused_by?.const === 'orqentra-classify');
    expect(branch.then.properties.failure_reason.enum).toEqual([...CLASSIFY_FAILURE_REASONS]);
    expect(branch.then.properties.failure_detail_code.enum).toEqual([null, ...CLASSIFY_FAILURE_DETAIL_CODES]);
    expect(schema.additionalProperties).toBe(false);
    expect(schema.properties).not.toHaveProperty('raw_event');
    expect(schema.properties.dlq_schema_version.const).toBe(1);
  });

  it('the additive classify branch leaves validate\'s and resolve\'s branches in force', () => {
    const asValidate = { ...valid(), refused_by: 'orqentra-validate' };
    const asResolve = { ...valid(), refused_by: 'orqentra-resolve' };
    expect(conforms(asValidate).ok).toBe(true);
    expect(conforms(asResolve).ok).toBe(true);
    // classify-only vocabulary is refused under the other producers.
    expect(conforms({ ...asValidate, failure_detail_code: 'body.routing_config' }).ok).toBe(false);
    // E4: the retired synonym and classify's former declaration detail are refused under classify AND resolve;
    // event_type_contract survives only as validate's declaration detail.
    expect(conforms({ ...asResolve, failure_detail_code: 'event_type_contract' }).ok).toBe(false);
    expect(conforms({ ...asResolve, failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE' }).ok).toBe(false);
    expect(conforms({ ...valid(), failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE' }).ok).toBe(false);
    expect(conforms({ ...valid(), failure_detail_code: 'event_type_contract' }).ok).toBe(false);
    expect(conforms({ ...asValidate, failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE', failure_detail_code: 'event_type_contract' }).ok).toBe(true);
  });

  it('every required body field has a closed detail code', () => {
    for (const field of RESOLVED_EVENT_REQUIRED_FIELDS) {
      expect(CLASSIFY_FAILURE_DETAIL_CODES).toContain(`body.${field}`);
    }
  });

  it('E4: classify has NO declaration reason — the synonym is retired and validate\'s code is never borrowed', () => {
    expect(CLASSIFY_FAILURE_REASONS).not.toContain('CONNECTOR_UNDECLARED_EVENT_TYPE');
    expect(CLASSIFY_FAILURE_REASONS).not.toContain('CONNECTOR_UNKNOWN_EVENT_TYPE');
    expect(CLASSIFY_FAILURE_DETAIL_CODES).not.toContain('event_type_contract');
    expect(CLASSIFY_FAILURE_REASONS.filter((r) => /EVENT_TYPE/.test(r))).toEqual([]);
  });
});

describe('buildDlqPublication (classify)', () => {
  it('builds the canonical headers: the envelope version, THIS record\'s id, orqentra-classify, THIS time', () => {
    const { headers, value } = buildDlqPublication(VECTORS['organization mismatch'], FIXED_NOW, mint);
    expect(headers).toEqual({
      schema_version: '1',
      request_id: 'req-op-C',
      service_name: 'orqentra-classify',
      produced_at: '2026-09-30T10:00:00.123Z',
      failure_reason: 'ENVELOPE_ORGANIZATION_MISMATCH',
    });
    expect(value.refused_at).toBe(headers.produced_at);
    expect(value.refused_by).toBe('orqentra-classify');
  });

  it('builder capability: a VERIFIED organization is in the header and the body, with verified metadata', () => {
    const { headers, value } = buildDlqPublication(VERIFIED_BUILDER_CASE, FIXED_NOW, mint);
    expect(headers.organization_id).toBe(ORG);
    expect(value).toMatchObject({
      organization_id: ORG, organization_verified: true,
      connector_id: CONNECTOR, source_event_id: EVENT, source_idempotency_key: IDEMPOTENCY,
    });
    expect(conforms(value).ok).toBe(true);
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

  it('metadata is NEVER carried without a verified organization, even if a caller supplies it', () => {
    const { value } = buildDlqPublication(refusal({ verifiedEventMetadata: VERIFIED_META }), FIXED_NOW, mint);
    expect(value).toMatchObject({ connector_id: null, source_event_id: null, source_idempotency_key: null });
    expect(conforms(value).ok).toBe(true);
  });

  it('verified metadata is carried only in canonical form, field by field', () => {
    const bad = buildDlqPublication(refusal({
      verifiedOrganizationId: ORG, verifiedEventMetadata: { connectorId: 'conn-1', eventId: 42, idempotencyKey: 'short' },
    }), FIXED_NOW, mint).value;
    expect(bad).toMatchObject({ connector_id: null, source_event_id: null, source_idempotency_key: null });
    expect(conforms(bad).ok).toBe(true);
  });

  it.each([null, '', 'bad id, with spaces', 'a'.repeat(129)])(
    'a missing or malformed source request id (%p) is never copied; the DLQ record mints its own',
    (id) => {
      const { headers, value } = buildDlqPublication(refusal({ sourceRequestId: id as string | null }), FIXED_NOW, mint);
      expect(value.source_request_id).toBeNull();
      expect(headers.request_id).toMatch(/^0c1a0000-0000-4000-8000-\d{12}$/);
    },
  );

  it(`keeps a source offset above Number.MAX_SAFE_INTEGER (${HUGE_OFFSET}) EXACT, as a string`, () => {
    const { value, key } = buildDlqPublication(refusal(), FIXED_NOW, mint);
    expect(value.source_offset).toBe(HUGE_OFFSET);
    expect(String(Number(HUGE_OFFSET))).not.toBe(HUGE_OFFSET);
    expect(key).toBe(`orqentra.pipeline.resolved:5:${HUGE_OFFSET}`);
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
