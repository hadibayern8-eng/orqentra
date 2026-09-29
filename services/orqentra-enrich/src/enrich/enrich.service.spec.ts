import 'reflect-metadata';
import { Test, TestingModule } from '@nestjs/testing';
import { EnrichService } from './enrich.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { GraphTraversalService } from './graph/graph-traversal.service';
import { UesValidatorService } from './ues/ues-validator.service';
import { ClassifiedEvent } from './interfaces/classified-event.interface';
import { NormalizedEvent } from './interfaces/normalized-event.interface';

// ── Fixtures ──────────────────────────────────────────────────────────────────

function buildClassifiedEvent(overrides: Partial<ClassifiedEvent> = {}): ClassifiedEvent {
  return {
    event_id: 'evt-00000000-0000-4000-8000-000000000001',
    source_idempotency_key: 'a'.repeat(64),
    processing_time: '2026-06-07T10:00:00.000Z',
    arrival_lag_sec: 60,
    is_late_arrival: false,
    validation_time: '2026-06-07T10:00:00.100Z',
    resolution_time: '2026-06-07T10:00:00.200Z',
    organization_id: 'org-test-001',
    connector_id: 'conn-00000000-0000-4000-8000-000000000099',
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

  describe('input schema guard', () => {
    it('skips null input without publishing', async () => {
      await service.enrich(null, 'req-001');
      expect(publishMock).not.toHaveBeenCalled();
    });

    it('skips non-object input without publishing', async () => {
      await service.enrich('not-an-object', 'req-001');
      expect(publishMock).not.toHaveBeenCalled();
    });

    it('skips events with missing required fields', async () => {
      await service.enrich({ event_id: 'x' }, 'req-001');
      expect(publishMock).not.toHaveBeenCalled();
    });
  });

  // ── Bulk lane enrichment ───────────────────────────────────────────────────

  describe('bulk lane enrichment (classified_route = "bulk")', () => {
    it('publishes to orqentra.normalized.events for bulk events', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-bulk-001');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.topic).toBe('orqentra.normalized.events');
    });

    it('skips graph traversal for bulk events', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-bulk-002');

      expect(graphMock).not.toHaveBeenCalled();
    });

    it('sets downstream_entities to [] for bulk events', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-bulk-003');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual([]);
    });

    it('strips pipeline-internal fields from the normalized event', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-bulk-004');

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
      await service.enrich(event, 'req-bulk-005');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.anomaly_score).toBeNull();
      expect(published.final_severity).toBeNull();
      expect(published.severity_score).toBeNull();
      expect(published.embedding_stored).toBe(false);
      expect(published.resolution.status).toBe('open');
    });

    it('passes organization_id in Kafka headers for bulk events', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk', organization_id: 'org-abc' });
      await service.enrich(event, 'req-bulk-006');

      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.headers.organization_id).toBe('org-abc');
      expect(call.headers.schema_version).toBe('1');
      expect(call.headers.classified_route).toBe('bulk');
    });

    it('uses organization_id:connector_id as the Kafka partition key', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        organization_id: 'org-xyz',
        connector_id: 'conn-123',
      });
      await service.enrich(event, 'req-bulk-007');

      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.key).toBe('org-xyz:conn-123');
    });
  });

  // ── Priority lane enrichment ───────────────────────────────────────────────

  describe('priority lane enrichment (classified_route = "priority")', () => {
    it('publishes to orqentra.normalized.events for priority events', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'critical',
      });
      await service.enrich(event, 'req-prio-001');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.topic).toBe('orqentra.normalized.events');
    });

    it('calls graph traversal for priority events', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'critical',
      });
      await service.enrich(event, 'req-prio-002');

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
      await service.enrich(event, 'req-prio-003');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual(downstreamIds);
    });

    it('passes classified_route = "priority" in Kafka headers', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'warning',
      });
      await service.enrich(event, 'req-prio-004');

      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.headers.classified_route).toBe('priority');
    });

    it('strips pipeline-internal fields from priority normalized events', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'priority',
        preliminary_severity: 'critical',
      });
      await service.enrich(event, 'req-prio-005');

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
      await service.enrich(event, 'req-de-001');

      // Graph should not be called for bulk
      expect(graphMock).not.toHaveBeenCalled();
      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual([]);
    });

    it('priority events with empty graph result have downstream_entities: []', async () => {
      graphMock.mockResolvedValue([]);
      const event = buildClassifiedEvent({ classified_route: 'priority' });
      await service.enrich(event, 'req-de-002');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual([]);
    });

    it('priority events receive all entity IDs returned by graph traversal', async () => {
      const ids = ['ent_a', 'ent_b', 'ent_c'];
      graphMock.mockResolvedValue(ids);
      const event = buildClassifiedEvent({ classified_route: 'priority' });
      await service.enrich(event, 'req-de-003');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.business_impact.downstream_entities).toEqual(ids);
    });
  });

  // ── UES validation ─────────────────────────────────────────────────────────

  describe('UES validation', () => {
    it('publishes the normalized event when UES validation passes', async () => {
      validatorMock.mockReturnValue({ valid: true });
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-ues-001');

      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.normalized.events');
    });

    it('routes to DLQ when UES validation fails', async () => {
      validatorMock.mockReturnValue({
        valid: false,
        errors: ['/source_category must be equal to one of the allowed values'],
      });
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-ues-002');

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
      await service.enrich(event, 'req-ues-003');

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
        organization_id: 'org-dlq-test',
      });
      await service.enrich(event, 'req-ues-004');

      const call = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(call.headers.organization_id).toBe('org-dlq-test');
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
      await service.enrich(event, 'req-asm-001');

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
      await service.enrich(event, 'req-asm-002');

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
    await service.enrich(event, 'req-norm-001');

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
      await service.enrich(event, 'req-asm-003');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.category).toBe('infrastructure');
      expect(published.subcategory).toBe('connectivity');
      expect(published.preliminary_severity).toBe('critical');
      expect(published.ai_tags).toEqual(['network_issue', 'escalation_needed']);
    });

    it('sets correlation_id to null when not provided by upstream', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-asm-004');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.correlation_id).toBeNull();
    });

    it('passes through correlation_id when provided by upstream', async () => {
      const event = buildClassifiedEvent({
        classified_route: 'bulk',
        correlation_id: 'corr-00000000-0000-4000-8000-000000000001',
      });
      await service.enrich(event, 'req-asm-005');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.correlation_id).toBe('corr-00000000-0000-4000-8000-000000000001');
    });

    it('initializes forecast_model_ids and related_event_ids as empty arrays', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-asm-006');

      const published = publishMock.mock.calls[0][0].value as NormalizedEvent;
      expect(published.forecast_model_ids).toEqual([]);
      expect(published.related_event_ids).toEqual([]);
    });

    it('sets schema_version to "1.0.0" in every normalized event', async () => {
      const event = buildClassifiedEvent({ classified_route: 'bulk' });
      await service.enrich(event, 'req-asm-007');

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
      await service.enrich(event, 'req-norm-odoo-001');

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
      await service.enrich(event, 'req-norm-odoo-002');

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
      await service.enrich(event, 'req-norm-odoo-003');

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
      await service.enrich(event, 'req-norm-odoo-004');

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
      await service.enrich(event, 'req-norm-odoo-005');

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
      await service.enrich(event, 'req-norm-odoo-006');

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
      await service.enrich(event, 'req-carrier-1');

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
      await service.enrich(event, 'req-carrier-2');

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
      validatorMock.mockReturnValue({ valid: true }); await service.enrich(buildClassifiedEvent({ classified_route: 'bulk' }), 'req-envelope-1');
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
      validatorMock.mockReturnValue({ valid: true }); await service.enrich(buildClassifiedEvent({ classified_route: 'bulk' }), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value.schema_version).toBe('1.0.0'); // the UES BODY version, distinct from the envelope's "1"
    });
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
