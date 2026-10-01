import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import { buildDlqPublication, dlqKey, DlqRefusal } from './dlq-record';
import { CLASSIFIED_EVENT_REQUIRED_FIELDS } from './interfaces/classified-event.interface';
import {
  ENRICH_FAILURE_DETAIL_CODES,
  ENRICH_FAILURE_REASONS,
  UES_TOP_LEVEL_PROPERTIES,
} from './interfaces/dlq-event.interface';

// The CONTRACT itself — contracts/pipeline-dlq-record.schema.json — executed through enrich's OWN ajv.
const CONTRACTS = join(__dirname, '..', '..', '..', '..', 'contracts');
const schema = JSON.parse(readFileSync(join(CONTRACTS, 'pipeline-dlq-record.schema.json'), 'utf8'));
const ues = JSON.parse(readFileSync(join(CONTRACTS, 'universal-event-schema.json'), 'utf8'));
const validateRecord = new Ajv({ allErrors: true, strict: true, allowUnionTypes: true }).compile(schema);
const conforms = (value: unknown) => {
  const ok = validateRecord(value);
  return { ok, errors: ok ? [] : (validateRecord.errors ?? []).map((e) => `${e.instancePath} ${e.message}`) };
};

const ORG = '0e1c0000-0000-4000-8000-0000000000a1';
const CONNECTOR = '0e1c0000-0000-4000-8000-0000000000c1';
const EVENT = '0e1c0000-0000-4000-8000-0000000000e1';
const IDEMPOTENCY = 'c'.repeat(64);
const HUGE_OFFSET = '9007199254740993'; // Number.MAX_SAFE_INTEGER + 2: not representable as a JS number
const SOURCE = { topic: 'orqentra.pipeline.classified', partition: 7, offset: HUGE_OFFSET };
const FIXED_NOW = () => new Date('2026-09-30T10:00:00.123Z');
let ids = 0;
const mint = () => `0e1c0000-0000-4000-8000-${String(++ids).padStart(12, '0')}`;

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

// ── The contract vectors: one per canonical enrich refusal shape ───────────────────────────────────

const VECTORS: Record<string, DlqRefusal> = {
  'final UES failure (verified organization and metadata)': refusal({
    reason: 'UES_VALIDATION_FAILURE', detailCode: 'ues.source_category', sourceRequestId: 'req-op-E',
    verifiedOrganizationId: ORG, verifiedEventMetadata: VERIFIED_META,
  }),
  'final UES failure with no safe property (ues)': refusal({
    reason: 'UES_VALIDATION_FAILURE', detailCode: 'ues', sourceRequestId: 'req-op-E', verifiedOrganizationId: ORG,
  }),
  'ingress body failure (organization NOT verified)': refusal({
    reason: 'SCHEMA_VALIDATION_FAILED', detailCode: 'body.entities', sourceRequestId: 'req-op-E',
  }),
  'non-object body': refusal({ reason: 'SCHEMA_VALIDATION_FAILED', detailCode: 'body', sourceRequestId: 'req-op-E' }),
  'organization mismatch': refusal({
    reason: 'ENVELOPE_ORGANIZATION_MISMATCH', detailCode: 'organization_id', sourceRequestId: 'req-op-E',
  }),
  'unsupported version': refusal({ reason: 'ENVELOPE_VERSION_UNSUPPORTED', detailCode: 'schema_version' }),
  'malformed JSON': refusal({ reason: 'MESSAGE_NOT_JSON', detailCode: null }),
  'null value': refusal({ reason: 'MESSAGE_VALUE_MISSING', detailCode: null }),
  'unexpected producer': refusal({ reason: 'ENVELOPE_PRODUCER_UNEXPECTED', detailCode: 'service_name' }),
};

