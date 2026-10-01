import 'reflect-metadata';
import { Test, TestingModule } from '@nestjs/testing';
import { EventsService } from './events.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { IngestEventDto } from './dto/ingest-event.dto';
import type { ConnectorBinding } from '../auth/connector-binding';
import { EVENT_TYPE_FENCE_REQUEST_HEADER, VerifiedEventTypeFence, verifyEventTypeFence } from './event-type-fence';

/** H1c-F4: a fence verified the only way one can be — against an equal persisted generation. */
function verifiedFence(generation = '7'): VerifiedEventTypeFence {
  const verdict = verifyEventTypeFence([EVENT_TYPE_FENCE_REQUEST_HEADER, generation], generation);
  if (!verdict.ok) throw new Error('fixture fence must verify');
  return verdict.fence;
}

/** Item 12 S5a: the binding a successful S3b bind would produce for this DTO (byte-equal identity). */
function bindingOf(dto: IngestEventDto): ConnectorBinding {
  return { organizationId: dto.organization_id, connectorId: dto.connector_id, sourceSystem: dto.source_system, eventTypeFenceGeneration: '7' };
}

function buildDto(overrides: Partial<IngestEventDto> = {}): IngestEventDto {
  return {
    organization_id: 'org-test-001',
    connector_id: 'conn-scada-001',
    event_time: '2026-01-15T10:30:00.000Z',
    source_category: 'erp',
    source_system: 'scada',
    source_raw: 'machine_3_vibration',
    payload: { metric: 'vibration', value: 87, unit: 'Hz' },
    ...overrides,
  } as IngestEventDto;
}

