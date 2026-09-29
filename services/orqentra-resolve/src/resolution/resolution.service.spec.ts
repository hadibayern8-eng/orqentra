import 'reflect-metadata';
import { Test, TestingModule } from '@nestjs/testing';
import { ResolutionService } from './resolution.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { EntityRegistryService, EntityLookupResult } from '../entity/entity-registry.service';
import { RoutingConfigService, RoutingConfig } from '../routing/routing-config.service';
import { ValidatedEvent } from './interfaces/validated-event.interface';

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
      await service.resolve(buildValidatedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.resolved');
    });

    it('sets entity_resolution_status to "resolved"', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).entity_resolution_status).toBe('resolved');
    });

    it('sets resolution_method to "exact" on the entity', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities).toHaveLength(1);
      expect(entities[0].resolution_method).toBe('exact');
      expect(entities[0].canonical_id).toBe('ent_machine_003');
    });

    it('includes entity_resolution_status in Kafka headers', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.entity_resolution_status).toBe('resolved');
    });

    it('attaches resolution_time as a valid ISO timestamp', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const ts: string = (opts.value as any).resolution_time;
      expect(new Date(ts).toISOString()).toBe(ts);
    });

    it('attaches routing_config to the resolved event', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).routing_config).toEqual(DEFAULT_ROUTING);
    });

    it('preserves all ValidatedEvent fields in the resolved event', async () => {
      const event = buildValidatedEvent({ organization_id: 'org-abc', connector_id: 'conn-xyz' });
      await service.resolve(event, 'req-1');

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
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).entity_resolution_status).toBe('unresolved');
    });

    it('sets resolution_method to "fuzzy" on the entity', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities[0].resolution_method).toBe('fuzzy');
      expect(entities[0].similarity).toBe(0.85);
    });

    it('still publishes to the resolved topic (not silently dropped)', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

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

      await service.resolve(buildValidatedEvent(), 'req-1');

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

      await service.resolve(buildValidatedEvent(), 'req-1');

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
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).entity_resolution_status).toBe('new');
    });

    it('sets resolution_method to "proposed" on the entity', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities).toHaveLength(1);
      expect(entities[0].resolution_method).toBe('proposed');
    });

    it('assigns a proposed canonical_id containing "proposed"', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities[0].canonical_id).toMatch(/^ent_proposed_/);
    });

    it('uses source_raw as the proposed entity name', async () => {
      await service.resolve(buildValidatedEvent({ source_raw: 'shipment_delayed' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entities = (opts.value as any).entities as any[];
      expect(entities[0].name).toBe('shipment_delayed');
    });

    it('still publishes to the resolved topic', async () => {
      await service.resolve(buildValidatedEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.resolved');
    });
  });

  // ── Organization isolation ────────────────────────────────────────────────

  describe('organization isolation', () => {
    it('passes organization_id to entity registry lookup', async () => {
      await service.resolve(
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
      await service.resolve(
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

      await service.resolve(buildValidatedEvent({ organization_id: 'org-A' }), 'req-1');
      const optsA: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entitiesA = (optsA.value as any).entities as any[];
      expect(entitiesA[0].canonical_id).toBe('ent_org_a_machine');

      publishMock.mockClear();

      await service.resolve(buildValidatedEvent({ organization_id: 'org-B' }), 'req-2');
      const optsB: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const entitiesB = (optsB.value as any).entities as any[];
      expect(entitiesB[0].canonical_id).toBe('ent_org_b_machine');
    });

    it('includes organization_id in Kafka headers of the resolved event', async () => {
      await service.resolve(
        buildValidatedEvent({ organization_id: 'org-isolated-test' }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.organization_id).toBe('org-isolated-test');
    });

    it('uses org_id:connector_id as the Kafka partition key', async () => {
      await service.resolve(
        buildValidatedEvent({ organization_id: 'org-X', connector_id: 'conn-Y' }),
        'req-1',
      );

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.key).toBe('org-X:conn-Y');
    });

    it('skips processing and does not publish when schema check fails', async () => {
      await service.resolve({ not: 'a valid event' }, 'req-1');

      expect(publishMock).not.toHaveBeenCalled();
      expect(entityLookupMock).not.toHaveBeenCalled();
    });
  });

  // ── Source event-type carrier preservation (resolve never reads or rewrites it) ──

  describe('source event-type carrier preservation', () => {
    it('carries payload._source_event_type through resolution unchanged, independent of source_raw', async () => {
      const event = buildValidatedEvent({
        source_raw: 'Customer: Acme', // a display label - NOT the event type
        payload: { _source_event_type: 'customer_snapshot', _source_record_model: 'res.partner' },
      });
      await service.resolve(event, 'req-1');

      const published = publishMock.mock.calls[0][0].value as { payload: Record<string, unknown> };
      expect(published.payload._source_event_type).toBe('customer_snapshot');
      expect(published.payload).toEqual(event.payload);
    });

    it('preserves the carrier verbatim, casing included', async () => {
      await service.resolve(buildValidatedEvent({ source_raw: 'salesOrders/6f1b8c2e-0d4a-4d4e-9a1c-2b3c4d5e6f70', payload: { _source_event_type: 'Sales_Order_Upserted' } }), 'req-1');
      const published = publishMock.mock.calls[0][0].value as { payload: Record<string, unknown> };
      expect(published.payload._source_event_type).toBe('Sales_Order_Upserted');
    });
  });

  // ── The five-header pipeline envelope (contracts/kafka-message-headers.md) ──

  describe('five-header Kafka envelope', () => {
    const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

    it('emits exactly the mandatory five plus this hop’s optional headers, with exact values', async () => {
      const before = Date.now();
      await service.resolve(buildValidatedEvent(), 'req-envelope-1');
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
      await service.resolve(buildValidatedEvent(), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value).not.toHaveProperty('schema_version');
    });
  });
});