describe('enrich pipeline DLQ contract vectors (contracts/pipeline-dlq-record.schema.json)', () => {
  it.each(Object.entries(VECTORS))('%s — the built record conforms to the schema', (_label, r) => {
    const { value } = buildDlqPublication(r, FIXED_NOW, mint);
    expect(conforms(value)).toEqual({ ok: true, errors: [] });
  });

  it.each(ENRICH_FAILURE_REASONS.map((r) => [r]))('reason %s conforms under refused_by orqentra-enrich', (reason) => {
    expect(conforms(buildDlqPublication(refusal({ reason, detailCode: null }), FIXED_NOW, mint).value).ok).toBe(true);
  });

  it.each(ENRICH_FAILURE_DETAIL_CODES.map((c) => [c]))('detail code %s conforms under refused_by orqentra-enrich', (code) => {
    expect(conforms(buildDlqPublication(refusal({ detailCode: code }), FIXED_NOW, mint).value).ok).toBe(true);
  });

  const valid = () => ({ ...buildDlqPublication(VECTORS['organization mismatch'], FIXED_NOW, mint).value }) as Record<string, unknown>;
  const verifiedValid = () =>
    ({ ...buildDlqPublication(VECTORS['final UES failure (verified organization and metadata)'], FIXED_NOW, mint).value }) as Record<string, unknown>;

  it.each<[string, () => Record<string, unknown>]>([
    ['a raw_event property (even null)', () => ({ ...verifiedValid(), raw_event: null })],
    ['a copied payload', () => ({ ...verifiedValid(), payload: { name: 'x' } })],
    ['a copied source_raw', () => ({ ...verifiedValid(), source_raw: 'Customer: Acme' })],
    ['copied entities', () => ({ ...verifiedValid(), entities: [{ name: 'Acme' }] })],
    ['a copied classification', () => ({ ...verifiedValid(), category: 'finance' })],
    ['a free-form failure_details string (validator text)', () => ({ ...verifiedValid(), failure_details: '/event_id must match format "uuid"' })],
    ['a numeric source_offset', () => ({ ...valid(), source_offset: 1234 })],
    ['organization_verified=false with an organization', () => ({ ...valid(), organization_id: ORG })],
    ['organization_verified=true with a null organization', () => ({ ...valid(), organization_verified: true })],
    ['unverified but carrying a connector id', () => ({ ...valid(), connector_id: CONNECTOR })],
    ['a missing source_topic', () => { const v = valid(); delete v.source_topic; return v; }],
    ['a deep UES path (ues.entities.name)', () => ({ ...verifiedValid(), failure_detail_code: 'ues.entities.name' })],
    ['an unknown UES property (ues.event_type)', () => ({ ...verifiedValid(), failure_detail_code: 'ues.event_type' })],
    ['the validate declaration detail code (event_type_contract)', () => ({ ...valid(), failure_detail_code: 'event_type_contract' })],
    ['a classify-only detail code (body.routing_config)', () => ({ ...valid(), failure_detail_code: 'body.routing_config' })],
    ['the retired classify synonym under refused_by orqentra-enrich', () => ({ ...valid(), failure_reason: 'CONNECTOR_UNDECLARED_EVENT_TYPE' })],
    ['a reason enrich does not have', () => ({ ...valid(), failure_reason: 'GRAPH_TRAVERSAL_FAILED' })],
    ['dlq_schema_version 2', () => ({ ...valid(), dlq_schema_version: 2 })],
    ['a malformed source_request_id', () => ({ ...valid(), source_request_id: 'bad id, x' })],
    ['the magic organization "unknown"', () => ({ ...verifiedValid(), organization_id: 'unknown' })],
  ])('REJECTS %s', (_label, build) => {
    expect(conforms(build()).ok).toBe(false);
  });

  it('pins enrich\'s closed vocabularies in the schema to the code (no drift either way)', () => {
    const branch = schema.allOf.find((b: any) => b.if?.properties?.refused_by?.const === 'orqentra-enrich');
    expect(branch.then.properties.failure_reason.enum).toEqual([...ENRICH_FAILURE_REASONS]);
    expect(branch.then.properties.failure_detail_code.enum).toEqual([null, ...ENRICH_FAILURE_DETAIL_CODES]);
    expect(schema.additionalProperties).toBe(false);
    expect(schema.properties).not.toHaveProperty('raw_event');
    expect(schema.properties.dlq_schema_version.const).toBe(1);
  });

  it('the UES property list is EXACTLY the Universal Event Schema\'s top-level properties, each with one ues.* code', () => {
    expect([...UES_TOP_LEVEL_PROPERTIES]).toEqual(Object.keys(ues.properties));
    const uesCodes = ENRICH_FAILURE_DETAIL_CODES.filter((c) => c.startsWith('ues'));
    expect(uesCodes).toEqual(['ues', ...UES_TOP_LEVEL_PROPERTIES.map((p) => `ues.${p}`)]);
  });

  it('every required classified field has a closed detail code', () => {
    for (const field of CLASSIFIED_EVENT_REQUIRED_FIELDS) {
      expect(ENRICH_FAILURE_DETAIL_CODES).toContain(`body.${field}`);
    }
  });

  it('the additive enrich branch leaves validate\'s, resolve\'s and classify\'s branches in force', () => {
    for (const other of ['orqentra-validate', 'orqentra-resolve', 'orqentra-classify']) {
      const asOther = { ...valid(), refused_by: other };
      expect({ other, ok: conforms(asOther).ok }).toEqual({ other, ok: true });
      // enrich-only vocabulary is refused under every other producer.
      expect(conforms({ ...asOther, failure_reason: 'UES_VALIDATION_FAILURE' }).ok).toBe(false);
      expect(conforms({ ...asOther, failure_detail_code: 'ues.event_id' }).ok).toBe(false);
    }
  });

  it('keeps the existing enrich final-UES reason, distinct from the ingress schema reason', () => {
    expect(ENRICH_FAILURE_REASONS).toContain('UES_VALIDATION_FAILURE');
    expect(ENRICH_FAILURE_REASONS).toContain('SCHEMA_VALIDATION_FAILED');
  });
});

