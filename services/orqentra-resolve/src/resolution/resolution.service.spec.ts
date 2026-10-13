import 'reflect-metadata';
import { Logger } from '@nestjs/common';
import { Test, TestingModule } from '@nestjs/testing';
import type { IHeaders } from 'kafkajs';
import { ResolutionService, ValidatedKafkaRecord } from './resolution.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { EntityRegistryService, EntityLookupResult } from '../entity/entity-registry.service';
import { RoutingConfigService, RoutingConfig } from '../routing/routing-config.service';
import { GraphRoutingError } from '../routing/graph-route';
import { ValidatedEvent } from './interfaces/validated-event.interface';
import { ValidatedEnvelope } from './validated-envelope';

// ── Fixtures ──────────────────────────────────────────────────────────────────

function buildValidatedEvent(overrides: Partial<ValidatedEvent> = {}): ValidatedEvent {
  return {
    event_id: 'evt-00000000-0000-4000-8000-000000000001',
    source_idempotency_key: 'a'.repeat(64),
    processing_time: '2026-06-07T10:00:00.000Z',
    arrival_lag_sec: 60,
    is_late_arrival: false,
    validation_time: '2026-06-07T10:00:00.100Z',
    organization_id: 'org-test-001',
    connector_id: 'conn-erp-001',
    event_time: '2026-06-07T09:59:00.000Z',
    source_category: 'erp',
    source_system: 'sap',
    source_raw: 'order_created',
    payload: { order_id: 'ORD-001', amount: 9500 },
    ...overrides,
  };
}

/** Captures everything the service logs, so a test can prove what never reaches a log line. */
function captureLogs() {
  const lines: string[] = [];
  const spies = (['log', 'warn', 'error', 'debug', 'verbose'] as const).map((m) =>
    jest.spyOn(Logger.prototype, m).mockImplementation((...args: unknown[]) => {
      lines.push(args.map((a) => (typeof a === 'string' ? a : JSON.stringify(a))).join(' '));
    }),
  );
  return { text: () => lines.join('\n'), restore: () => spies.forEach((s) => s.mockRestore()) };
}

const DEFAULT_ROUTING: RoutingConfig = {
  graph_engine: 'age',
  kafka_topic_mode: 'bulk',
};

// ── Test suite ────────────────────────────────────────────────────────────────

