import 'reflect-metadata';
import { Test, TestingModule } from '@nestjs/testing';
import { ValidationService } from './validation.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import {
  ConnectorContractService,
  ConnectorContract,
} from '../connector/connector-contract.service';
import { RawEvent } from './interfaces/raw-event.interface';

// ── Fixtures ─────────────────────────────────────────────────────────────────

function buildRawEvent(overrides: Partial<RawEvent> = {}): RawEvent {
  return {
    event_id: 'evt-00000000-0000-4000-8000-000000000001',
    source_idempotency_key: 'a'.repeat(64),
    processing_time: '2026-06-07T10:00:00.000Z',
    arrival_lag_sec: 60,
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

const DEFAULT_CONTRACT: ConnectorContract = {
  connector_id: 'conn-erp-001',
  organization_id: 'org-test-001',
  allowed_source_systems: [],
};

// ── Test suite ────────────────────────────────────────────────────────────────

describe('ValidationService', () => {
  let service: ValidationService;
  let publishMock: jest.Mock;
  let existsMock: jest.Mock;
  let markProcessedMock: jest.Mock;
  let contractLookupMock: jest.Mock;

  beforeEach(async () => {
    publishMock = jest.fn().mockResolvedValue(undefined);
    existsMock = jest.fn().mockResolvedValue(false); // default: not yet handed off
    markProcessedMock = jest.fn().mockResolvedValue(undefined);
    contractLookupMock = jest.fn().mockResolvedValue(DEFAULT_CONTRACT);

    const module: TestingModule = await Test.createTestingModule({
      providers: [
        ValidationService,
        { provide: KafkaProducerService, useValue: { publish: publishMock } },
        { provide: RedisService, useValue: { exists: existsMock, markProcessed: markProcessedMock } },
        { provide: ConnectorContractService, useValue: { lookup: contractLookupMock } },
      ],
    }).compile();

    service = module.get<ValidationService>(ValidationService);
  });

  afterEach(() => jest.clearAllMocks());

  // ── Schema validation ─────────────────────────────────────────────────────

  describe('schema validation', () => {
    it('rejects a null value to the DLQ with SCHEMA_VALIDATION_FAILED', async () => {
      await service.validate(null, 'req-1');
      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
    });

    it('rejects an event missing organization_id to the DLQ', async () => {
      const { organization_id: _omit, ...rest } = buildRawEvent() as any;
      await service.validate(rest, 'req-1');
      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expect((opts.value as any).failure_details).toContain('organization_id');
    });

    it('rejects an event missing connector_id to the DLQ', async () => {
      const { connector_id: _omit, ...rest } = buildRawEvent() as any;
      await service.validate(rest, 'req-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expect((opts.value as any).failure_details).toContain('connector_id');
    });

    it('rejects an event missing source_idempotency_key to the DLQ', async () => {
      const { source_idempotency_key: _omit, ...rest } = buildRawEvent() as any;
      await service.validate(rest, 'req-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
    });

    it('does not attempt Redis dedup when schema check fails', async () => {
      await service.validate({ not: 'valid' }, 'req-1');
      expect(existsMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
    });
  });

  // ── Duplicate events ──────────────────────────────────────────────────────

  describe('duplicate event handling', () => {
    it('skips a duplicate event without publishing to Kafka or DLQ', async () => {
      existsMock.mockResolvedValue(true); // already handed off

      await service.validate(buildRawEvent(), 'req-1');

      expect(publishMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
    });

    it('checks and marks the same dedup key, with the 3600-second default TTL', async () => {
      const event = buildRawEvent({ source_idempotency_key: 'b'.repeat(64) });
      await service.validate(event, 'req-1');

      expect(existsMock).toHaveBeenCalledWith(`dedup:${'b'.repeat(64)}`);
      expect(markProcessedMock).toHaveBeenCalledWith(`dedup:${'b'.repeat(64)}`, 3600);
    });

    it('does not call connector contract lookup for a duplicate', async () => {
      existsMock.mockResolvedValue(true);

      await service.validate(buildRawEvent(), 'req-1');

      expect(contractLookupMock).not.toHaveBeenCalled();
    });
  });

  // ── Unknown event type ────────────────────────────────────────────────────

  describe('unknown event type (connector not found)', () => {
    beforeEach(() => {
      contractLookupMock.mockResolvedValue(null); // connector not registered
    });

    it('publishes to the DLQ with CONNECTOR_UNKNOWN_EVENT_TYPE', async () => {
      await service.validate(buildRawEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('CONNECTOR_UNKNOWN_EVENT_TYPE');
    });

    it('includes connector_id in the DLQ message', async () => {
      await service.validate(buildRawEvent({ connector_id: 'conn-unknown-99' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).connector_id).toBe('conn-unknown-99');
    });

    it('does not publish to the validated topic', async () => {
      await service.validate(buildRawEvent(), 'req-1');

      const calls = publishMock.mock.calls as KafkaPublishOptions[][];
      const validatedCalls = calls.filter(
        ([opts]) => opts.topic === 'orqentra.pipeline.validated',
      );
      expect(validatedCalls).toHaveLength(0);
    });

    it('includes organization_id in DLQ headers', async () => {
      await service.validate(buildRawEvent({ organization_id: 'org-xyz' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.organization_id).toBe('org-xyz');
    });
  });

  describe('unknown event type (source_system not in contract allowlist)', () => {
    it('rejects when source_system is not in the allowed list', async () => {
      contractLookupMock.mockResolvedValue({
        ...DEFAULT_CONTRACT,
        allowed_source_systems: ['sap', 'oracle'],
      });

      await service.validate(buildRawEvent({ source_system: 'unknown-system' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('CONNECTOR_UNKNOWN_EVENT_TYPE');
    });

    it('accepts when source_system is in the allowed list', async () => {
      contractLookupMock.mockResolvedValue({
        ...DEFAULT_CONTRACT,
        allowed_source_systems: ['sap', 'oracle'],
      });

      await service.validate(buildRawEvent({ source_system: 'sap' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.validated');
    });

    it('accepts any source_system when the allowed list is empty', async () => {
      contractLookupMock.mockResolvedValue({
        ...DEFAULT_CONTRACT,
        allowed_source_systems: [],
      });

      await service.validate(buildRawEvent({ source_system: 'any-system' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.validated');
    });
  });

  // ── Valid event ───────────────────────────────────────────────────────────

  describe('valid event', () => {
    it('publishes to orqentra.pipeline.validated', async () => {
      await service.validate(buildRawEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.validated');
    });

    it('sets is_late_arrival to false for a non-late event (60s lag, threshold 300s)', async () => {
      await service.validate(buildRawEvent({ arrival_lag_sec: 60 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).is_late_arrival).toBe(false);
    });

    it('preserves organization_id in the validated event', async () => {
      await service.validate(buildRawEvent({ organization_id: 'org-abc' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).organization_id).toBe('org-abc');
    });

    it('preserves payload without modification', async () => {
      const payload = { order_id: 'ORD-999', amount: 12500, currency: 'USD' };
      await service.validate(buildRawEvent({ payload }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).payload).toEqual(payload);
    });

    it('adds validation_time as a valid ISO timestamp', async () => {
      await service.validate(buildRawEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const ts: string = (opts.value as any).validation_time;
      expect(new Date(ts).toISOString()).toBe(ts);
    });

    it('uses org_id:connector_id as the Kafka partition key', async () => {
      await service.validate(
        buildRawEvent({ organization_id: 'org-A', connector_id: 'conn-B' }),
        'req-1',
      );
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.key).toBe('org-A:conn-B');
    });

    it('forwards event_id in Kafka headers', async () => {
      await service.validate(
        buildRawEvent({ event_id: 'evt-abc-123' }),
        'req-1',
      );
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.event_id).toBe('evt-abc-123');
    });

    it('forwards request_id in Kafka headers', async () => {
      await service.validate(buildRawEvent(), 'my-trace-xyz');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.request_id).toBe('my-trace-xyz');
    });

    it('sets schema_version header to "1"', async () => {
      await service.validate(buildRawEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.schema_version).toBe('1');
    });
  });

  // ── Late arrival ──────────────────────────────────────────────────────────

  describe('late arrival detection', () => {
    it('sets is_late_arrival to true when arrival_lag_sec exceeds threshold (300s)', async () => {
      await service.validate(buildRawEvent({ arrival_lag_sec: 400 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).is_late_arrival).toBe(true);
    });

    it('sets is_late_arrival to false exactly at the threshold', async () => {
      await service.validate(buildRawEvent({ arrival_lag_sec: 300 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).is_late_arrival).toBe(false);
    });

    it('still publishes a late event to the validated topic (not DLQ)', async () => {
      await service.validate(buildRawEvent({ arrival_lag_sec: 86400 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.validated');
    });

    it('preserves arrival_lag_sec in the validated event value', async () => {
      await service.validate(buildRawEvent({ arrival_lag_sec: 7200 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).arrival_lag_sec).toBe(7200);
    });
  });

  // ── Delivery integrity: the key means "handed off", never "attempt started" ──
  //
  // A stateful stand-in for Redis, so "redelivery" is a real second validate() call against
  // whatever the first call left behind - not a scripted return value. Kafka redelivery of an
  // uncommitted record is proved against a real broker in delivery-integrity.integration.spec.ts.

  describe('delivery integrity (dedup marks only a completed handoff)', () => {
    let store: Set<string>;
    let calls: string[];

    beforeEach(() => {
      store = new Set<string>();
      calls = [];
      existsMock.mockImplementation(async (key: string) => {
        calls.push('exists');
        return store.has(key);
      });
      markProcessedMock.mockImplementation(async (key: string) => {
        calls.push('markProcessed');
        store.add(key);
      });
      publishMock.mockImplementation(async (opts: KafkaPublishOptions) => {
        calls.push(`publish:${opts.topic}`);
      });
    });

    it('1. a failed publish marks nothing, propagates, and the redelivery PUBLISHES instead of skipping', async () => {
      const event = buildRawEvent();
      publishMock.mockImplementationOnce(async () => {
        calls.push('publish:failed');
        throw new Error('broker unavailable');
      });

      await expect(service.validate(event, 'req-1')).rejects.toThrow('broker unavailable');
      expect(markProcessedMock).not.toHaveBeenCalled();
      expect(store.size).toBe(0);

      // Kafka redelivers the SAME uncommitted record.
      await service.validate(event, 'req-1');

      const validated = publishMock.mock.calls
        .map((c) => c[0] as KafkaPublishOptions)
        .filter((o) => o.topic === 'orqentra.pipeline.validated');
      expect(validated).toHaveLength(2); // the failed attempt + the successful redelivery
      expect(store.has(`dedup:${event.source_idempotency_key}`)).toBe(true);
    });

    it('2. a successful publish marks the key AFTER publishing, and a later true duplicate is skipped', async () => {
      const first = buildRawEvent();
      await service.validate(first, 'req-1');
      expect(calls).toEqual(['exists', 'publish:orqentra.pipeline.validated', 'markProcessed']);

      // A re-dispatch: a DIFFERENT raw record (new event_id) with the same idempotency key.
      const redispatch = buildRawEvent({ event_id: 'evt-00000000-0000-4000-8000-000000000002' });
      await service.validate(redispatch, 'req-2');

      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(markProcessedMock).toHaveBeenCalledTimes(1);
    });

    it('3. a failed mark after a successful publish propagates; the redelivery republishes the SAME event_id (accepted bounded duplicate)', async () => {
      const event = buildRawEvent();
      markProcessedMock.mockImplementationOnce(async () => {
        calls.push('markProcessed:failed');
        throw new Error('redis write failed');
      });

      await expect(service.validate(event, 'req-1')).rejects.toThrow('redis write failed');
      await service.validate(event, 'req-1');

      const published = publishMock.mock.calls.map((c) => (c[0] as KafkaPublishOptions).value as any);
      expect(published).toHaveLength(2);
      // The accepted duplicate is bounded by identity: validate never mints an event_id.
      expect(published[0].event_id).toBe(event.event_id);
      expect(published[1].event_id).toBe(event.event_id);
      expect(published[1].organization_id).toBe(event.organization_id);
      expect(published[1].connector_id).toBe(event.connector_id);
      expect(published[1].source_idempotency_key).toBe(event.source_idempotency_key);
      expect(published[1].payload).toEqual(event.payload);
    });

    it('4. a Redis failure on the pre-check publishes nothing, marks nothing, and propagates', async () => {
      existsMock.mockImplementation(async () => {
        throw new Error('redis unavailable');
      });

      await expect(service.validate(buildRawEvent(), 'req-1')).rejects.toThrow('redis unavailable');
      expect(publishMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
      expect(contractLookupMock).not.toHaveBeenCalled();
    });

    it('5. a failed DLQ publish (contract rejection) marks nothing and propagates', async () => {
      contractLookupMock.mockResolvedValue(null);
      publishMock.mockImplementationOnce(async () => {
        throw new Error('dlq unavailable');
      });

      await expect(service.validate(buildRawEvent(), 'req-1')).rejects.toThrow('dlq unavailable');
      expect(markProcessedMock).not.toHaveBeenCalled();
    });

    it('6. a successful DLQ publish (contract rejection) marks the key after the DLQ publish', async () => {
      contractLookupMock.mockResolvedValue(null);

      await service.validate(buildRawEvent(), 'req-1');

      expect(calls).toEqual(['exists', 'publish:orqentra.dlq.pipeline', 'markProcessed']);
    });

    it('6b. a rejected source_system is likewise marked only after its DLQ publish', async () => {
      contractLookupMock.mockResolvedValue({ ...DEFAULT_CONTRACT, allowed_source_systems: ['oracle'] });

      await service.validate(buildRawEvent(), 'req-1');

      expect(calls).toEqual(['exists', 'publish:orqentra.dlq.pipeline', 'markProcessed']);
    });

    it('7. the order is exactly exists -> publish -> markProcessed; there is no claim before the publish', async () => {
      await service.validate(buildRawEvent(), 'req-1');

      expect(calls).toEqual(['exists', 'publish:orqentra.pipeline.validated', 'markProcessed']);
      expect(existsMock.mock.invocationCallOrder[0]).toBeLessThan(publishMock.mock.invocationCallOrder[0]);
      expect(publishMock.mock.invocationCallOrder[0]).toBeLessThan(markProcessedMock.mock.invocationCallOrder[0]);
    });

    it('8. two CONCURRENT deliveries of one key (rebalance overlap) lose nothing; both may publish - a bounded duplicate, NOT exactly-once', async () => {
      // Both executions pass the pre-check before either marks: the rebalance-overlap case this
      // slice deliberately does not lock against. Under normal operation one partition is processed
      // serially (the raw key is organization:connector), so this race needs two group members.
      const event = buildRawEvent();
      let release!: () => void;
      const gate = new Promise<void>((r) => (release = r));
      existsMock.mockImplementation(async (key: string) => {
        const seen = store.has(key);
        await gate;
        return seen;
      });

      const both = Promise.all([service.validate(event, 'req-a'), service.validate(event, 'req-b')]);
      release();
      await both;

      expect(publishMock).toHaveBeenCalledTimes(2); // bounded: one copy per concurrent execution
      const ids = publishMock.mock.calls.map((c) => ((c[0] as KafkaPublishOptions).value as any).event_id);
      expect(new Set(ids)).toEqual(new Set([event.event_id])); // same event_id: converges downstream
      expect(store.has(`dedup:${event.source_idempotency_key}`)).toBe(true);

      // Once marked, a later delivery is a true duplicate and is skipped.
      existsMock.mockImplementation(async (key: string) => store.has(key));
      await service.validate(event, 'req-c');
      expect(publishMock).toHaveBeenCalledTimes(2);
    });
  });

  // ── Source event-type carrier preservation (validate never reads or rewrites it) ──

  describe('source event-type carrier preservation', () => {
    it('publishes payload._source_event_type exactly as received, independent of source_raw', async () => {
      const event = buildRawEvent({
        source_raw: 'Customer: Acme', // a display label - NOT the event type
        payload: { _source_event_type: 'customer_snapshot', _source_record_model: 'res.partner' },
      });
      await service.validate(event, 'req-1');

      const published = publishMock.mock.calls[0][0].value as { source_raw: string; payload: Record<string, unknown> };
      expect(published.payload._source_event_type).toBe('customer_snapshot');
      expect(published.payload).toEqual(event.payload);
      expect(published.source_raw).toBe('Customer: Acme');
    });

    it('preserves the carrier verbatim, casing included', async () => {
      await service.validate(buildRawEvent({ source_raw: 'salesOrders/6f1b8c2e-0d4a-4d4e-9a1c-2b3c4d5e6f70', payload: { _source_event_type: 'Sales_Order_Upserted' } }), 'req-1');
      const published = publishMock.mock.calls[0][0].value as { payload: Record<string, unknown> };
      expect(published.payload._source_event_type).toBe('Sales_Order_Upserted');
    });
  });

  // ── The five-header pipeline envelope (contracts/kafka-message-headers.md) ──

  describe('five-header Kafka envelope', () => {
    const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

    it('emits exactly the mandatory five plus this hop’s optional headers, with exact values', async () => {
      const before = Date.now();
      await service.validate(buildRawEvent(), 'req-envelope-1');
      const after = Date.now();
      const opts = publishMock.mock.calls[0][0] as { key: string; value: Record<string, unknown>; headers: Record<string, string> };
      const h = opts.headers;

      expect(Object.keys(h).sort()).toEqual(['schema_version', 'organization_id', 'request_id', 'service_name', 'produced_at', 'event_id'].sort());
      // The Kafka ENVELOPE version "1" - never "1.0", never the UES body version "1.0.0".
      expect(h.schema_version).toBe('1');
      expect(h.schema_version).not.toBe('1.0');
      expect(h.schema_version).not.toBe('1.0.0');
      expect(h.organization_id).toBe('org-test-001');
      expect(h.request_id).toBe('req-envelope-1');
      expect(h.service_name).toBe('orqentra-validate'); // this service, never the previous hop's
      expect(h.produced_at).toMatch(ISO_UTC_MS);
      const produced = Date.parse(h.produced_at);
      expect(produced).toBeGreaterThanOrEqual(before); // minted for THIS publication ...
      expect(produced).toBeLessThanOrEqual(after);     // ... not copied from event, processing or source time
      expect(opts.key).toBe('org-test-001:conn-erp-001');
    });

    it('keeps the envelope out of the message body', async () => {
      await service.validate(buildRawEvent(), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value).not.toHaveProperty('schema_version');
    });
  });
});