describe('buildDlqPublication (enrich)', () => {
  it('builds the canonical headers: the envelope version, THIS record\'s id, orqentra-enrich, THIS time', () => {
    const { headers, value } = buildDlqPublication(VECTORS['organization mismatch'], FIXED_NOW, mint);
    expect(headers).toEqual({
      schema_version: '1',
      request_id: 'req-op-E',
      service_name: 'orqentra-enrich',
      produced_at: '2026-09-30T10:00:00.123Z',
      failure_reason: 'ENVELOPE_ORGANIZATION_MISMATCH',
    });
    expect(value.refused_at).toBe(headers.produced_at);
    expect(value.refused_by).toBe('orqentra-enrich');
  });

  it('a VERIFIED organization is in the header and the body, with verified metadata', () => {
    const { headers, value } = buildDlqPublication(VECTORS['final UES failure (verified organization and metadata)'], FIXED_NOW, mint);
    expect(headers.organization_id).toBe(ORG);
    expect(value).toMatchObject({
      organization_id: ORG, organization_verified: true,
      connector_id: CONNECTOR, source_event_id: EVENT, source_idempotency_key: IDEMPOTENCY,
      failure_reason: 'UES_VALIDATION_FAILURE', failure_detail_code: 'ues.source_category',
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

  it('metadata is NEVER carried without a verified organization, even if a caller supplies it', () => {
    const { value } = buildDlqPublication(refusal({ verifiedEventMetadata: VERIFIED_META }), FIXED_NOW, mint);
    expect(value).toMatchObject({ connector_id: null, source_event_id: null, source_idempotency_key: null });
    expect(conforms(value).ok).toBe(true);
  });

  it('verified metadata is carried only in canonical form, field by field (a malformed identifier is nulled)', () => {
    const bad = buildDlqPublication(refusal({
      verifiedOrganizationId: ORG, verifiedEventMetadata: { connectorId: 'conn-1', eventId: 'not-a-uuid', idempotencyKey: 'short' },
    }), FIXED_NOW, mint).value;
    expect(bad).toMatchObject({ connector_id: null, source_event_id: null, source_idempotency_key: null });
    expect(conforms(bad).ok).toBe(true);
    expect(JSON.stringify(bad)).not.toContain('not-a-uuid');
  });

  it.each([null, '', 'bad id, with spaces', 'a'.repeat(129)])(
    'a missing or malformed source request id (%p) is never copied; the DLQ record mints its own',
    (id) => {
      const { headers, value } = buildDlqPublication(refusal({ sourceRequestId: id as string | null }), FIXED_NOW, mint);
      expect(value.source_request_id).toBeNull();
      expect(headers.request_id).toMatch(/^0e1c0000-0000-4000-8000-\d{12}$/);
    },
  );

  it(`keeps a source offset above Number.MAX_SAFE_INTEGER (${HUGE_OFFSET}) EXACT, as a string`, () => {
    const { value, key } = buildDlqPublication(refusal(), FIXED_NOW, mint);
    expect(value.source_offset).toBe(HUGE_OFFSET);
    expect(String(Number(HUGE_OFFSET))).not.toBe(HUGE_OFFSET);
    expect(key).toBe(`orqentra.pipeline.classified:7:${HUGE_OFFSET}`);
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