describe('ResolutionService', () => {
  let service: ResolutionService;
  let publishMock: jest.Mock;
  let entityLookupMock: jest.Mock;
  let routingLookupMock: jest.Mock;

  beforeEach(async () => {
    publishMock = jest.fn().mockResolvedValue(undefined);
    entityLookupMock = jest.fn().mockResolvedValue(null); // default: no match
    routingLookupMock = jest.fn().mockResolvedValue(DEFAULT_ROUTING);

    const module: TestingModule = await Test.createTestingModule({
      providers: [
        ResolutionService,
        { provide: KafkaProducerService, useValue: { publish: publishMock } },
        { provide: EntityRegistryService, useValue: { lookup: entityLookupMock } },
        { provide: RoutingConfigService, useValue: { lookup: routingLookupMock } },
      ],
    }).compile();

    service = module.get<ResolutionService>(ResolutionService);
  });

  afterEach(() => jest.clearAllMocks());

  // The body stage runs on an ALREADY-VERIFIED envelope (see validated-envelope.spec.ts and the structural tests
  // below). Its header organization is the body's own, so these tests exercise body behaviour unchanged.
  const SOURCE = { topic: 'orqentra.pipeline.validated', partition: 0, offset: '42' };
  const envelopeFor = (raw: unknown, requestId: string): ValidatedEnvelope => {
    const org = (raw as { organization_id?: unknown } | null)?.organization_id;
    return {
      schemaVersion: '1',
      organizationId: typeof org === 'string' ? org : 'org-test-001',
      requestId,
      serviceName: 'orqentra-validate',
      producedAt: '2026-06-07T10:00:00.000Z',
    };
  };
  const resolveBody = (raw: unknown, requestId: string) => service.resolve(raw, envelopeFor(raw, requestId), SOURCE);

  // ── Exact entity match ────────────────────────────────────────────────────

  describe('exact entity match', () => {
    beforeEach(() => {
      entityLookupMock.mockResolvedValue({
        canonical_id: 'ent_machine_003',
        type: 'equipment',
        name: 'Machine 3',
        method: 'exact',
      } satisfies EntityLookupResult);
    });

    it('publishes to the resolved topic', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.resolved');
    });

    it('sets entity_resolution_status to "resolved"', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).entity_resolution_status).toBe('resolved');
    });

    it('sets resolution_method to "exact" on the entity', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities).toHaveLength(1);
      expect(entities[0].resolution_method).toBe('exact');
      expect(entities[0].canonical_id).toBe('ent_machine_003');
    });

    it('includes entity_resolution_status in Kafka headers', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.entity_resolution_status).toBe('resolved');
    });

    it('attaches resolution_time as a valid ISO timestamp', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const ts: string = (opts.value as any).resolution_time;
      expect(new Date(ts).toISOString()).toBe(ts);
    });

    it('attaches routing_config to the resolved event', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).routing_config).toEqual(DEFAULT_ROUTING);
    });

    it('preserves all ValidatedEvent fields in the resolved event', async () => {
      const event = buildValidatedEvent({ organization_id: 'org-abc', connector_id: 'conn-xyz' });
      await resolveBody(event, 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).organization_id).toBe('org-abc');
      expect((opts.value as any).connector_id).toBe('conn-xyz');
      expect((opts.value as any).is_late_arrival).toBe(false);
      expect((opts.value as any).validation_time).toBe('2026-06-07T10:00:00.100Z');
    });
  });

  // ── Unresolved entity (fuzzy match in merge-proposal range) ──────────────

  describe('unresolved entity (fuzzy similarity 0.75–0.92)', () => {
    beforeEach(() => {
      entityLookupMock.mockResolvedValue({
        canonical_id: 'ent_machine_002',
        type: 'equipment',
        name: 'Machine 2',
        method: 'fuzzy',
        similarity: 0.85,
      } satisfies EntityLookupResult);
    });

    it('sets entity_resolution_status to "unresolved"', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).entity_resolution_status).toBe('unresolved');
    });

    it('sets resolution_method to "fuzzy" on the entity', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities[0].resolution_method).toBe('fuzzy');
      expect(entities[0].similarity).toBe(0.85);
    });

    it('still publishes to the resolved topic (not silently dropped)', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.resolved');
    });

    it('treats similarity >= 0.92 as "resolved" (auto-link boundary)', async () => {
      entityLookupMock.mockResolvedValue({
        canonical_id: 'ent_machine_002',
        type: 'equipment',
        name: 'Machine 2',
        method: 'fuzzy',
        similarity: 0.95,
      } satisfies EntityLookupResult);

      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).entity_resolution_status).toBe('resolved');
    });

    it('treats similarity exactly at 0.92 as "resolved"', async () => {
      entityLookupMock.mockResolvedValue({
        canonical_id: 'ent_machine_002',
        type: 'equipment',
        name: 'Machine 2',
        method: 'fuzzy',
        similarity: 0.92,
      } satisfies EntityLookupResult);

      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).entity_resolution_status).toBe('resolved');
    });
  });

  // ── New entity proposal (no match found) ─────────────────────────────────

  describe('new entity proposal (no match found)', () => {
    beforeEach(() => {
      entityLookupMock.mockResolvedValue(null); // no result at any similarity
    });

    it('sets entity_resolution_status to "new"', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).entity_resolution_status).toBe('new');
    });

    it('sets resolution_method to "proposed" on the entity', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities).toHaveLength(1);
      expect(entities[0].resolution_method).toBe('proposed');
    });

    it('assigns a proposed canonical_id containing "proposed"', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities[0].canonical_id).toMatch(/^ent_proposed_/);
    });

    it('uses source_raw as the proposed entity name', async () => {
      await resolveBody(buildValidatedEvent({ source_raw: 'shipment_delayed' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities[0].name).toBe('shipment_delayed');
    });

    it('still publishes to the resolved topic', async () => {
      await resolveBody(buildValidatedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.resolved');
    });
  });

  // ── Organization isolation ────────────────────────────────────────────────

  describe('organization isolation', () => {
    it('passes organization_id to entity registry lookup', async () => {
      await resolveBody(
        buildValidatedEvent({ organization_id: 'org-acme' }),
        'req-1',
      );

      expect(entityLookupMock).toHaveBeenCalledWith(
        'org-acme',
        expect.any(String),
        expect.any(String),
      );
    });

    it('passes organization_id to routing config lookup', async () => {
      await resolveBody(
        buildValidatedEvent({ organization_id: 'org-acme' }),
        'req-1',
      );

      expect(routingLookupMock).toHaveBeenCalledWith('org-acme');
    });

    it('scopes entity lookup to the event organization — org-A event does not use org-B lookup', async () => {
      const orgAResult: EntityLookupResult = {
        canonical_id: 'ent_org_a_machine',
        type: 'equipment',
        name: 'Org A Machine',
        method: 'exact',
      };
      const orgBResult: EntityLookupResult = {
        canonical_id: 'ent_org_b_machine',
        type: 'equipment',
        name: 'Org B Machine',
        method: 'exact',
      };

      // Simulate per-org isolation: lookup returns different results per org
      entityLookupMock.mockImplementation(
        (orgId: string) => Promise.resolve(orgId === 'org-A' ? orgAResult : orgBResult),
      );

      await resolveBody(buildValidatedEvent({ organization_id: 'org-A' }), 'req-1');
      const optsA: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entitiesA = (optsA.value as any).entities as any[];
      expect(entitiesA[0].canonical_id).toBe('ent_org_a_machine');

      publishMock.mockClear();

      await resolveBody(buildValidatedEvent({ organization_id: 'org-B' }), 'req-2');
      const optsB: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entitiesB = (optsB.value as any).entities as any[];
      expect(entitiesB[0].canonical_id).toBe('ent_org_b_machine');
    });

    it('includes organization_id in Kafka headers of the resolved event', async () => {
      await resolveBody(
        buildValidatedEvent({ organization_id: 'org-isolated-test' }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.organization_id).toBe('org-isolated-test');
    });

    it('uses org_id:connector_id as the Kafka partition key', async () => {
      await resolveBody(
        buildValidatedEvent({ organization_id: 'org-X', connector_id: 'conn-Y' }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.key).toBe('org-X:conn-Y');
    });

    it('refuses a schema failure to the DLQ — never the resolved topic — before any lookup', async () => {
      await resolveBody({ not: 'a valid event' }, 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.dlq.pipeline');
      expect(entityLookupMock).not.toHaveBeenCalled();
      expect(routingLookupMock).not.toHaveBeenCalled();
    });
  });

  // ── Source event-type carrier preservation (resolve never reads or rewrites it) ──

  describe('source event-type carrier preservation', () => {
    it('carries payload._source_event_type through resolution unchanged, independent of source_raw', async () => {
      const event = buildValidatedEvent({
        source_raw: 'Customer: Acme', // a display label - NOT the event type
        payload: { _source_event_type: 'customer_snapshot', _source_record_model: 'res.partner' },
      });
      await resolveBody(event, 'req-1');

      const published = publishMock.mock.calls[0][0].value as { payload: Record<string, unknown> };
      expect(published.payload._source_event_type).toBe('customer_snapshot');
      expect(published.payload).toEqual(event.payload);
    });

    it('preserves the carrier verbatim, casing included', async () => {
      await resolveBody(buildValidatedEvent({ source_raw: 'salesOrders/6f1b8c2e-0d4a-4d4e-9a1c-2b3c4d5e6f70', payload: { _source_event_type: 'Sales_Order_Upserted' } }), 'req-1');
      const published = publishMock.mock.calls[0][0].value as { payload: Record<string, unknown> };
      expect(published.payload._source_event_type).toBe('Sales_Order_Upserted');
    });
  });

  // ── The five-header pipeline envelope (contracts/kafka-message-headers.md) ──

  describe('five-header Kafka envelope', () => {
    const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

    it('emits exactly the mandatory five plus this hop’s optional headers, with exact values', async () => {
      const before = Date.now();
      await resolveBody(buildValidatedEvent(), 'req-envelope-1');
      const after = Date.now();
      const opts = publishMock.mock.calls[0][0] as { key: string; value: Record<string, unknown>; headers: Record<string, string> };
      const h = opts.headers;

      expect(Object.keys(h).sort()).toEqual(['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at', 'event_id', 'entity_resolution_status'].sort());
      // The Kafka ENVELOPE version "1" - never "1.0", never the UES body version "1.0.0".
      expect(h.schema_version).toBe('1');
      expect(h.schema_version).not.toBe('1.0');
      expect(h.schema_version).not.toBe('1.0.0');
      expect(h.organization_id).toBe(buildValidatedEvent().organization_id);
      expect(h.request_id).toBe('req-envelope-1');
      expect(h.service_name).toBe('orqentra-resolve'); // this service, never the previous hop's
      expect(h.produced_at).toMatch(ISO_UTC_MS);
      const produced = Date.parse(h.produced_at);
      expect(produced).toBeGreaterThanOrEqual(before); // minted for THIS publication ...
      expect(produced).toBeLessThanOrEqual(after);     // ... not copied from event, processing or source time
      expect(opts.key).toBe(`${buildValidatedEvent().organization_id}:${buildValidatedEvent().connector_id}`);
    });

    it('keeps the envelope out of the message body', async () => {
      await resolveBody(buildValidatedEvent(), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value).not.toHaveProperty('schema_version');
    });
  });

  // ── The validated-topic boundary: structural verification BEFORE any lookup ────────────────────────

  describe('handleRecord — safe refusal at the validated-topic boundary', () => {
    const ORG_A = '0b1c0000-0000-4000-8000-0000000000a1';
    const ORG_B = '0b1c0000-0000-4000-8000-0000000000b2';
    const DLQ = 'orqentra.dlq.pipeline';
    const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
    const COORDS = { topic: 'orqentra.pipeline.validated', partition: 3, offset: '1234' };
    const REQUIRED = ['event_id', 'organization_id', 'connector_id', 'source_idempotency_key', 'source_system',
      'source_raw', 'arrival_lag_sec', 'is_late_arrival', 'validation_time'];

    const body = (overrides: Record<string, unknown> = {}) => ({ ...buildValidatedEvent({ organization_id: ORG_A }), ...overrides });
    const envelopeHeaders = (overrides: Record<string, unknown> = {}): IHeaders => ({
      schema_version: Buffer.from('1'),
      organization_id: Buffer.from(ORG_A),
      request_id: Buffer.from('req-inbound-1'),
      service_name: Buffer.from('orqentra-validate'),
      produced_at: Buffer.from('2026-09-29T10:00:00.123Z'),
      event_id: Buffer.from('evt-00000000-0000-4000-8000-000000000001'),
      ...overrides,
    }) as IHeaders;
    const record = (
      value: Buffer | null = Buffer.from(JSON.stringify(body())),
      headers: IHeaders | undefined = envelopeHeaders(),
    ): ValidatedKafkaRecord => ({ ...COORDS, value, headers });

    const onlyDlq = () => {
      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(opts.topic).toBe(DLQ);
      return opts;
    };
    /** No entity-registry and no routing lookup — i.e. no tenant-scoped Redis GET or SET at all. */
    const expectNoLookups = () => {
      expect(entityLookupMock).not.toHaveBeenCalled();
      expect(routingLookupMock).not.toHaveBeenCalled();
    };
    /** The canonical record of a refusal whose organization is NOT verified (contracts/pipeline-dlq-record.schema.json). */
    const expectCanonicalUnverified = (opts: KafkaPublishOptions) => {
      const dlq = opts.value as Record<string, unknown>;
      expect(Object.keys(dlq).sort()).toEqual([
        'connector_id', 'dlq_event_id', 'dlq_schema_version', 'failure_detail_code', 'failure_reason',
        'organization_id', 'organization_verified', 'refused_at', 'refused_by', 'source_event_id',
        'source_idempotency_key', 'source_key', 'source_offset', 'source_partition', 'source_request_id', 'source_topic',
      ]);
      expect(dlq).toMatchObject({
        dlq_schema_version: 1,
        refused_by: 'orqentra-resolve',
        source_topic: 'orqentra.pipeline.validated',
        source_partition: 3,
        source_offset: '1234',
        source_key: null,
        organization_id: null,
        organization_verified: false,
        connector_id: null,
        source_event_id: null,
        source_idempotency_key: null,
      });
      expect(opts.key).toBe('orqentra.pipeline.validated:3:1234');
      expect(Object.keys(opts.headers).sort()).toEqual(
        ['failure_reason', 'produced_at', 'request_id', 'schema_version', 'service_name'],
      ); // no organization_id header at all — never "unknown"
      expect(opts.headers.service_name).toBe('orqentra-resolve');
      expect(opts.headers.schema_version).toBe('1');
      expect(opts.headers.produced_at).toBe(dlq.refused_at);
    };

    it('a valid record is resolved exactly as before: same body, same key, the inbound request_id verbatim', async () => {
      const event = body();
      await service.handleRecord(record(Buffer.from(JSON.stringify(event))));

      const opts = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(opts.topic).toBe('orqentra.pipeline.resolved');
      expect(opts.key).toBe(`${ORG_A}:${event.connector_id}`);
      expect(opts.headers.request_id).toBe('req-inbound-1');
      expect(opts.headers.organization_id).toBe(ORG_A);
      expect(opts.headers.service_name).toBe('orqentra-resolve');
      const value = opts.value as Record<string, unknown>;
      expect(value.payload).toEqual(event.payload);
      expect(value.event_id).toBe(event.event_id);
      expect(entityLookupMock).toHaveBeenCalledWith(ORG_A, 'sap', 'order_created');
      expect(routingLookupMock).toHaveBeenCalledWith(ORG_A);
    });

    it('a NULL Kafka value → MESSAGE_VALUE_MISSING, never read as an empty object', async () => {
      await service.handleRecord(record(null));
      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe('MESSAGE_VALUE_MISSING');
      expect((opts.value as any).failure_detail_code).toBeNull();
      expectCanonicalUnverified(opts);
      expectNoLookups();
    });

    it.each<[string, Buffer]>([
      ['not JSON', Buffer.from('{"organization_id": CANARY-JSON-TEXT')],
      ['empty', Buffer.alloc(0)],
      ['invalid UTF-8 (strict decode, never U+FFFD)', Buffer.from([0x7b, 0x22, 0x61, 0x22, 0x3a, 0x22, 0xff, 0x22, 0x7d])],
    ])('a value that is %s → MESSAGE_NOT_JSON, text neither copied nor logged', async (_label, value) => {
      const logs = captureLogs();
      await service.handleRecord(record(value));
      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe('MESSAGE_NOT_JSON');
      expect(opts.value).not.toHaveProperty('raw_event');
      expect(JSON.stringify(opts)).not.toContain('CANARY');
      expect(logs.text()).not.toContain('CANARY');
      expectCanonicalUnverified(opts);
      expectNoLookups();
      logs.restore();
    });

    it.each<[string, string]>([
      ['a JSON primitive', '42'],
      ['a JSON string', '"text"'],
      ['a JSON array', '[1,2]'],
      ['JSON null', 'null'],
    ])('%s with a valid envelope → SCHEMA_VALIDATION_FAILED / body', async (_label, value) => {
      await service.handleRecord(record(Buffer.from(value)));
      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expect((opts.value as any).failure_detail_code).toBe('body');
      expectNoLookups();
    });

    it.each(REQUIRED)('a body missing %s → SCHEMA_VALIDATION_FAILED before any lookup', async (field) => {
      await service.handleRecord(record(Buffer.from(JSON.stringify(body({ [field]: undefined })))));
      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expect((opts.value as any).failure_detail_code).toBe(`body.${field}`);
      expectNoLookups();
    });

    it.each<[string, Record<string, unknown>, string]>([
      ['organization_id is a number', { organization_id: 42 }, 'body.organization_id'],
      ['organization_id is an object', { organization_id: { id: ORG_A } }, 'body.organization_id'],
      ['source_system is a number', { source_system: 7 }, 'body.source_system'],
      ['source_system is an object', { source_system: { name: 'sap' } }, 'body.source_system'],
      ['source_raw is a number', { source_raw: 7 }, 'body.source_raw'],
      ['source_raw is an array', { source_raw: ['a'] }, 'body.source_raw'],
      ['arrival_lag_sec is a string', { arrival_lag_sec: 'late' }, 'body.arrival_lag_sec'],
    ])('%s → SCHEMA_VALIDATION_FAILED (never a mismatch, never a cache key)', async (_label, override, code) => {
      await service.handleRecord(record(Buffer.from(JSON.stringify(body(override)))));
      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expect((opts.value as any).failure_detail_code).toBe(code);
      expectNoLookups();
    });

    it.each<[string, Record<string, unknown>, string, string]>([
      ['a null header', { produced_at: null }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
      ['an empty header', { organization_id: Buffer.alloc(0) }, 'ENVELOPE_HEADER_MALFORMED', 'organization_id'],
      ['a repeated header', { service_name: [Buffer.from('orqentra-validate'), Buffer.from('orqentra-validate')] }, 'ENVELOPE_HEADER_MALFORMED', 'service_name'],
      ['schema_version "1.0"', { schema_version: Buffer.from('1.0') }, 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version'],
      ['the raw-topic producer', { service_name: Buffer.from('orqentra-ingest') }, 'ENVELOPE_PRODUCER_UNEXPECTED', 'service_name'],
      ['a malformed produced_at', { produced_at: Buffer.from('2026-09-29T10:00:00Z') }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
      ['an uppercase organization_id', { organization_id: Buffer.from(ORG_A.toUpperCase()) }, 'ENVELOPE_HEADER_MALFORMED', 'organization_id'],
      ['a malformed request_id', { request_id: Buffer.from('bad id, with spaces') }, 'ENVELOPE_HEADER_MALFORMED', 'request_id'],
    ])('%s → DLQ %s before any lookup or publication', async (_label, override, reason, code) => {
      await service.handleRecord(record(undefined, envelopeHeaders(override)));
      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe(reason);
      expect((opts.value as any).failure_detail_code).toBe(code);
      expectCanonicalUnverified(opts);
      expectNoLookups();
    });

    it.each(['request_id', 'organization_id', 'schema_version', 'service_name', 'produced_at'])(
      'a header whose KEY is absent (as KafkaJS delivers a missing header) — %s — is never filled in',
      async (name) => {
        const headers = envelopeHeaders() as Record<string, unknown>;
        delete headers[name];
        await service.handleRecord(record(undefined, headers as IHeaders));
        const opts = onlyDlq();
        expect((opts.value as any).failure_reason).toBe('ENVELOPE_HEADER_MISSING');
        expect((opts.value as any).failure_detail_code).toBe(name);
        expectCanonicalUnverified(opts);
        expectNoLookups();
      },
    );

    it('header Org A / body Org B → ENVELOPE_ORGANIZATION_MISMATCH with NO entity or routing lookup (no Redis GET or SET)', async () => {
      await service.handleRecord(record(Buffer.from(JSON.stringify(body({ organization_id: ORG_B })))));

      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe('ENVELOPE_ORGANIZATION_MISMATCH');
      expect((opts.value as any).failure_detail_code).toBe('organization_id');
      expectCanonicalUnverified(opts);
      expect(JSON.stringify(opts)).not.toContain(ORG_A);
      expect(JSON.stringify(opts)).not.toContain(ORG_B);
      expect((opts.value as any).source_request_id).toBe('req-inbound-1');
      expectNoLookups();
    });

    it('a body refusal whose body names the verified header organization carries it as VERIFIED — and nothing else', async () => {
      await service.handleRecord(record(Buffer.from(JSON.stringify(
        body({ arrival_lag_sec: 'late', payload: { note: 'CANARY-PAYLOAD' }, source_raw: 'CANARY-SOURCE-RAW' }),
      ))));
      const opts = onlyDlq();
      const dlq = opts.value as any;
      expect(dlq.failure_detail_code).toBe('body.arrival_lag_sec');
      expect(opts.headers.organization_id).toBe(ORG_A);
      expect(dlq).toMatchObject({ organization_id: ORG_A, organization_verified: true, connector_id: null, source_event_id: null });
      expect(JSON.stringify(opts)).not.toContain('CANARY');
      expectNoLookups();
    });

    it.each<[string, unknown]>([
      ['missing', undefined],
      ['malformed', Buffer.from('bad id, with spaces')],
    ])('with a %s inbound request_id the DLQ record gets its OWN minted id; the event is not repaired', async (_label, value) => {
      await service.handleRecord(record(undefined, envelopeHeaders({ request_id: value })));
      const opts = onlyDlq();
      expect(opts.headers.request_id).toMatch(UUID_V4);
      expect((opts.value as any).source_request_id).toBeNull();
      expect(JSON.stringify(opts)).not.toContain('bad id');
    });

    it('a DLQ publish failure on a refusal PROPAGATES — the record is redelivered, never skipped', async () => {
      publishMock.mockRejectedValueOnce(new Error('dlq unavailable'));
      await expect(service.handleRecord(record(null))).rejects.toThrow('dlq unavailable');
      expectNoLookups();
    });

    it('a Redis / registry failure THROWS and is never DLQ\'d', async () => {
      entityLookupMock.mockRejectedValueOnce(new Error('redis down'));
      await expect(service.handleRecord(record())).rejects.toThrow('redis down');
      expect(publishMock).not.toHaveBeenCalled();
    });

    it('a routing-cache failure (including corrupt cached JSON) THROWS and is never DLQ\'d', async () => {
      routingLookupMock.mockRejectedValueOnce(new SyntaxError('Unexpected token in JSON'));
      await expect(service.handleRecord(record())).rejects.toThrow(SyntaxError);
      expect(publishMock).not.toHaveBeenCalled();
    });

    it.each(['route_missing', 'route_invalid', 'route_not_ready', 'engine_unsupported', 'route_unauthorized', 'route_store_unavailable'] as const)(
      'S12-G3: a graph routing failure (%s) THROWS before any entity work — nothing published, never DLQ-ed',
      async (code) => {
        routingLookupMock.mockRejectedValueOnce(new GraphRoutingError(code));
        const error = await service.handleRecord(record()).catch((e) => e);
        expect(error).toBeInstanceOf(GraphRoutingError);
        expect(error.failure).toBe(code);
        expect(publishMock).not.toHaveBeenCalled();
        expect(entityLookupMock).not.toHaveBeenCalled();
      },
    );

    it('S12-G3: the published routing_config.graph_engine is exactly the route engine (neo4j stays neo4j)', async () => {
      routingLookupMock.mockResolvedValueOnce({ graph_engine: 'neo4j', kafka_topic_mode: 'bulk' });
      await service.handleRecord(record());
      expect(publishMock.mock.calls[0][0].value.routing_config).toEqual({ graph_engine: 'neo4j', kafka_topic_mode: 'bulk' });
    });

    it('a resolved-topic publish failure THROWS and is never DLQ\'d', async () => {
      publishMock.mockRejectedValueOnce(new Error('resolved topic unavailable'));
      await expect(service.handleRecord(record())).rejects.toThrow('resolved topic unavailable');
      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.pipeline.resolved');
    });

    it('never logs or copies a malformed header value, payload or source_raw on a refusal', async () => {
      const logs = captureLogs();
      await service.handleRecord(record(undefined, envelopeHeaders({ service_name: Buffer.from('CANARY-SERVICE value') })));
      await service.handleRecord(record(undefined, envelopeHeaders({ organization_id: Buffer.from('CANARY-ORG') })));
      await service.handleRecord(record(Buffer.from(JSON.stringify(body({ organization_id: ORG_B, source_raw: 'CANARY-RAW' })))));
      for (const call of publishMock.mock.calls) expect(JSON.stringify(call[0])).not.toContain('CANARY');
      expect(logs.text()).not.toContain('CANARY');
      logs.restore();
    });
  });
});