describe('EventsService', () => {
  let service: EventsService;
  let publishMock: jest.Mock;

  beforeEach(async () => {
    publishMock = jest.fn().mockResolvedValue(undefined);

    const module: TestingModule = await Test.createTestingModule({
      providers: [
        EventsService,
        {
          provide: KafkaProducerService,
          useValue: {
            publish: publishMock,
          },
        },
      ],
    }).compile();

    service = module.get<EventsService>(EventsService);
  });

  const ingest = (dto: IngestEventDto, requestId: string) => service.ingest(bindingOf(dto), dto, requestId, verifiedFence());

  afterEach(() => {
    jest.clearAllMocks();
  });

  // ── Kafka publish payload ─────────────────────────────────────────────────

  describe('Kafka publish payload', () => {
    it('publishes exactly once per ingest call', async () => {
      await ingest(buildDto(), 'req-id-1');
      expect(publishMock).toHaveBeenCalledTimes(1);
    });

    it('includes a uuid-v4 event_id in the published value', async () => {
      await ingest(buildDto(), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).event_id).toMatch(
        /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i,
      );
    });

    it('includes a 64-char hex source_idempotency_key', async () => {
      await ingest(buildDto(), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).source_idempotency_key).toMatch(/^[a-f0-9]{64}$/);
    });

    it('preserves organization_id from the DTO in the published value', async () => {
      await ingest(buildDto({ organization_id: 'org-xyz' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).organization_id).toBe('org-xyz');
    });

    it('preserves connector_id from the DTO in the published value', async () => {
      await ingest(buildDto({ connector_id: 'conn-erp-007' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).connector_id).toBe('conn-erp-007');
    });

    it('sets processing_time to a valid ISO timestamp', async () => {
      await ingest(buildDto(), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const ts = (opts.value as any).processing_time;
      expect(new Date(ts).toISOString()).toBe(ts);
    });

    it('computes arrival_lag_sec as a non-negative integer for a past event_time', async () => {
      // Event time set 60 seconds in the past
      const pastTime = new Date(Date.now() - 60_000).toISOString();
      await ingest(buildDto({ event_time: pastTime }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const lag: number = (opts.value as any).arrival_lag_sec;
      expect(lag).toBeGreaterThanOrEqual(0);
      expect(Number.isInteger(lag)).toBe(true);
    });

    it('includes the raw payload without modification', async () => {
      const payload = { metric: 'temperature', value: 95.4, unit: 'C', threshold: 80 };
      await ingest(buildDto({ payload }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).payload).toEqual(payload);
    });
  });

  // ── Kafka message headers ─────────────────────────────────────────────────

  describe('Kafka message headers', () => {
    it('sets schema_version to "1"', async () => {
      await ingest(buildDto(), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.schema_version).toBe('1');
    });

    it('sets organization_id header from the DTO', async () => {
      await ingest(buildDto({ organization_id: 'org-header-test' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.organization_id).toBe('org-header-test');
    });

    it('sets request_id header from the caller', async () => {
      await ingest(buildDto(), 'my-trace-id-abc');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.request_id).toBe('my-trace-id-abc');
    });

    it('sets event_id header to the same uuid as in the message value', async () => {
      await ingest(buildDto(), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.event_id).toBe((opts.value as any).event_id);
    });
  });

  // ── Kafka partition key ───────────────────────────────────────────────────

  it('uses org_id:connector_id as the Kafka partition key', async () => {
    await ingest(
      buildDto({ organization_id: 'org-A', connector_id: 'conn-B' }),
      'req-id-1',
    );
    const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
    expect(opts.key).toBe('org-A:conn-B');
  });

  // ── Idempotency key stability ─────────────────────────────────────────────

  it('generates the same source_idempotency_key for two identical events', async () => {
    const dto = buildDto();
    await ingest(dto, 'req-id-1');
    await ingest(dto, 'req-id-2');

    const key1 = (publishMock.mock.calls[0][0] as KafkaPublishOptions).value as any;
    const key2 = (publishMock.mock.calls[1][0] as KafkaPublishOptions).value as any;
    expect(key1.source_idempotency_key).toBe(key2.source_idempotency_key);
  });

  it('generates a different source_idempotency_key when the payload differs', async () => {
    await ingest(buildDto({ payload: { value: 10 } }), 'req-id-1');
    await ingest(buildDto({ payload: { value: 20 } }), 'req-id-2');

    const key1 = (publishMock.mock.calls[0][0] as KafkaPublishOptions).value as any;
    const key2 = (publishMock.mock.calls[1][0] as KafkaPublishOptions).value as any;
    expect(key1.source_idempotency_key).not.toBe(key2.source_idempotency_key);
  });

  // ── Return value ──────────────────────────────────────────────────────────

  it('returns event_id and source_idempotency_key', async () => {
    const result = await ingest(buildDto(), 'req-id-1');
    expect(result.event_id).toMatch(
      /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i,
    );
    expect(result.source_idempotency_key).toMatch(/^[a-f0-9]{64}$/);
  });

  // ── Kafka topic routing ───────────────────────────────────────────────────

  describe('Kafka topic routing', () => {
    it('routes erp events to orqentra.raw.events.erp', async () => {
      await ingest(buildDto({ source_category: 'erp' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.raw.events.erp');
    });

    it('routes infrastructure events to orqentra.raw.events.infrastructure', async () => {
      await ingest(buildDto({ source_category: 'infrastructure' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.raw.events.infrastructure');
    });

    it('routes collaboration events to orqentra.raw.events.collaboration', async () => {
      await ingest(buildDto({ source_category: 'collaboration' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.raw.events.collaboration');
    });

    it('routes security events to orqentra.raw.events.security', async () => {
      await ingest(buildDto({ source_category: 'security' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.raw.events.security');
    });

    it('routes industrial events to orqentra.raw.events.industrial', async () => {
      await ingest(buildDto({ source_category: 'industrial' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.raw.events.industrial');
    });

    it('includes source_category in the published value', async () => {
      await ingest(buildDto({ source_category: 'erp' }), 'req-id-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).source_category).toBe('erp');
    });
  });

  // ── Item 12 S5a: the binding is the authority ─────────────────────────────

  describe('authoritative identity after binding', () => {
    it('publishes the BINDING organization, connector and source system — never re-read from the DTO', async () => {
      const dto = buildDto({ organization_id: 'dto-org', connector_id: 'dto-conn', source_system: 'dto-src' });
      const binding = { organizationId: 'bound-org', connectorId: 'bound-conn', sourceSystem: 'bound-src', eventTypeFenceGeneration: '7' };

      await service.ingest(binding, dto, 'req-authority', verifiedFence());

      const opts = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      const value = opts.value as Record<string, unknown>;
      expect(value.organization_id).toBe('bound-org');
      expect(value.connector_id).toBe('bound-conn');
      expect(value.source_system).toBe('bound-src');
      expect(opts.key).toBe('bound-org:bound-conn');
      expect(opts.headers.organization_id).toBe('bound-org');
      expect(JSON.stringify(opts)).not.toContain('dto-org');
      expect(JSON.stringify(opts)).not.toContain('dto-conn');
      expect(JSON.stringify(opts)).not.toContain('dto-src');
    });
  });

  // ── The five-header pipeline envelope (contracts/kafka-message-headers.md) ──

  describe('five-header Kafka envelope', () => {
    const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

    it('emits exactly the mandatory five plus this hop’s optional headers, with exact values', async () => {
      const before = Date.now();
      await ingest(buildDto({ organization_id: 'org-envelope', connector_id: 'conn-envelope' }), 'req-envelope-1');
      const after = Date.now();
      const opts = publishMock.mock.calls[0][0] as { key: string; value: Record<string, unknown>; headers: Record<string, string> };
      const h = opts.headers;

      // H1c-F4 adds exactly ONE raw-hop header: the verified event-type fence generation.
      expect(Object.keys(h).sort()).toEqual(
        ['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at', 'event_id', 'event_type_fence_generation'].sort());
      expect(h.event_type_fence_generation).toBe('7');
      // The Kafka ENVELOPE version "1" - never "1.0", never the UES body version "1.0.0".
      expect(h.schema_version).toBe('1');
      expect(h.schema_version).not.toBe('1.0');
      expect(h.schema_version).not.toBe('1.0.0');
      expect(h.organization_id).toBe('org-envelope');
      expect(h.request_id).toBe('req-envelope-1');
      expect(h.service_name).toBe('orqentra-ingest'); // this service, never the previous hop's
      expect(h.produced_at).toMatch(ISO_UTC_MS);
      const produced = Date.parse(h.produced_at);
      expect(produced).toBeGreaterThanOrEqual(before); // minted for THIS publication ...
      expect(produced).toBeLessThanOrEqual(after);     // ... not copied from event, processing or source time
      expect(opts.key).toBe('org-envelope:conn-envelope');
    });

    it('keeps the envelope out of the message body', async () => {
      await ingest(buildDto({ organization_id: 'org-envelope', connector_id: 'conn-envelope' }), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value).not.toHaveProperty('schema_version'); // the raw body carries no version
    });
  });
});
