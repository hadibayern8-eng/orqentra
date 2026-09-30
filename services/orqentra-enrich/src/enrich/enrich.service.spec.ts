import 'reflect-metadata';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import Ajv from 'ajv';
import { Test, TestingModule } from '@nestjs/testing';
import type { IHeaders } from 'kafkajs';
import { ClassifiedKafkaRecord, EnrichService } from './enrich.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { GraphTraversalService } from './graph/graph-traversal.service';
import { UesValidatorService } from './ues/ues-validator.service';
import { ClassifiedEvent, CLASSIFIED_EVENT_REQUIRED_FIELDS } from './interfaces/classified-event.interface';
import { NormalizedEvent } from './interfaces/normalized-event.interface';

// ── Fixtures ──────────────────────────────────────────────────────────────────

const ORG = '0e1c0000-0000-4000-8000-0000000000a1';
const ORG_2 = '0e1c0000-0000-4000-8000-0000000000a2';
const ORG_B = '0e1c0000-0000-4000-8000-0000000000b2';
const CONNECTOR = '0e1c0000-0000-4000-8000-0000000000c1';
const CONNECTOR_2 = '0e1c0000-0000-4000-8000-0000000000c2';
const EVENT = '0e1c0000-0000-4000-8000-0000000000e1';
const SOURCE_TOPIC = 'orqentra.pipeline.classified';
const SOURCE_OFFSET = '9007199254740993'; // above Number.MAX_SAFE_INTEGER: must survive as a string
const DLQ_TOPIC = 'orqentra.dlq.pipeline';
const NORMALIZED_TOPIC = 'orqentra.normalized.events';

// Every DLQ record this suite sees is checked against the CONTRACT itself, through enrich's own ajv.
const conformsToContract = new Ajv({ allErrors: true, strict: true, allowUnionTypes: true }).compile(
  JSON.parse(readFileSync(join(__dirname, '..', '..', '..', '..', 'contracts', 'pipeline-dlq-record.schema.json'), 'utf8')),
);

/** The five-header envelope orqentra-classify emits, as KafkaJS delivers it (Buffers). */
function envelopeHeaders(organizationId: string, requestId: string, overrides: Record<string, unknown> = {}): IHeaders {
  const h: Record<string, unknown> = {
    schema_version: '1',
    organization_id: organizationId,
    request_id: requestId,
    service_name: 'orqentra-classify',
    produced_at: '2026-09-30T10:00:00.000Z',
    event_id: EVENT,
    preliminary_severity: 'info',
    classified_route: 'bulk',
    ...overrides,
  };
  for (const [k, v] of Object.entries(h)) {
    if (v === undefined) delete h[k];
    else if (typeof v === 'string') h[k] = Buffer.from(v, 'utf8');
  }
  return h as IHeaders;
}

function kafkaRecord(value: Buffer | null, headers: IHeaders): ClassifiedKafkaRecord {
  return { topic: SOURCE_TOPIC, partition: 4, offset: SOURCE_OFFSET, value, headers };
}

function buildClassifiedEvent(overrides: Partial<ClassifiedEvent> = {}): ClassifiedEvent {
  return {
    event_id: EVENT,
    source_idempotency_key: 'a'.repeat(64),
    processing_time: '2026-06-07T10:00:00.000Z',
    arrival_lag_sec: 60,
    is_late_arrival: false,
    validation_time: '2026-06-07T10:00:00.100Z',
    resolution_time: '2026-06-07T10:00:00.200Z',
    organization_id: ORG,
    connector_id: CONNECTOR,
    event_time: '2026-06-07T09:59:00.000Z',
    source_category: 'erp',
    source_system: 'SAP',
    source_raw: 'order_created',
    payload: { order_id: 'ORD-001', amount: 9500 },
    entities: [
      {
        canonical_id: 'ent_machine_003',
        type: 'equipment',
        name: 'Machine 3',
        role: 'affected',
        resolution_method: 'exact',
      },
    ],
    entity_resolution_status: 'resolved',
    routing_config: { graph_engine: 'age', kafka_topic_mode: 'bulk' },
    category: 'operational',
    subcategory: 'logistics',
    preliminary_severity: 'info',
    ai_tags: [],
    classification_time: '2026-06-07T10:00:00.300Z',
    classification_rule_id: 'operational.logistics.info',
    classified_route: 'bulk',
    ...overrides,
  };
}

// ── Test suite ────────────────────────────────────────────────────────────────

describe('EnrichService', () => {
  let service: EnrichService;
  let publishMock: jest.Mock;
  let graphMock: jest.Mock;
  let validatorMock: jest.Mock;

  /**
   * One canonical classified record through the REAL boundary (handleRecord): the header organization is the body's
   * (a canonical, agreeing pair) unless overridden.
   */
  const enrich = (event: unknown, requestId = 'req-1', headerOverrides: Record<string, unknown> = {}) => {
    const bodyOrg = (event as { organization_id?: unknown } | null)?.organization_id;
    const headerOrg = typeof bodyOrg === 'string' ? bodyOrg : ORG;
    return service.handleRecord(
      kafkaRecord(Buffer.from(JSON.stringify(event), 'utf8'), envelopeHeaders(headerOrg, requestId, headerOverrides)),
    );
  };
  type Published = Omit<KafkaPublishOptions, 'value'> & { value: Record<string, any> };
  const publishedTo = (topic: string): Published[] =>
    publishMock.mock.calls.map((c) => c[0] as Published).filter((o) => o.topic === topic);
  const dlqCalls = () => publishedTo(DLQ_TOPIC);
  const normalizedCalls = () => publishedTo(NORMALIZED_TOPIC);

  /** The one refusal published, checked against the canonical contract and the unverified-organization rule. */
  const expectUnverifiedRefusal = (reason: string, detailCode: string | null) => {
    expect(normalizedCalls()).toHaveLength(0);
    expect(dlqCalls()).toHaveLength(1);
    const dlq = dlqCalls()[0];
    expect(conformsToContract(dlq.value)).toBe(true);
    expect(dlq.value).toMatchObject({
      refused_by: 'orqentra-enrich', failure_reason: reason, failure_detail_code: detailCode,
      source_topic: SOURCE_TOPIC, source_partition: 4, source_offset: SOURCE_OFFSET, source_key: null,
      organization_id: null, organization_verified: false,
      connector_id: null, source_event_id: null, source_idempotency_key: null,
    });
    expect(dlq.key).toBe(`${SOURCE_TOPIC}:4:${SOURCE_OFFSET}`);
    expect(dlq.headers).not.toHaveProperty('organization_id');
    expect(dlq.headers).toMatchObject({ schema_version: '1', service_name: 'orqentra-enrich', failure_reason: reason });
    expect(dlq.value).not.toHaveProperty('raw_event');
    expect(dlq.value).not.toHaveProperty('failure_details');
    // No enrichment, no assembly.
    expect(graphMock).not.toHaveBeenCalled();
    expect(validatorMock).not.toHaveBeenCalled();
    return dlq;
  };

  beforeEach(async () => {
    publishMock = jest.fn().mockResolvedValue(undefined);
    graphMock = jest.fn().mockResolvedValue([]);
    validatorMock = jest.fn().mockReturnValue({ valid: true });

    const module: TestingModule = await Test.createTestingModule({
      providers: [
        EnrichService,
        {
          provide: KafkaProducerService,
          useValue: { publish: publishMock },
        },
        {
          provide: GraphTraversalService,
          useValue: { getDownstreamEntities: graphMock },
        },
        {
          provide: UesValidatorService,
          useValue: { check: validatorMock },
        },
      ],
    }).compile();

    service = module.get<EnrichService>(EnrichService);
  });

  // ── Input schema guard ─────────────────────────────────────────────────────

  describe('input schema guard (refused to the canonical DLQ, never skipped)', () => {
    it('a JSON null body is SCHEMA_VALIDATION_FAILED / body', async () => {
      await enrich(null, 'req-001');
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body');
    });

    it('a non-object body is SCHEMA_VALIDATION_FAILED / body', async () => {
      await enrich('not-an-object', 'req-001');
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body');
    });

    it('an event with missing required fields names the first one', async () => {
      await enrich({ event_id: 'x' }, 'req-001');
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.organization_id');
    });
  });

  // ── Bulk lane enrichment ───────────────────────────────────────────────────

  describe('bulk lane enrichment (classified_route = "bulk")', () => {
    it('publishes to orqentra.normalized.events for bulk events', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-bulk-001');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.topic).toBe('orqentra.normalized.events');
    });

    it('skips graph traversal for bulk events', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-bulk-002');

      expect(graphMock).not.toHaveBeenCalled();
    });

    it('sets downstream_entities to [] for bulk events', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-bulk-003');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual([]);
    });

    it('strips pipeline-internal fields from the normalized event', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-bulk-004');

      const published = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(published).not.toHaveProperty('classified_route');
      expect(published).not.toHaveProperty('routing_config');
      expect(published).not.toHaveProperty('classification_time');
      expect(published).not.toHaveProperty('classification_rule_id');
      expect(published).not.toHaveProperty('validation_time');
      expect(published).not.toHaveProperty('resolution_time');
    });

    it('sets null/default UES fields that will be populated by downstream services', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-bulk-005');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.anomaly_score).toBeNull();
      expect(published.final_severity).toBeNull();
      expect(published.severity_score).toBeNull();
      expect(published.embedding_stored).toBe(false);
      expect(published.resolution.status).toBe('open');
    });

    it('passes organization_id in Kafka headers for bulk events', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk', organization_id: ORG_2 });
      await enrich(event, 'req-bulk-006');

      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.headers.organization_id).toBe(ORG_2);
      expect(call.headers.schema_version).toBe('1');
      expect(call.headers.classified_route).toBe('bulk');
    });

    it('uses organization_id:connector_id as the Kafka partition key', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        organization_id: ORG_2,
        connector_id: CONNECTOR_2,
      });
      await enrich(event, 'req-bulk-007');

      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.key).toBe(`${ORG_2}:${CONNECTOR_2}`);
    });
  });

  // ── Priority lane enrichment ───────────────────────────────────────────────

  describe('priority lane enrichment (classified_route = "priority")', () => {
    it('publishes to orqentra.normalized.events for priority events', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'critical',
      });
      await enrich(event, 'req-prio-001');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.topic).toBe('orqentra.normalized.events');
    });

    it('calls graph traversal for priority events', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'critical',
      });
      await enrich(event, 'req-prio-002');

      expect(graphMock).toHaveBeenCalledTimes(1);
      expect(graphMock).toHaveBeenCalledWith(event);
    });

    it('populates downstream_entities from graph traversal result', async () => {
      const downstreamIds = ['ent_erp_warehouse', 'ent_order_fulfillment'];
      graphMock.mockResolvedValue(downstreamIds);

      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'high',
      });
      await enrich(event, 'req-prio-003');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual(downstreamIds);
    });

    it('passes classified_route = "priority" in Kafka headers', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'warning',
      });
      await enrich(event, 'req-prio-004');

      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.headers.classified_route).toBe('priority');
    });

    it('strips pipeline-internal fields from priority normalized events', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'critical',
      });
      await enrich(event, 'req-prio-005');

      const published = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(published).not.toHaveProperty('classified_route');
      expect(published).not.toHaveProperty('routing_config');
      expect(published).not.toHaveProperty('classification_time');
    });
  });

  // ── downstream_entities behavior ──────────────────────────────────────────

  describe('downstream_entities behavior', () => {
    it('bulk events always receive downstream_entities: [] regardless of graph mock', async () => {
      graphMock.mockResolvedValue(['should-not-appear']);
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-de-001');

      // Graph should not be called for bulk
      expect(graphMock).not.toHaveBeenCalled();
      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual([]);
    });

    it('priority events with empty graph result have downstream_entities: []', async () => {
      graphMock.mockResolvedValue([]);
      const event = buildClassifiedEvent({ classified_route: 'priority' });
      await enrich(event, 'req-de-002');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual([]);
    });

    it('priority events receive all entity IDs returned by graph traversal', async () => {
      const ids = ['ent_a', 'ent_b', 'ent_c'];
      graphMock.mockResolvedValue(ids);
      const event = buildClassifiedEvent({ classified_route: 'priority' });
      await enrich(event, 'req-de-003');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual(ids);
    });
  });

  // ── UES validation ─────────────────────────────────────────────────────────

  describe('UES validation', () => {
    it('publishes the normalized event when UES validation passes', async () => {
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-ues-001');

      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.normalized.events');
    });

    it('routes to DLQ when UES validation fails', async () => {
      validatorMock.mockReturnValue({
        valid: false,
        errors: ['/source_category must be equal to one of the allowed values'],
      });
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-ues-002');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.topic).toBe('orqentra.dlq.pipeline');
    });

    it('DLQ payload includes failure_reason UES_VALIDATION_FAILURE', async () => {
      validatorMock.mockReturnValue({
        valid: false,
        errors: ['/source_category must be equal to one of the allowed values'],
      });
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-ues-003');

      const dlqValue = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(dlqValue.failure_reason).toBe('UES_VALIDATION_FAILURE');
      expect(dlqValue.source_event_id).toBe(event.event_id);
    });

    it('DLQ headers include organization_id and failure_reason', async () => {
      validatorMock.mockReturnValue({
        valid: false,
        errors: ['missing required field'],
      });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        organization_id: ORG_2,
      });
      await enrich(event, 'req-ues-004');

      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.headers.organization_id).toBe(ORG_2);
      expect(call.headers.failure_reason).toBe('UES_VALIDATION_FAILURE');
    });
  });

  // ── UES field assembly ─────────────────────────────────────────────────────

  describe('UES field assembly', () => {
    it('maps entities to UES shape — strips resolution_method and similarity', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        entities: [
          {
            canonical_id: 'ent_srv_001',
            type: 'system',
            name: 'App Server 1',
            role: 'affected',
            resolution_method: 'fuzzy',
            similarity: 0.95,
          },
        ],
      });
      await enrich(event, 'req-asm-001');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      const entity = published.entities[0] as unknown as Record<string, unknown>;
      expect(entity.canonical_id).toBe('ent_srv_001');
      expect(entity.type).toBe('system');
      expect(entity.name).toBe('App Server 1');
      expect(entity.role).toBe('affected');
      expect(entity).not.toHaveProperty('resolution_method');
      expect(entity).not.toHaveProperty('similarity');
    });

    it('carries through all required UES identity fields', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-asm-002');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.event_id).toBe(event.event_id);
      expect(published.organization_id).toBe(event.organization_id);
      expect(published.connector_id).toBe(event.connector_id);
      expect(published.source_idempotency_key).toBe(event.source_idempotency_key);
      expect(published.event_time).toBe(event.event_time);
      expect(published.processing_time).toBe(event.processing_time);
    });

    it('uses normalized event_time in published event, not raw input', async () => {
    const event = buildClassifiedEvent({
      classified_route: 'bulk',
      event_time: '2026-01-15T09:59:00.000Z',
    });
    await enrich(event, 'req-norm-001');

    const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
    expect(published.event_time).toBe('2026-01-15T09:59:00.000Z');
  });

  it('carries through classification fields', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        category: 'infrastructure',
        subcategory: 'connectivity',
        preliminary_severity: 'critical',
        ai_tags: ['network_issue', 'escalation_needed'],
      });
      await enrich(event, 'req-asm-003');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.category).toBe('infrastructure');
      expect(published.subcategory).toBe('connectivity');
      expect(published.preliminary_severity).toBe('critical');
      expect(published.ai_tags).toEqual(['network_issue', 'escalation_needed']);
    });

    it('sets correlation_id to null when not provided by upstream', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-asm-004');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.correlation_id).toBeNull();
    });

    it('passes through correlation_id when provided by upstream', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        correlation_id: 'corr-00000000-0000-4000-8000-000000000001',
      });
      await enrich(event, 'req-asm-005');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.correlation_id).toBe('corr-00000000-0000-4000-8000-000000000001');
    });

    it('initializes forecast_model_ids and related_event_ids as empty arrays', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-asm-006');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.forecast_model_ids).toEqual([]);
      expect(published.related_event_ids).toEqual([]);
    });

    it('sets schema_version to "1.0.0" in every normalized event', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await enrich(event, 'req-asm-007');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.schema_version).toBe('1.0.0');
    });
  });
  // ── event_time normalization (Odoo date formats) ───────────────────────────

  describe('event_time normalization', () => {
    it('normalizes Odoo space-separated datetime and does not DLQ', async () => {
      // "2026-01-15 10:00:00" is the most common Odoo format — must NOT DLQ
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        event_time: '2026-01-15 10:00:00',
      });
      await enrich(event, 'req-norm-odoo-001');

      // Published to normalized stream, NOT to DLQ
      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.normalized.events');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.event_time).toBe('2026-01-15T10:00:00.000Z');
    });

    it('normalizes Odoo date-only field and does not DLQ', async () => {
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        event_time: '2026-01-15',
      });
      await enrich(event, 'req-norm-odoo-002');

      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.normalized.events');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.event_time).toBe('2026-01-15T00:00:00.000Z');
    });

    it('falls back to processing_time when event_time is null/missing — does not DLQ', async () => {
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        event_time: '' as unknown as string,
        processing_time: '2026-06-07T10:00:00.000Z',
      });
      await enrich(event, 'req-norm-odoo-003');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.event_time).toBe('2026-06-07T10:00:00.000Z');
    });

    it('adds _event_time_normalization diagnostics to payload for non-RFC-3339 input', async () => {
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        event_time: '2026-01-15 10:00:00',
        payload: { order_id: 'ORD-001' },
      });
      await enrich(event, 'req-norm-odoo-004');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      const payload = published.payload as Record<string, unknown>;
      expect(payload._raw_event_time).toBe('2026-01-15 10:00:00');
      expect(payload._event_time_normalization).toBeDefined();
      const norm = payload._event_time_normalization as Record<string, unknown>;
      expect(norm.parser_used).toBe('yyyy-MM-dd_HH:mm:ss');
      expect(norm.fallback_used).toBe(false);
      expect(norm.original_value).toBe('2026-01-15 10:00:00');
    });

    it('does NOT add normalization diagnostics when event_time is already RFC 3339', async () => {
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        event_time: '2026-06-07T09:59:00.000Z',
        payload: { order_id: 'ORD-001' },
      });
      await enrich(event, 'req-norm-odoo-005');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      const payload = published.payload as Record<string, unknown>;
      expect(payload._raw_event_time).toBeUndefined();
      expect(payload._event_time_normalization).toBeUndefined();
    });

    it('Enrich does not DLQ solely because of Odoo space-separator date format', async () => {
      // This is the key regression test: Odoo default format must NOT cause DLQ
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        event_time: '2026-06-01 09:15:00',
      });
      await enrich(event, 'req-norm-odoo-006');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const call = publishMock.mock.calls[0][0];
      expect(call.topic).toBe('orqentra.normalized.events');
      expect(call.topic).not.toBe('orqentra.dlq.pipeline');
    });
  });

  // ── Source event-type carrier in the final UES (inside payload; no top-level event_type) ──

  describe('source event-type carrier in the final UES', () => {
    it('keeps payload._source_event_type exactly, and adds no top-level event_type', async () => {
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        source_raw: 'Customer: Acme', // a display label - NOT the event type
        payload: { _source_event_type: 'customer_snapshot', order_id: 'ORD-001' },
      });
      await enrich(event, 'req-carrier-1');

      const published = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect((published.payload as Record<string, unknown>)._source_event_type).toBe('customer_snapshot');
      expect(published).not.toHaveProperty('event_type');
    });

    it('keeps the carrier when event-time normalization diagnostics are merged into the payload', async () => {
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        event_time: '2026-01-15 10:00:00', // non-RFC-3339: the payload is rebuilt with diagnostics
        source_raw: 'salesOrders/6f1b8c2e-0d4a-4d4e-9a1c-2b3c4d5e6f70',
        payload: { _source_event_type: 'Sales_Order_Upserted' },
      });
      await enrich(event, 'req-carrier-2');

      const payload = (publishMock.mock.calls[0][0].value as { payload: Record<string, unknown> }).payload;
      expect(payload._event_time_normalization).toBeDefined(); // the merge branch really ran
      expect(payload._source_event_type).toBe('Sales_Order_Upserted');
    });
  });

  // ── The five-header pipeline envelope (contracts/kafka-message-headers.md) ──

  describe('five-header Kafka envelope', () => {
    const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

    it('emits exactly the mandatory five plus this hop’s optional headers, with exact values', async () => {
      const before = Date.now();
      validatorMock.mockReturnValue({ valid: true }); await enrich(buildClassifiedEvent({ classified_route: 'bulk' }), 'req-envelope-1');
      const after = Date.now();
      const opts = publishMock.mock.calls[0][0] as { key: string; value: Record<string, unknown>; headers: Record<string, string> };
      const h = opts.headers;

      expect(Object.keys(h).sort()).toEqual(['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at', 'event_id', 'preliminary_severity', 'classified_route'].sort());
      // The Kafka ENVELOPE version "1" - never "1.0", never the UES body version "1.0.0".
      expect(h.schema_version).toBe('1');
      expect(h.schema_version).not.toBe('1.0');
      expect(h.schema_version).not.toBe('1.0.0');
      expect(h.organization_id).toBe(buildClassifiedEvent().organization_id);
      expect(h.request_id).toBe('req-envelope-1');
      expect(h.service_name).toBe('orqentra-enrich'); // this service, never the previous hop's
      expect(h.produced_at).toMatch(ISO_UTC_MS);
      const produced = Date.parse(h.produced_at);
      expect(produced).toBeGreaterThanOrEqual(before); // minted for THIS publication ...
      expect(produced).toBeLessThanOrEqual(after);     // ... not copied from event, processing or source time
      expect(opts.key).toBe(`${buildClassifiedEvent().organization_id}:${buildClassifiedEvent().connector_id}`);
    });

    it('keeps the envelope out of the message body', async () => {
      validatorMock.mockReturnValue({ valid: true }); await enrich(buildClassifiedEvent({ classified_route: 'bulk' }), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value.schema_version).toBe('1.0.0'); // the UES BODY version, distinct from the envelope's "1"
    });
  });

  // ── Safe refusal at the classified-topic boundary (canonical pipeline DLQ) ──

  describe('structural refusal: value and JSON', () => {
    it('a NULL value is MESSAGE_VALUE_MISSING — never read as {}', async () => {
      await service.handleRecord(kafkaRecord(null, envelopeHeaders(ORG, 'req-1')));
      expectUnverifiedRefusal('MESSAGE_VALUE_MISSING', null);
    });

    it('malformed UTF-8 inside otherwise valid JSON is MESSAGE_NOT_JSON — never replacement characters', async () => {
      const json = Buffer.from(JSON.stringify(buildClassifiedEvent({ source_raw: 'XX' })), 'utf8');
      const at = json.indexOf(Buffer.from('XX'));
      json[at] = 0xc3; json[at + 1] = 0x28; // an invalid two-byte sequence
      await service.handleRecord(kafkaRecord(json, envelopeHeaders(ORG, 'req-1')));
      const dlq = expectUnverifiedRefusal('MESSAGE_NOT_JSON', null);
      expect(JSON.stringify(dlq)).not.toContain('�');
    });

    it.each([
      ['malformed JSON', '{"event_id": "not json'],
      ['an empty value', ''],
    ])('%s is MESSAGE_NOT_JSON, and the text is never copied', async (_label, text) => {
      await service.handleRecord(kafkaRecord(Buffer.from(text, 'utf8'), envelopeHeaders(ORG, 'req-1')));
      const dlq = expectUnverifiedRefusal('MESSAGE_NOT_JSON', null);
      expect(JSON.stringify(dlq)).not.toContain('not json');
    });

    it.each([['a number', '42'], ['a string', '"x"'], ['an array', '[{"event_id":"x"}]']])(
      'a JSON body that is %s is SCHEMA_VALIDATION_FAILED / body',
      async (_label, text) => {
        await service.handleRecord(kafkaRecord(Buffer.from(text, 'utf8'), envelopeHeaders(ORG, 'req-1')));
        expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body');
      },
    );
  });

  describe('structural refusal: ingress body schema and the four approved refinements', () => {
    it.each(CLASSIFIED_EVENT_REQUIRED_FIELDS.map((f) => [f]))('an absent required field %s → body.%s', async (field) => {
      const event = buildClassifiedEvent() as unknown as Record<string, unknown>;
      delete event[field];
      await enrich(event);
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', `body.${field}`);
    });

    it.each<[string, unknown]>([['a number', 42], ['an object', { id: ORG }], ['an array', [ORG]]])(
      'a non-string organization_id (%s) → body.organization_id — never a mismatch',
      async (_label, org) => {
        await enrich(buildClassifiedEvent({ organization_id: org as string }));
        expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.organization_id');
      },
    );

    it.each(['realtime', 'Priority', 'BULK', 1])('classified_route %p → body.classified_route', async (route) => {
      await enrich(buildClassifiedEvent({ classified_route: route as 'bulk' }));
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.classified_route');
    });

    it.each<[string, unknown]>([
      ['a string', 'ent_1'],
      ['an object', { canonical_id: 'x' }],
      ['an array containing null', [null]],
      ['an array containing an array', [['x']]],
      ['an array containing a string', ['ent_1']],
    ])('entities that are %s → body.entities (no poison loop, no throw)', async (_label, entities) => {
      await expect(enrich(buildClassifiedEvent({ entities: entities as ClassifiedEvent['entities'] }))).resolves.toBeUndefined();
      expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.entities');
    });

    it('an empty entities array is accepted', async () => {
      await enrich(buildClassifiedEvent({ entities: [] }));
      expect(normalizedCalls()).toHaveLength(1);
    });

    it.each<[string, unknown]>([['a string', 'CANARY-PAYLOAD'], ['an array', ['CANARY-PAYLOAD']], ['a number', 7]])(
      'a payload that is %s → body.payload — never spread, transformed or published',
      async (_label, payload) => {
        // A non-RFC-3339 event_time is exactly the case that used to spread the payload into an object.
        await enrich(buildClassifiedEvent({ payload, event_time: '2026-01-15 10:00:00' }));
        const dlq = expectUnverifiedRefusal('SCHEMA_VALIDATION_FAILED', 'body.payload');
        expect(JSON.stringify(dlq)).not.toContain('CANARY');
      },
    );
  });

  describe('structural refusal: the five-header envelope', () => {
    it.each(['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at'])(
      'a missing %s header → ENVELOPE_HEADER_MISSING',
      async (name) => {
        await enrich(buildClassifiedEvent(), 'req-1', { [name]: undefined });
        expectUnverifiedRefusal('ENVELOPE_HEADER_MISSING', name);
      },
    );

    it.each<[string, Record<string, unknown>, string, string]>([
      ['schema_version "1.0"', { schema_version: '1.0' }, 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version'],
      ['schema_version "1.0.0" (the UES BODY version)', { schema_version: '1.0.0' }, 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version'],
      ['schema_version "2"', { schema_version: '2' }, 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version'],
      ['an uppercase organization header', { organization_id: ORG.toUpperCase() }, 'ENVELOPE_HEADER_MALFORMED', 'organization_id'],
      ['a repeated organization header', { organization_id: [Buffer.from(ORG), Buffer.from(ORG)] }, 'ENVELOPE_HEADER_MALFORMED', 'organization_id'],
      ['an invalid request id', { request_id: 'bad id, with spaces' }, 'ENVELOPE_HEADER_MALFORMED', 'request_id'],
      ['a 129-character request id', { request_id: 'a'.repeat(129) }, 'ENVELOPE_HEADER_MALFORMED', 'request_id'],
      ['a null request id', { request_id: null }, 'ENVELOPE_HEADER_MALFORMED', 'request_id'],
      ['the wrong producer', { service_name: 'orqentra-resolve' }, 'ENVELOPE_PRODUCER_UNEXPECTED', 'service_name'],
      ['a wrong-case producer', { service_name: 'Orqentra-Classify' }, 'ENVELOPE_PRODUCER_UNEXPECTED', 'service_name'],
      ['produced_at without milliseconds', { produced_at: '2026-09-30T10:00:00Z' }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
      ['produced_at with an offset', { produced_at: '2026-09-30T10:00:00.000+00:00' }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
      ['an impossible produced_at', { produced_at: '2026-02-30T10:00:00.000Z' }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
    ])('%s is refused', async (_label, overrides, reason, header) => {
      await enrich(buildClassifiedEvent(), 'req-1', overrides);
      expectUnverifiedRefusal(reason, header);
    });
  });

  describe('organization authority: header Org A, body Org B', () => {
    it('is ENVELOPE_ORGANIZATION_MISMATCH before ANY graph call (priority route), normalized output or UES assembly; neither side leaks', async () => {
      const warn = jest.spyOn((service as unknown as { logger: { warn: (m: string) => void } }).logger, 'warn');
      await enrich(buildClassifiedEvent({ organization_id: ORG_B, classified_route: 'priority' }), 'req-1', { organization_id: ORG });

      const dlq = expectUnverifiedRefusal('ENVELOPE_ORGANIZATION_MISMATCH', 'organization_id');
      expect(dlq.value.source_request_id).toBe('req-1');
      const logged = warn.mock.calls.map((c) => String(c[0])).join('\n');
      for (const text of [JSON.stringify(dlq), logged]) {
        expect(text).not.toContain(ORG);
        expect(text).not.toContain(ORG_B);
        expect(text).not.toContain('unknown');
      }
    });
  });

  describe('request_id: forwarded verbatim, never minted for an event', () => {
    it.each(['My-Trace.ID:42', '550e8400-e29b-41d4-a716-446655440000', 'a'.repeat(128)])(
      'a canonical request id %p reaches the normalized record unchanged',
      async (id) => {
        await enrich(buildClassifiedEvent(), id);
        expect(normalizedCalls()[0].headers.request_id).toBe(id);
      },
    );

    it('a missing request id is a refusal: the DLQ record mints its OWN id and records no source id', async () => {
      await enrich(buildClassifiedEvent(), 'req-1', { request_id: undefined });
      const dlq = expectUnverifiedRefusal('ENVELOPE_HEADER_MISSING', 'request_id');
      expect(dlq.value.source_request_id).toBeNull();
      expect(dlq.headers.request_id).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
    });

    it('a malformed request id is never copied into the DLQ record', async () => {
      await enrich(buildClassifiedEvent(), 'req-1', { request_id: 'bad id, x' });
      expect(dlqCalls()[0].value.source_request_id).toBeNull();
      expect(JSON.stringify(dlqCalls()[0])).not.toContain('bad id');
    });
  });

  describe('route authority: the body classified_route', () => {
    it('the classified_route HEADER is not an authority: a body "bulk" with a header "priority" skips the graph', async () => {
      await enrich(buildClassifiedEvent({ classified_route: 'bulk' }), 'req-1', { classified_route: 'priority' });
      expect(graphMock).not.toHaveBeenCalled();
      expect(normalizedCalls()[0].headers.classified_route).toBe('bulk');
    });
  });

  describe('graph output is enrich-owned: malformed output and failures are TRANSIENT (throw, never DLQ\'d)', () => {
    it('a graph throw propagates: no DLQ, no normalized output', async () => {
      graphMock.mockRejectedValue(new Error('graph down'));
      await expect(enrich(buildClassifiedEvent({ classified_route: 'priority' }))).rejects.toThrow('graph down');
      expect(publishMock).not.toHaveBeenCalled();
      expect(validatorMock).not.toHaveBeenCalled();
    });

    it.each<[string, unknown]>([
      ['null', null],
      ['undefined', undefined],
      ['an object', { ids: [] }],
      ['a string', 'ent_a'],
      ['an array containing a number', ['ent_a', 1]],
      ['an array containing null', [null]],
      ['an array containing an object', [{ id: 'ent_a' }]],
    ])('a graph result that is %s THROWS — never a UES_VALIDATION_FAILURE, never published', async (_label, result) => {
      graphMock.mockResolvedValue(result);
      await expect(enrich(buildClassifiedEvent({ classified_route: 'priority' }))).rejects.toThrow('Graph traversal returned a malformed result');
      expect(publishMock).not.toHaveBeenCalled();
      expect(validatorMock).not.toHaveBeenCalled();
    });

    it('a bulk record never calls the graph, so a broken graph cannot affect it', async () => {
      graphMock.mockRejectedValue(new Error('graph down'));
      await enrich(buildClassifiedEvent({ classified_route: 'bulk' }));
      expect(normalizedCalls()).toHaveLength(1);
    });
  });

  describe('final UES refusal (canonical, verified organization, closed code)', () => {
    it.each<[string, string[], string]>([
      ['a top-level property path', ['/source_category must be equal to one of the allowed values'], 'ues.source_category'],
      ['a deep path (only the top-level property is named)', ['/entities/0/role must be equal to one of the allowed values'], 'ues.entities'],
      ['a format failure', ['/event_id must match format "uuid"'], 'ues.event_id'],
      ['a root-level failure (no safe property)', ["(root) must have required property 'event_id'"], 'ues'],
      ['an unknown property path', ['/event_type must be string'], 'ues'],
      ['an empty error list', [], 'ues'],
    ])('%s → %s', async (_label, errors, code) => {
      validatorMock.mockReturnValue({ valid: false, errors });
      await enrich(buildClassifiedEvent());
      expect(dlqCalls()[0].value.failure_detail_code).toBe(code);
    });

    it('carries the verified organization and canonical identifiers, awaited, with no normalized output', async () => {
      validatorMock.mockReturnValue({ valid: false, errors: ['/source_category must be equal to one of the allowed values'] });
      await enrich(buildClassifiedEvent(), 'req-u1');

      expect(normalizedCalls()).toHaveLength(0);
      const dlq = dlqCalls()[0];
      expect(conformsToContract(dlq.value)).toBe(true);
      expect(dlq.headers.organization_id).toBe(ORG);
      expect(dlq.value).toMatchObject({
        refused_by: 'orqentra-enrich', failure_reason: 'UES_VALIDATION_FAILURE', failure_detail_code: 'ues.source_category',
        organization_id: ORG, organization_verified: true,
        connector_id: CONNECTOR, source_event_id: EVENT, source_idempotency_key: 'a'.repeat(64),
        source_request_id: 'req-u1', source_key: null,
      });
      expect(dlq.key).toBe(`${SOURCE_TOPIC}:4:${SOURCE_OFFSET}`);
    });

    it('PRIVACY: no payload, source_raw, entity name, graph data, classification, bad identifier or validator text', async () => {
      graphMock.mockResolvedValue(['CANARY-GRAPH']);
      validatorMock.mockReturnValue({ valid: false, errors: ['/event_id must match format "uuid" CANARY-AJV'] });
      const warn = jest.spyOn((service as unknown as { logger: { warn: (m: string) => void } }).logger, 'warn');
      await enrich(buildClassifiedEvent({
        classified_route: 'priority',
        event_id: 'CANARY-BAD-ID',
        source_raw: 'CANARY-RAW',
        payload: { secret: 'CANARY-PAYLOAD' },
        entities: [{ canonical_id: 'e1', type: 'system', name: 'CANARY-ENTITY', role: 'affected', resolution_method: 'exact' }],
        subcategory: 'CANARY-SUBCATEGORY',
        ai_tags: ['CANARY-TAG'],
      }));
      const dlq = dlqCalls()[0];
      expect(dlq.value).toMatchObject({ failure_detail_code: 'ues.event_id', source_event_id: null });
      for (const text of [JSON.stringify(dlq), warn.mock.calls.map((c) => String(c[0])).join('\n')]) {
        expect(text).not.toContain('CANARY');
        expect(text).not.toContain('must match format');
      }
    });
  });

  describe('TRANSIENT failures throw, are never DLQ\'d, and leave the offset to Kafka', () => {
    it.each<['priority' | 'bulk']>([['priority'], ['bulk']])('a normalized publish failure for a %s record propagates and is never DLQ\'d', async (route) => {
      publishMock.mockRejectedValueOnce(new Error('normalized topic unavailable'));
      await expect(enrich(buildClassifiedEvent({ classified_route: route }))).rejects.toThrow('normalized topic unavailable');
      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(publishMock.mock.calls[0][0].topic).toBe(NORMALIZED_TOPIC);
      expect(publishMock.mock.calls[0][0].headers.classified_route).toBe(route);
    });

    it('a DLQ publish failure propagates (the poison is redelivered, never skipped)', async () => {
      publishMock.mockRejectedValueOnce(new Error('dlq unavailable'));
      await expect(service.handleRecord(kafkaRecord(null, envelopeHeaders(ORG, 'req-1')))).rejects.toThrow('dlq unavailable');
    });

    it('a refusal returns only AFTER its DLQ publication resolves (awaited, never fire-and-forget)', async () => {
      let release!: () => void;
      publishMock.mockImplementationOnce(() => new Promise<void>((r) => { release = r; }));
      let settled = false;
      const pending = service.handleRecord(kafkaRecord(null, envelopeHeaders(ORG, 'req-1'))).then(() => { settled = true; });
      await new Promise((r) => setImmediate(r));
      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(settled).toBe(false);
      release();
      await pending;
      expect(settled).toBe(true);
    });
  });
});

// ── End to end with the REAL UES validator: enrich-owned assembly and constants are pinned ─────────

describe('EnrichService with the REAL UesValidatorService (canonical assembly pinned)', () => {
  let service: EnrichService;
  let publish: jest.Mock;

  beforeEach(async () => {
    publish = jest.fn().mockResolvedValue(undefined);
    const module = await Test.createTestingModule({
      providers: [
        EnrichService,
        UesValidatorService,
        { provide: GraphTraversalService, useValue: { getDownstreamEntities: jest.fn().mockResolvedValue(['ent_downstream_1']) } },
        { provide: KafkaProducerService, useValue: { publish } },
      ],
    }).compile();
    module.get(UesValidatorService).onModuleInit();
    service = module.get(EnrichService);
  });

  const run = (event: unknown) =>
    service.handleRecord(kafkaRecord(Buffer.from(JSON.stringify(event)), envelopeHeaders(ORG, 'req-real')));

  it.each<['priority' | 'bulk']>([['priority'], ['bulk']])(
    'a canonical classified %s record assembles, PASSES the real UES validator and is published',
    async (route) => {
      await run(buildClassifiedEvent({ classified_route: route }));
      expect(publish.mock.calls.map((c) => c[0].topic)).toEqual([NORMALIZED_TOPIC]);
      const value = publish.mock.calls[0][0].value as NormalizedEvent;
      expect(value.schema_version).toBe('1.0.0');
      expect(value.business_impact.downstream_entities).toEqual(route === 'priority' ? ['ent_downstream_1'] : []);
    },
  );

  it('a canonical record with a non-RFC-3339 event_time still passes the real validator (diagnostics merged)', async () => {
    await run(buildClassifiedEvent({ event_time: '2026-01-15 10:00:00' }));
    expect(publish.mock.calls[0][0].topic).toBe(NORMALIZED_TOPIC);
  });

  it.each<[string, Partial<ClassifiedEvent>, string]>([
    ['a non-UUID event_id', { event_id: 'not-a-uuid' }, 'ues.event_id'],
    ['a source_category outside the UES enum', { source_category: 'crm' }, 'ues.source_category'],
    ['an entity role outside the UES enum', {
      entities: [{ canonical_id: 'e1', type: 'system', name: 'n', role: 'owner' as 'affected', resolution_method: 'exact' }],
    }, 'ues.entities'],
  ])('a deterministic source-field failure (%s) is UES_VALIDATION_FAILURE / %s', async (_label, overrides, code) => {
    await run(buildClassifiedEvent(overrides));
    expect(publish.mock.calls).toHaveLength(1);
    const dlq = publish.mock.calls[0][0];
    expect(dlq.topic).toBe(DLQ_TOPIC);
    expect(conformsToContract(dlq.value)).toBe(true);
    expect(dlq.value).toMatchObject({ failure_reason: 'UES_VALIDATION_FAILURE', failure_detail_code: code, organization_verified: true });
  });
});

// ── UesValidatorService integration ───────────────────────────────────────────

describe('UesValidatorService (schema integration)', () => {
  let validator: UesValidatorService;

  beforeEach(async () => {
    const module: TestingModule = await Test.createTestingModule({
      providers: [UesValidatorService],
    }).compile();

    validator = module.get<UesValidatorService>(UesValidatorService);
    validator.onModuleInit();
  });

  function buildValidNormalizedEvent(): NormalizedEvent {
    return {
      event_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d479',
      schema_version: '1.0.0',
      raw_event_id: null,
      correlation_id: null,
      source_idempotency_key: 'a'.repeat(64),
      organization_id: 'org-test-001',
      event_time: '2026-06-07T09:59:00.000Z',
      processing_time: '2026-06-07T10:00:00.000Z',
      arrival_lag_sec: 60,
      is_late_arrival: false,
      source_system: 'SAP',
      source_raw: 'order_created',
      source_category: 'erp',
      connector_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d480',
      department: 'production',
      location: 'warehouse_a',
      category: 'operational',
      subcategory: 'logistics',
      preliminary_severity: 'info',
      final_severity: null,
      severity_score: null,
      entities: [
        {
          type: 'equipment',
          canonical_id: 'ent_machine_003',
          name: 'Machine 3',
          role: 'affected',
        },
      ],
      entity_resolution_status: 'resolved',
      payload: { order_id: 'ORD-001', amount: 9500 },
      business_impact: {
        affected_services: [],
        downstream_entities: [],
        estimated_cost_usd: null,
        sla_breach_risk: false,
        customers_at_risk: [],
      },
      related_event_ids: [],
      parent_event_id: null,
      causal_chain_id: null,
      ai_tags: [],
      anomaly_score: null,
      embedding_stored: false,
      embedding_decided_at: null,
      embedding_score_at_decision: null,
      forecast_model_ids: [],
      resolution: {
        status: 'open',
        assigned_to: null,
        resolved_at: null,
        resolution: null,
        time_to_detect_sec: null,
        time_to_resolve_sec: null,
      },
    };
  }

  it('accepts a fully valid UES event', () => {
    const result = validator.check(buildValidNormalizedEvent());
    expect(result.valid).toBe(true);
  });

  it('accepts a priority event with downstream_entities populated', () => {
    const event = {
      ...buildValidNormalizedEvent(),
      preliminary_severity: 'critical',
      business_impact: {
        affected_services: ['Line 2 output'],
        downstream_entities: ['ent_erp_warehouse', 'ent_order_fulfillment'],
        estimated_cost_usd: null,
        sla_breach_risk: true,
        customers_at_risk: [],
      },
    };
    const result = validator.check(event);
    expect(result.valid).toBe(true);
  });

  it('rejects an event missing the required event_id field', () => {
    const event = buildValidNormalizedEvent() as Partial<NormalizedEvent>;
    delete event.event_id;
    const result = validator.check(event);
    expect(result.valid).toBe(false);
    if (!result.valid) {
      expect(result.errors.some((e) => e.includes('event_id'))).toBe(true);
    }
  });

  it('rejects an event with an invalid source_category enum value', () => {
    const event = { ...buildValidNormalizedEvent(), source_category: 'business_system' };
    const result = validator.check(event);
    expect(result.valid).toBe(false);
  });

  it('accepts source_category: "erp" — ERP connectors (e.g. Odoo, SAP) must pass UES validation', () => {
    const event = { ...buildValidNormalizedEvent(), source_category: 'erp' };
    const result = validator.check(event);
    expect(result.valid).toBe(true);
  });

  it('rejects an event with additional top-level properties not in UES', () => {
    const event = {
      ...buildValidNormalizedEvent(),
      classified_route: 'bulk',
    };
    const result = validator.check(event);
    expect(result.valid).toBe(false);
    if (!result.valid) {
      expect(result.errors.some((e) => e.includes('classified_route'))).toBe(true);
    }
  });

  it('rejects an event missing required entities field', () => {
    const event = buildValidNormalizedEvent() as Partial<NormalizedEvent>;
    delete event.entities;
    const result = validator.check(event);
    expect(result.valid).toBe(false);
  });

  it('rejects an event missing required payload field', () => {
    const event = buildValidNormalizedEvent() as Partial<NormalizedEvent>;
    delete event.payload;
    const result = validator.check(event);
    expect(result.valid).toBe(false);
  });

  // ── event_time format validation ────────────────────────────────────────────

  it('rejects event_time in Odoo space-separated format (non-RFC-3339)', () => {
    // This test documents that the raw Odoo format fails UES validation —
    // confirming that normalization in the connector/Enrich is required.
    const event = { ...buildValidNormalizedEvent(), event_time: '2026-01-15 10:00:00' };
    const result = validator.check(event);
    expect(result.valid).toBe(false);
    if (!result.valid) {
      expect(result.errors.some((e) => e.includes('event_time'))).toBe(true);
    }
  });

  it('accepts normalized ISO 8601 UTC from Odoo space-separated input', () => {
    // After normalization: "2026-01-15 10:00:00" → "2026-01-15T10:00:00.000Z"
    const event = { ...buildValidNormalizedEvent(), event_time: '2026-01-15T10:00:00.000Z' };
    const result = validator.check(event);
    expect(result.valid).toBe(true);
  });

  it('accepts normalized ISO 8601 from Odoo date-only input', () => {
    // "2026-01-15" → "2026-01-15T00:00:00.000Z"
    const event = { ...buildValidNormalizedEvent(), event_time: '2026-01-15T00:00:00.000Z' };
    const result = validator.check(event);
    expect(result.valid).toBe(true);
  });

  it('accepts normalized ISO 8601 after offset conversion', () => {
    // "2026-01-15T12:00:00+02:00" → "2026-01-15T10:00:00.000Z"
    const event = { ...buildValidNormalizedEvent(), event_time: '2026-01-15T10:00:00.000Z' };
    const result = validator.check(event);
    expect(result.valid).toBe(true);
  });

  it('payload with _event_time_normalization diagnostics is accepted by UES validator', () => {
    // Enrich adds these diagnostics to payload; payload is "type: object" (no additionalProperties restriction)
    const event = {
      ...buildValidNormalizedEvent(),
      event_time: '2026-01-15T10:00:00.000Z',
      payload: {
        order_id: 'ORD-001',
        _raw_event_time: '2026-01-15 10:00:00',
        _event_time_normalization: {
          original_value: '2026-01-15 10:00:00',
          normalized_value: '2026-01-15T10:00:00.000Z',
          assumed_timezone: 'UTC',
          parser_used: 'yyyy-MM-dd_HH:mm:ss',
          fallback_used: false,
        },
      },
    };
    const result = validator.check(event);
    expect(result.valid).toBe(true);
  });

  // ── Taxonomy contract: all ClassificationService categories must be UES-valid ──

  describe('taxonomy contract — ClassificationService categories vs UES schema', () => {
    // This is the canonical list from orqentra-classify/src/rules/classification-rule.interface.ts EventCategory.
    // If a category is added there, it must also be added to the UES schema enum AND this test must pass.
    const ALL_CLASSIFIER_CATEGORIES = [
      'operational',
      'infrastructure',
      'communication',
      'workforce',
      'financial',
      'customer',
      'security',
      'system',
      'commercial',
      'master_data',
      'finance',
      'productivity',
      'inventory',
      'procurement',
      'manufacturing',
      'projects',
      'service',
    ] as const;

    it.each(ALL_CLASSIFIER_CATEGORIES)(
      'accepts category "%s" — every ClassificationService category must pass UES validation',
      (category) => {
        const event = { ...buildValidNormalizedEvent(), category };
        const result = validator.check(event);
        expect(result.valid).toBe(true);
      },
    );

    it('rejects truly invalid category values not in the Orqentra taxonomy', () => {
      for (const invalid of ['revenue', 'hr', 'sales', 'business', 'erp', 'unknown', 'uncategorized']) {
        const event = { ...buildValidNormalizedEvent(), category: invalid };
        const result = validator.check(event);
        expect(result.valid).toBe(false);
      }
    });

    it('accepts preliminary_severity "resolved" — used by system.recovery.resolved rule', () => {
      const event = { ...buildValidNormalizedEvent(), preliminary_severity: 'resolved' };
      const result = validator.check(event);
      expect(result.valid).toBe(true);
    });
  });

  // ── ERP / Odoo taxonomy ────────────────────────────────────────────────────

  describe('ERP / Odoo taxonomy', () => {
    it('accepts commercial/sales — Odoo sale.order events must NOT be DLQd', () => {
      const event = {
        ...buildValidNormalizedEvent(),
        source_system: 'odoo',
        source_category: 'erp',
        category: 'commercial',
        subcategory: 'sales',
        payload: { _source_record_model: 'sale.order', _source_record_id: 42 },
      };
      const result = validator.check(event);
      expect(result.valid).toBe(true);
    });

    it('accepts commercial/sales_line — Odoo sale.order.line events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'commercial', subcategory: 'sales_line' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts commercial/crm — Odoo crm.lead events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'commercial', subcategory: 'crm' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts commercial/pos — Odoo pos.order events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'commercial', subcategory: 'pos' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts finance/invoice — Odoo account.move events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'finance', subcategory: 'invoice' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts finance/payment — Odoo account.payment events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'finance', subcategory: 'payment' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts finance/journal_line — Odoo account.move.line events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'finance', subcategory: 'journal_line' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts master_data/partner — Odoo res.partner events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'master_data', subcategory: 'partner' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts master_data/product — Odoo product.template events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'master_data', subcategory: 'product' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts inventory/picking — Odoo stock.picking events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'inventory', subcategory: 'picking' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts inventory/stock_move — Odoo stock.move events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'inventory', subcategory: 'stock_move' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts procurement/purchase — Odoo purchase.order events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'procurement', subcategory: 'purchase' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts manufacturing/production — Odoo mrp.production events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'manufacturing', subcategory: 'production' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts projects/task — Odoo project.task events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'projects', subcategory: 'task' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts service/ticket — Odoo helpdesk.ticket events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'service', subcategory: 'ticket' };
      expect(validator.check(event).valid).toBe(true);
    });

    it('accepts productivity/activity — Odoo mail.activity events', () => {
      const event = { ...buildValidNormalizedEvent(), category: 'productivity', subcategory: 'activity' };
      expect(validator.check(event).valid).toBe(true);
    });
  });

  // ── SaaS multi-tenant isolation ───────────────────────────────────────────

  describe('SaaS multi-tenant isolation', () => {
    it('Tenant A with Odoo Sales emits commercial/sales and passes UES validation', () => {
      const event = {
        ...buildValidNormalizedEvent(),
        organization_id: 'org-tenant-a-00000000-0000-4000-8000-aaaaaaaaaaaa',
        connector_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d481',
        category: 'commercial',
        subcategory: 'sales',
      };
      expect(validator.check(event).valid).toBe(true);
    });

    it('Tenant B with Odoo Sales emits commercial/sales and passes UES validation independently', () => {
      const event = {
        ...buildValidNormalizedEvent(),
        organization_id: 'org-tenant-b-00000000-0000-4000-8000-bbbbbbbbbbbb',
        connector_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d482',
        category: 'commercial',
        subcategory: 'sales',
      };
      expect(validator.check(event).valid).toBe(true);
    });

    it('two tenants using the same connector_type produce events with different organization_id values', () => {
      const eventA = {
        ...buildValidNormalizedEvent(),
        organization_id: 'org-tenant-a-00000000-0000-4000-8000-aaaaaaaaaaaa',
        connector_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d481',
      };
      const eventB = {
        ...buildValidNormalizedEvent(),
        organization_id: 'org-tenant-b-00000000-0000-4000-8000-bbbbbbbbbbbb',
        connector_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d482',
      };
      expect(eventA.organization_id).not.toBe(eventB.organization_id);
      expect(eventA.connector_id).not.toBe(eventB.connector_id);
      expect(validator.check(eventA).valid).toBe(true);
      expect(validator.check(eventB).valid).toBe(true);
    });

    it('same Odoo record_id in two tenants produces events with distinct organization_id', () => {
      const sharedRecordId = 42;
      const eventA = {
        ...buildValidNormalizedEvent(),
        organization_id: 'org-tenant-a-00000000-0000-4000-8000-aaaaaaaaaaaa',
        connector_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d481',
        category: 'commercial',
        subcategory: 'sales',
        payload: { _source_record_model: 'sale.order', _source_record_id: sharedRecordId },
      };
      const eventB = {
        ...buildValidNormalizedEvent(),
        organization_id: 'org-tenant-b-00000000-0000-4000-8000-bbbbbbbbbbbb',
        connector_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d482',
        category: 'commercial',
        subcategory: 'sales',
        payload: { _source_record_model: 'sale.order', _source_record_id: sharedRecordId },
      };
      expect(eventA.organization_id).not.toBe(eventB.organization_id);
      expect(validator.check(eventA).valid).toBe(true);
      expect(validator.check(eventB).valid).toBe(true);
    });

    it('category validation is global — commercial/sales is valid for any organization_id', () => {
      const orgIds = [
        'org-tenant-a-00000000-0000-4000-8000-aaaaaaaaaaaa',
        'org-tenant-b-00000000-0000-4000-8000-bbbbbbbbbbbb',
        '00000000-0000-0000-0000-000000000001',
      ];
      for (const organization_id of orgIds) {
        const event = { ...buildValidNormalizedEvent(), organization_id, category: 'commercial', subcategory: 'sales' };
        expect(validator.check(event).valid).toBe(true);
      }
    });

    it('Tenant without Sales module does not affect global schema — commercial/sales stays valid', () => {
      // A tenant that never sends sale.order events does not remove commercial/sales from the schema.
      // The global taxonomy always supports the full Orqentra category set.
      // Tenant-specific discovery controls which models are active, not which categories are valid.
      const event = {
        ...buildValidNormalizedEvent(),
        organization_id: 'org-no-sales-module-00000000-0000-4000-8000-cccccccccccc',
        connector_id: 'f47ac10b-58cc-4372-a567-0e02b2c3d483',
        category: 'commercial',
        subcategory: 'sales',
      };
      expect(validator.check(event).valid).toBe(true);
    });
  });
});
