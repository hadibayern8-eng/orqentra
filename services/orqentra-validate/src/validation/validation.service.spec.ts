import 'reflect-metadata';
import { Logger } from '@nestjs/common';
import { Test, TestingModule } from '@nestjs/testing';
import type { IHeaders } from 'kafkajs';
import { RawKafkaRecord, ValidationService } from './validation.service';
import { KafkaProducerService, KafkaPublishOptions } from '../kafka/kafka.producer';
import { RedisService } from '../redis/redis.service';
import { CONNECTOR_CONTRACT_LOOKUP } from '../database/contract-database.module';
import {
  CONTRACT_NOT_FOUND,
  ConnectorContractLookupResult,
  contractFromRow,
  generationUnknown,
} from '../contract/connector-event-contract';
import { ConnectorContractLookupFailed } from '../contract/pg-connector-contract-lookup';
import { RawEvent } from './interfaces/raw-event.interface';
import { RawEnvelope } from './raw-envelope';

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
    payload: { _source_event_type: 'order_created', order_id: 'ORD-001', amount: 9500 },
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

/** The connector's stored contract, as the E2 lookup returns it: source system `sap`, one declared type. */
const declaring = (...types: string[]): ConnectorContractLookupResult =>
  contractFromRow('sap', types.map((event_type) => ({ event_type })));
const DEFAULT_CONTRACT = declaring('order_created');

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
        { provide: CONNECTOR_CONTRACT_LOOKUP, useValue: { lookup: contractLookupMock } },
      ],
    }).compile();

    service = module.get<ValidationService>(ValidationService);
  });

  afterEach(() => jest.clearAllMocks());

  // The body stage runs on an ALREADY-VERIFIED envelope (see raw-envelope.spec.ts and the structural tests
  // below). Its header organization is the body's own, so these tests exercise body behaviour unchanged.
  const SOURCE = { topic: 'orqentra.raw.events.erp', partition: 0, offset: '42' };
  const envelopeFor = (raw: unknown, requestId: string): RawEnvelope => {
    const org = (raw as { organization_id?: unknown } | null)?.organization_id;
    return {
      schemaVersion: '1',
      organizationId: typeof org === 'string' ? org : 'org-test-001',
      requestId,
      serviceName: 'orqentra-ingest',
      producedAt: '2026-06-07T10:00:00.000Z',
      // Above Number.MAX_SAFE_INTEGER on purpose (H1c-F5): it must reach the lookup as this exact string.
      fenceGeneration: '9007199254740993',
    };
  };
  const validateBody = (raw: unknown, requestId: string) => service.validate(raw, envelopeFor(raw, requestId), SOURCE);

  // ── Schema validation ─────────────────────────────────────────────────────

  describe('schema validation', () => {
    it('rejects a null value to the DLQ with SCHEMA_VALIDATION_FAILED', async () => {
      await validateBody(null, 'req-1');
      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
    });

    it('rejects an event missing organization_id to the DLQ', async () => {
      const { organization_id: _omit, ...rest } = buildRawEvent() as any;
      await validateBody(rest, 'req-1');
      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expect((opts.value as any).failure_detail_code).toBe('body.organization_id');
    });

    it('rejects an event missing connector_id to the DLQ', async () => {
      const { connector_id: _omit, ...rest } = buildRawEvent() as any;
      await validateBody(rest, 'req-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expect((opts.value as any).failure_detail_code).toBe('body.connector_id');
    });

    it('rejects an event missing source_idempotency_key to the DLQ', async () => {
      const { source_idempotency_key: _omit, ...rest } = buildRawEvent() as any;
      await validateBody(rest, 'req-1');
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
    });

    it('does not attempt Redis dedup when schema check fails', async () => {
      await validateBody({ not: 'valid' }, 'req-1');
      expect(existsMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
    });
  });

  // ── Duplicate events ──────────────────────────────────────────────────────

  describe('duplicate event handling', () => {
    it('skips a duplicate event without publishing to Kafka or DLQ', async () => {
      existsMock.mockResolvedValue(true); // already handed off

      await validateBody(buildRawEvent(), 'req-1');

      expect(publishMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
    });

    it('checks and marks the same dedup key, with the 3600-second default TTL', async () => {
      const event = buildRawEvent({ source_idempotency_key: 'b'.repeat(64) });
      await validateBody(event, 'req-1');

      expect(existsMock).toHaveBeenCalledWith(`dedup:${'b'.repeat(64)}`);
      expect(markProcessedMock).toHaveBeenCalledWith(`dedup:${'b'.repeat(64)}`, 3600);
    });

    it('does not call connector contract lookup for a duplicate', async () => {
      existsMock.mockResolvedValue(true);

      await validateBody(buildRawEvent(), 'req-1');

      expect(contractLookupMock).not.toHaveBeenCalled();
    });
  });

  // ── Unknown event type ────────────────────────────────────────────────────

  describe('unknown event type (connector not found)', () => {
    beforeEach(() => {
      contractLookupMock.mockResolvedValue(CONTRACT_NOT_FOUND); // not found under RLS: missing, foreign or hidden
    });

    it('publishes to the DLQ with CONNECTOR_UNKNOWN_EVENT_TYPE', async () => {
      await validateBody(buildRawEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('CONNECTOR_UNKNOWN_EVENT_TYPE');
    });

    it('carries the VERIFIED connector id in canonical form — and nulls a non-canonical one', async () => {
      const connector = '0b1c0000-0000-4000-8000-0000000000c9';
      await validateBody(buildRawEvent({ connector_id: connector }), 'req-1');
      expect((publishMock.mock.calls[0][0].value as any).connector_id).toBe(connector);

      publishMock.mockClear();
      await validateBody(buildRawEvent({ connector_id: 'conn-unknown-99' }), 'req-1');
      expect((publishMock.mock.calls[0][0].value as any).connector_id).toBeNull();
    });

    it('does not publish to the validated topic', async () => {
      await validateBody(buildRawEvent(), 'req-1');

      const calls = publishMock.mock.calls as KafkaPublishOptions[][];
      const validatedCalls = calls.filter(
        ([opts]) => opts.topic === 'orqentra.pipeline.validated',
      );
      expect(validatedCalls).toHaveLength(0);
    });

    it('carries the VERIFIED organization in the DLQ header and body — never a non-canonical one', async () => {
      const org = '0b1c0000-0000-4000-8000-0000000000a9';
      await validateBody(buildRawEvent({ organization_id: org }), 'req-1');
      let opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.organization_id).toBe(org);
      expect((opts.value as any).organization_id).toBe(org);
      expect((opts.value as any).organization_verified).toBe(true);

      publishMock.mockClear();
      await validateBody(buildRawEvent({ organization_id: 'org-xyz' }), 'req-1');
      opts = publishMock.mock.calls[0][0];
      expect(opts.headers).not.toHaveProperty('organization_id');
      expect((opts.value as any).organization_verified).toBe(false);
    });

    it('never interpolates the connector, organization or source_system into the DLQ record', async () => {
      await validateBody(
        buildRawEvent({ connector_id: 'CANARY-CONNECTOR', organization_id: 'CANARY-ORG', source_system: 'CANARY-SYSTEM' }),
        'req-1',
      );
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).failure_detail_code).toBe('connector_contract');
      expect(JSON.stringify(opts)).not.toContain('CANARY');
    });
  });

  describe('unknown event type (stored source_system differs from the event)', () => {
    it('refuses with body.source_system when the stored source system differs', async () => {
      await validateBody(buildRawEvent({ source_system: 'oracle' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      expect((opts.value as any).failure_reason).toBe('CONNECTOR_UNKNOWN_EVENT_TYPE');
      expect((opts.value as any).failure_detail_code).toBe('body.source_system');
    });

    it.each(['SAP', 'sap ', ' sap'])('equality is EXACT: %j is a mismatch', async (source) => {
      await validateBody(buildRawEvent({ source_system: source }), 'req-1');
      expect((publishMock.mock.calls[0][0].value as any).failure_detail_code).toBe('body.source_system');
    });

    it('accepts the exact stored source system', async () => {
      await validateBody(buildRawEvent({ source_system: 'sap' }), 'req-1');
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.pipeline.validated');
    });
  });

  // ── Valid event ───────────────────────────────────────────────────────────

  describe('valid event', () => {
    it('publishes to orqentra.pipeline.validated', async () => {
      await validateBody(buildRawEvent(), 'req-1');

      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.validated');
    });

    it('sets is_late_arrival to false for a non-late event (60s lag, threshold 300s)', async () => {
      await validateBody(buildRawEvent({ arrival_lag_sec: 60 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).is_late_arrival).toBe(false);
    });

    it('preserves organization_id in the validated event', async () => {
      await validateBody(buildRawEvent({ organization_id: 'org-abc' }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).organization_id).toBe('org-abc');
    });

    it('preserves payload without modification', async () => {
      const payload = { _source_event_type: 'order_created', order_id: 'ORD-999', amount: 12500, currency: 'USD' };
      await validateBody(buildRawEvent({ payload }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).payload).toEqual(payload);
    });

    it('adds validation_time as a valid ISO timestamp', async () => {
      await validateBody(buildRawEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      const ts: string = (opts.value as any).validation_time;
      expect(new Date(ts).toISOString()).toBe(ts);
    });

    it('uses org_id:connector_id as the Kafka partition key', async () => {
      await validateBody(
        buildRawEvent({ organization_id: 'org-A', connector_id: 'conn-B' }),
        'req-1',
      );
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.key).toBe('org-A:conn-B');
    });

    it('forwards event_id in Kafka headers', async () => {
      await validateBody(
        buildRawEvent({ event_id: 'evt-abc-123' }),
        'req-1',
      );
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.event_id).toBe('evt-abc-123');
    });

    it('forwards request_id in Kafka headers', async () => {
      await validateBody(buildRawEvent(), 'my-trace-xyz');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.request_id).toBe('my-trace-xyz');
    });

    it('sets schema_version header to "1"', async () => {
      await validateBody(buildRawEvent(), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.headers.schema_version).toBe('1');
    });
  });

  // ── Late arrival ──────────────────────────────────────────────────────────

  describe('late arrival detection', () => {
    it('sets is_late_arrival to true when arrival_lag_sec exceeds threshold (300s)', async () => {
      await validateBody(buildRawEvent({ arrival_lag_sec: 400 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).is_late_arrival).toBe(true);
    });

    it('sets is_late_arrival to false exactly at the threshold', async () => {
      await validateBody(buildRawEvent({ arrival_lag_sec: 300 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect((opts.value as any).is_late_arrival).toBe(false);
    });

    it('still publishes a late event to the validated topic (not DLQ)', async () => {
      await validateBody(buildRawEvent({ arrival_lag_sec: 86400 }), 'req-1');

      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.pipeline.validated');
    });

    it('preserves arrival_lag_sec in the validated event value', async () => {
      await validateBody(buildRawEvent({ arrival_lag_sec: 7200 }), 'req-1');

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

      await expect(validateBody(event, 'req-1')).rejects.toThrow('broker unavailable');
      expect(markProcessedMock).not.toHaveBeenCalled();
      expect(store.size).toBe(0);

      // Kafka redelivers the SAME uncommitted record.
      await validateBody(event, 'req-1');

      const validated = publishMock.mock.calls
        .map((c) => c[0] as KafkaPublishOptions)
        .filter((o) => o.topic === 'orqentra.pipeline.validated');
      expect(validated).toHaveLength(2); // the failed attempt + the successful redelivery
      expect(store.has(`dedup:${event.source_idempotency_key}`)).toBe(true);
    });

    it('2. a successful publish marks the key AFTER publishing, and a later true duplicate is skipped', async () => {
      const first = buildRawEvent();
      await validateBody(first, 'req-1');
      expect(calls).toEqual(['exists', 'publish:orqentra.pipeline.validated', 'markProcessed']);

      // A re-dispatch: a DIFFERENT raw record (new event_id) with the same idempotency key.
      const redispatch = buildRawEvent({ event_id: 'evt-00000000-0000-4000-8000-000000000002' });
      await validateBody(redispatch, 'req-2');

      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(markProcessedMock).toHaveBeenCalledTimes(1);
    });

    it('3. a failed mark after a successful publish propagates; the redelivery republishes the SAME event_id (accepted bounded duplicate)', async () => {
      const event = buildRawEvent();
      markProcessedMock.mockImplementationOnce(async () => {
        calls.push('markProcessed:failed');
        throw new Error('redis write failed');
      });

      await expect(validateBody(event, 'req-1')).rejects.toThrow('redis write failed');
      await validateBody(event, 'req-1');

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

      await expect(validateBody(buildRawEvent(), 'req-1')).rejects.toThrow('redis unavailable');
      expect(publishMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
      expect(contractLookupMock).not.toHaveBeenCalled();
    });

    it('5. a failed DLQ publish (contract rejection) marks nothing and propagates', async () => {
      contractLookupMock.mockResolvedValue(CONTRACT_NOT_FOUND);
      publishMock.mockImplementationOnce(async () => {
        throw new Error('dlq unavailable');
      });

      await expect(validateBody(buildRawEvent(), 'req-1')).rejects.toThrow('dlq unavailable');
      expect(markProcessedMock).not.toHaveBeenCalled();
    });

    it('6. a successful DLQ publish (contract rejection) marks the key after the DLQ publish', async () => {
      contractLookupMock.mockResolvedValue(CONTRACT_NOT_FOUND);

      await validateBody(buildRawEvent(), 'req-1');

      expect(calls).toEqual(['exists', 'publish:orqentra.dlq.pipeline', 'markProcessed']);
    });

    it('6b. a rejected source_system is likewise marked only after its DLQ publish', async () => {
      await validateBody(buildRawEvent({ source_system: 'oracle' }), 'req-1');

      expect(calls).toEqual(['exists', 'publish:orqentra.dlq.pipeline', 'markProcessed']);
    });

    it('7. the order is exactly exists -> publish -> markProcessed; there is no claim before the publish', async () => {
      await validateBody(buildRawEvent(), 'req-1');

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

      const both = Promise.all([validateBody(event, 'req-a'), validateBody(event, 'req-b')]);
      release();
      await both;

      expect(publishMock).toHaveBeenCalledTimes(2); // bounded: one copy per concurrent execution
      const ids = publishMock.mock.calls.map((c) => ((c[0] as KafkaPublishOptions).value as any).event_id);
      expect(new Set(ids)).toEqual(new Set([event.event_id])); // same event_id: converges downstream
      expect(store.has(`dedup:${event.source_idempotency_key}`)).toBe(true);

      // Once marked, a later delivery is a true duplicate and is skipped.
      existsMock.mockImplementation(async (key: string) => store.has(key));
      await validateBody(event, 'req-c');
      expect(publishMock).toHaveBeenCalledTimes(2);
    });
  });

  // ── Source event-type carrier preservation (validate never reads or rewrites it) ──

  describe('source event-type carrier preservation', () => {
    it('publishes payload._source_event_type exactly as received, independent of source_raw', async () => {
      contractLookupMock.mockResolvedValue(declaring('customer_snapshot'));
      const event = buildRawEvent({
        source_raw: 'Customer: Acme', // a display label - NOT the event type
        payload: { _source_event_type: 'customer_snapshot', _source_record_model: 'res.partner' },
      });
      await validateBody(event, 'req-1');

      const published = publishMock.mock.calls[0][0].value as { source_raw: string; payload: Record<string, unknown> };
      expect(published.payload._source_event_type).toBe('customer_snapshot');
      expect(published.payload).toEqual(event.payload);
      expect(published.source_raw).toBe('Customer: Acme');
    });

    it('preserves the carrier verbatim, casing included', async () => {
      contractLookupMock.mockResolvedValue(declaring('Sales_Order_Upserted'));
      await validateBody(buildRawEvent({ source_raw: 'salesOrders/6f1b8c2e-0d4a-4d4e-9a1c-2b3c4d5e6f70', payload: { _source_event_type: 'Sales_Order_Upserted' } }), 'req-1');
      const published = publishMock.mock.calls[0][0].value as { payload: Record<string, unknown> };
      expect(published.payload._source_event_type).toBe('Sales_Order_Upserted');
    });
  });

  // ── The five-header pipeline envelope (contracts/kafka-message-headers.md) ──

  describe('five-header Kafka envelope', () => {
    const ISO_UTC_MS = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

    it('emits exactly the mandatory five plus this hop’s optional headers, with exact values', async () => {
      const before = Date.now();
      await validateBody(buildRawEvent(), 'req-envelope-1');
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
      await validateBody(buildRawEvent(), 'req-envelope-1');
      const value = publishMock.mock.calls[0][0].value as Record<string, unknown>;
      expect(value).not.toHaveProperty('service_name');
      expect(value).not.toHaveProperty('produced_at');
      expect(value).not.toHaveProperty('schema_version');
    });
  });

  // ── The raw-ingress boundary: structural verification BEFORE any body work ───────────────────────

  describe('handleRecord — structural refusal at the raw-ingress boundary', () => {
    const ORG_A = '0b1c0000-0000-4000-8000-0000000000a1';
    const ORG_B = '0b1c0000-0000-4000-8000-0000000000b2';
    const DLQ = 'orqentra.dlq.pipeline';
    const UUID_V4 = /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
    const COORDS = { topic: 'orqentra.raw.events.erp', partition: 3, offset: '1234' };

    const body = (overrides: Record<string, unknown> = {}) => ({ ...buildRawEvent({ organization_id: ORG_A }), ...overrides });
    const envelopeHeaders = (overrides: Record<string, unknown> = {}): IHeaders => ({
      schema_version: Buffer.from('1'),
      organization_id: Buffer.from(ORG_A),
      request_id: Buffer.from('req-inbound-1'),
      service_name: Buffer.from('orqentra-ingest'),
      produced_at: Buffer.from('2026-09-29T10:00:00.123Z'),
      event_id: Buffer.from('evt-00000000-0000-4000-8000-000000000001'),
      event_type_fence_generation: Buffer.from('9007199254740993'),
      ...overrides,
    }) as IHeaders;
    const record = (
      value: Buffer | null = Buffer.from(JSON.stringify(body())),
      headers: IHeaders | undefined = envelopeHeaders(),
    ): RawKafkaRecord => ({ ...COORDS, value, headers });

    const onlyDlq = () => {
      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(opts.topic).toBe(DLQ);
      return opts;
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
        refused_by: 'orqentra-validate',
        source_topic: 'orqentra.raw.events.erp',
        source_partition: 3,
        source_offset: '1234',
        source_key: null,
        organization_id: null,
        organization_verified: false,
        connector_id: null,
        source_event_id: null,
        source_idempotency_key: null,
      });
      expect(opts.key).toBe('orqentra.raw.events.erp:3:1234');
      expect(Object.keys(opts.headers).sort()).toEqual(
        ['failure_reason', 'produced_at', 'request_id', 'schema_version', 'service_name'],
      ); // no organization_id header at all — never "unknown"
      expect(opts.headers.service_name).toBe('orqentra-validate');
      expect(opts.headers.schema_version).toBe('1');
      expect(opts.headers.produced_at).toBe(dlq.refused_at);
    };
    const expectNoBodyWork = () => {
      expect(existsMock).not.toHaveBeenCalled();
      expect(contractLookupMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
    };

    it('a valid record is validated exactly as before: same body, same key, the inbound request_id verbatim', async () => {
      const event = body();
      await service.handleRecord(record(Buffer.from(JSON.stringify(event))));

      const opts = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(publishMock).toHaveBeenCalledTimes(1);
      expect(opts.topic).toBe('orqentra.pipeline.validated');
      expect(opts.key).toBe(`${ORG_A}:${event.connector_id}`);
      const { is_late_arrival, validation_time, ...rest } = opts.value as Record<string, unknown>;
      expect(rest).toEqual(event);
      expect(typeof is_late_arrival).toBe('boolean');
      expect(typeof validation_time).toBe('string');
      expect(opts.headers.request_id).toBe('req-inbound-1');
      expect(opts.headers.organization_id).toBe(ORG_A);
      expect(existsMock).toHaveBeenCalledTimes(1);
      expect(markProcessedMock).toHaveBeenCalledTimes(1);
    });

    it('a NULL Kafka value → MESSAGE_VALUE_MISSING, never read as an empty object', async () => {
      await service.handleRecord(record(null));

      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe('MESSAGE_VALUE_MISSING');
      expect(opts.value).not.toHaveProperty('raw_event');
      expect((opts.value as any).failure_detail_code).toBeNull();
      expectCanonicalUnverified(opts);
      expectNoBodyWork();
    });

    it.each<[string, Buffer]>([
      ['not JSON', Buffer.from('{"organization_id": CANARY-JSON-TEXT')],
      ['empty', Buffer.alloc(0)],
      ['invalid UTF-8', Buffer.from([0x7b, 0x22, 0xff, 0x22, 0x3a, 0x31, 0x7d])],
    ])('a value that is %s → MESSAGE_NOT_JSON, text neither copied nor logged', async (_label, value) => {
      const logs = captureLogs();
      await service.handleRecord(record(value));

      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe('MESSAGE_NOT_JSON');
      expect(opts.value).not.toHaveProperty('raw_event');
      expectCanonicalUnverified(opts);
      expect(JSON.stringify(opts)).not.toContain('CANARY');
      expect(logs.text()).not.toContain('CANARY');
      expectNoBodyWork();
      logs.restore();
    });

    it('a JSON null literal with a valid envelope is a BODY failure (SCHEMA_VALIDATION_FAILED), not a missing value', async () => {
      await service.handleRecord(record(Buffer.from('null')));
      expect((onlyDlq().value as any).failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
    });

    it.each<[string, Record<string, unknown>, string, string]>([
      ['a missing header', { request_id: undefined }, 'ENVELOPE_HEADER_MISSING', 'request_id'],
      ['a null header', { produced_at: null }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
      ['an empty header', { organization_id: Buffer.alloc(0) }, 'ENVELOPE_HEADER_MALFORMED', 'organization_id'],
      ['a repeated header', { service_name: [Buffer.from('orqentra-ingest'), Buffer.from('orqentra-ingest')] }, 'ENVELOPE_HEADER_MALFORMED', 'service_name'],
      ['schema_version "1.0"', { schema_version: Buffer.from('1.0') }, 'ENVELOPE_VERSION_UNSUPPORTED', 'schema_version'],
      ['another producer', { service_name: Buffer.from('orqentra-validate') }, 'ENVELOPE_PRODUCER_UNEXPECTED', 'service_name'],
      ['a malformed produced_at', { produced_at: Buffer.from('2026-09-29T10:00:00Z') }, 'ENVELOPE_HEADER_MALFORMED', 'produced_at'],
      ['an uppercase organization_id', { organization_id: Buffer.from(ORG_A.toUpperCase()) }, 'ENVELOPE_HEADER_MALFORMED', 'organization_id'],
      // H1c-F5: the raw fence is structural. Malformed or repeated is refused before connector contract lookup.
      ['a fence of zero', { event_type_fence_generation: Buffer.from('0') }, 'ENVELOPE_HEADER_MALFORMED', 'event_type_fence_generation'],
      ['a fence with a leading zero', { event_type_fence_generation: Buffer.from('01') }, 'ENVELOPE_HEADER_MALFORMED', 'event_type_fence_generation'],
      ['a fence above BIGINT', { event_type_fence_generation: Buffer.from('9223372036854775808') }, 'ENVELOPE_HEADER_MALFORMED', 'event_type_fence_generation'],
      ['a repeated fence', { event_type_fence_generation: [Buffer.from('1'), Buffer.from('1')] }, 'ENVELOPE_HEADER_MALFORMED', 'event_type_fence_generation'],
      ['an empty fence', { event_type_fence_generation: Buffer.alloc(0) }, 'ENVELOPE_HEADER_MALFORMED', 'event_type_fence_generation'],
      ['a missing fence (a pre-F4 raw record)', { event_type_fence_generation: undefined }, 'ENVELOPE_HEADER_MISSING', 'event_type_fence_generation'],
    ])('%s → DLQ %s before dedup, lookup, publication or mark', async (_label, override, reason, code) => {
      await service.handleRecord(record(undefined, envelopeHeaders(override)));

      const opts = onlyDlq();
      expect((opts.value as any).failure_reason).toBe(reason);
      expect((opts.value as any).failure_detail_code).toBe(code);
      expectCanonicalUnverified(opts);
      expectNoBodyWork();
    });

    it.each(['request_id', 'organization_id', 'schema_version', 'service_name', 'produced_at', 'event_type_fence_generation'])(
      'a header whose KEY is absent (as KafkaJS delivers a missing header) — %s — is never filled in from the body',
      async (name) => {
        const headers = envelopeHeaders() as Record<string, unknown>;
        delete headers[name];
        await service.handleRecord(record(undefined, headers as IHeaders));

        const opts = onlyDlq();
        const dlq = opts.value as any;
        expect(dlq.failure_reason).toBe('ENVELOPE_HEADER_MISSING');
        expect(dlq.failure_detail_code).toBe(name);
        expectCanonicalUnverified(opts);
        expectNoBodyWork();
      },
    );

    it('a body refusal whose body names the verified header organization carries it as VERIFIED — and nothing else from the body', async () => {
      await service.handleRecord(record(Buffer.from(JSON.stringify(
        body({ arrival_lag_sec: 'late', payload: { note: 'CANARY-PAYLOAD' }, source_raw: 'CANARY-SOURCE-RAW' }),
      ))));

      const opts = onlyDlq();
      const dlq = opts.value as any;
      expect(dlq.failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expect(dlq.failure_detail_code).toBe('body.arrival_lag_sec');
      expect(opts.headers.organization_id).toBe(ORG_A);
      expect(dlq.organization_id).toBe(ORG_A);
      expect(dlq.organization_verified).toBe(true);
      expect(dlq.connector_id).toBeNull(); // the body failed its schema: none of its other values are promoted
      expect(dlq.source_event_id).toBeNull();
      expect(dlq.source_idempotency_key).toBeNull();
      expect(dlq.source_request_id).toBe('req-inbound-1');
      expect(opts.key).toBe('orqentra.raw.events.erp:3:1234');
      expect(dlq).not.toHaveProperty('raw_event');
      expect(JSON.stringify(opts)).not.toContain('CANARY'); // no payload, no source_raw, no parsed event
    });

    it('a body refusal with NO body organization is unverified, even though the header organization was valid', async () => {
      await service.handleRecord(record(Buffer.from(JSON.stringify(body({ organization_id: undefined })))));

      const opts = onlyDlq();
      expect((opts.value as any).failure_detail_code).toBe('body.organization_id');
      expect(opts.headers).not.toHaveProperty('organization_id');
      expect((opts.value as any).organization_verified).toBe(false);
      expect((opts.value as any).organization_id).toBeNull();
    });

    it('header Org A / body Org B → ENVELOPE_ORGANIZATION_MISMATCH, asserting NEITHER organization', async () => {
      await service.handleRecord(record(Buffer.from(JSON.stringify(body({ organization_id: ORG_B })))));

      const opts = onlyDlq();
      const dlq = opts.value as any;
      expect(dlq.failure_reason).toBe('ENVELOPE_ORGANIZATION_MISMATCH');
      expect(dlq.failure_detail_code).toBe('organization_id');
      expectCanonicalUnverified(opts);
      expect(JSON.stringify(opts)).not.toContain(ORG_A); // neither side, anywhere — key, headers or body
      expect(JSON.stringify(opts)).not.toContain(ORG_B);
      expect(opts.headers.request_id).toBe('req-inbound-1');
      expect(dlq.source_request_id).toBe('req-inbound-1');
      expectNoBodyWork();
    });

    it.each<[string, Record<string, unknown>]>([
      ['missing', { organization_id: undefined }],
      ['null', { organization_id: null }],
      ['a number', { organization_id: 42 }],
      ['an object', { organization_id: { id: ORG_A } }],
    ])('a body organization_id that is %s is SCHEMA_VALIDATION_FAILED — never called a mismatch', async (_label, override) => {
      await service.handleRecord(record(Buffer.from(JSON.stringify(body(override)))));

      const dlq = onlyDlq().value as any;
      expect(dlq.failure_reason).toBe('SCHEMA_VALIDATION_FAILED');
      expectNoBodyWork();
    });

    it('a structural refusal reuses the inbound request_id when that header alone is canonical', async () => {
      await service.handleRecord(record(undefined, envelopeHeaders({ schema_version: Buffer.from('2') })));
      expect(onlyDlq().headers.request_id).toBe('req-inbound-1');
    });

    it.each<[string, unknown]>([
      ['missing', undefined],
      ['malformed', Buffer.from('bad id, with spaces')],
    ])('with a %s inbound request_id the DLQ record gets its OWN minted id; the event is not repaired', async (_label, value) => {
      await service.handleRecord(record(undefined, envelopeHeaders({ request_id: value })));

      const opts = onlyDlq();
      expect(opts.headers.request_id).toMatch(UUID_V4); // the DLQ record's own id ...
      expect((opts.value as any).source_request_id).toBeNull(); // ... never recorded as the source's
      expect((opts.value as any).failure_reason).toBe(value === undefined ? 'ENVELOPE_HEADER_MISSING' : 'ENVELOPE_HEADER_MALFORMED');
      expect(JSON.stringify(opts)).not.toContain('bad id');
      expectNoBodyWork();
    });

    it('a DLQ publish failure on a structural refusal PROPAGATES — the record is redelivered, never skipped', async () => {
      publishMock.mockRejectedValueOnce(new Error('dlq unavailable'));

      await expect(service.handleRecord(record(null))).rejects.toThrow('dlq unavailable');
      await expect(
        service.handleRecord(record(undefined, envelopeHeaders({ schema_version: Buffer.from('1.0') }))),
      ).resolves.toBeUndefined();
      expectNoBodyWork();
    });

    it('never logs or copies a malformed header value', async () => {
      const logs = captureLogs();
      await service.handleRecord(record(undefined, envelopeHeaders({ service_name: Buffer.from('CANARY-SERVICE value') })));
      await service.handleRecord(record(undefined, envelopeHeaders({ organization_id: Buffer.from('CANARY-ORG') })));
      await service.handleRecord(record(undefined, envelopeHeaders({ request_id: Buffer.from('CANARY request') })));

      for (const call of publishMock.mock.calls) {
        const opts = call[0] as KafkaPublishOptions;
        expect(JSON.stringify(opts)).not.toContain('CANARY');
      }
      expect(logs.text()).not.toContain('CANARY');
      logs.restore();
    });
  });

  // ── Runtime event-type enforcement, MOUNTED (E3) ─────────────────────────────────────────────────────────
  //
  // The E2 lookup, carrier reader and pure decision are the ONLY declaration path. The lookup double here returns
  // the closed E2 results (or throws ConnectorContractLookupFailed); the real PostgreSQL lookup is proved mounted in
  // event-type-enforcement.integration.spec.ts.

  describe('event-type contract enforcement (E3)', () => {
    const ORG = '0e300000-0000-4000-8000-0000000000a1';
    const CONN = '0e30c000-0000-4000-8000-0000000000a1';
    const event = (overrides: Partial<RawEvent> = {}) =>
      buildRawEvent({ organization_id: ORG, connector_id: CONN, ...overrides });
    const dlqValue = () => {
      expect(publishMock).toHaveBeenCalledTimes(1);
      const opts: KafkaPublishOptions = publishMock.mock.calls[0][0];
      expect(opts.topic).toBe('orqentra.dlq.pipeline');
      return opts.value as Record<string, unknown>;
    };

    it('looks the contract up with EXACTLY (verified organization, body connector id, raw fence generation), once', async () => {
      await validateBody(event(), 'req-1');
      expect(contractLookupMock).toHaveBeenCalledTimes(1);
      expect(contractLookupMock).toHaveBeenCalledWith(ORG, CONN, '9007199254740993');
      expect(typeof contractLookupMock.mock.calls[0][2]).toBe('string');
    });

    it('a declared event: lookup → validated publish → mark', async () => {
      await validateBody(event(), 'req-1');
      expect(publishMock.mock.calls[0][0].topic).toBe('orqentra.pipeline.validated');
      expect(contractLookupMock.mock.invocationCallOrder[0]).toBeLessThan(publishMock.mock.invocationCallOrder[0]);
      expect(publishMock.mock.invocationCallOrder[0]).toBeLessThan(markProcessedMock.mock.invocationCallOrder[0]);
    });

    it.each<[string, unknown]>([
      ['an undeclared type', { _source_event_type: 'order_deleted' }],
      ['a case variant', { _source_event_type: 'ORDER_CREATED' }],
      ['a padded variant', { _source_event_type: ' order_created' }],
      ['a whitespace-only literal', { _source_event_type: '   ' }],
      ['a missing carrier', { order_id: 'x' }],
      ['an empty carrier', { _source_event_type: '' }],
      ['a non-string carrier', { _source_event_type: 42 }],
      ['a null carrier', { _source_event_type: null }],
      ['a non-object payload', 'order_created'],
      ['an array payload', [{ _source_event_type: 'order_created' }]],
    ])('%s → DLQ CONNECTOR_UNKNOWN_EVENT_TYPE / event_type_contract; lookup → DLQ → mark', async (_l, payload) => {
      await validateBody(event({ payload: payload as Record<string, unknown> }), 'req-1');
      const value = dlqValue();
      expect(value).toMatchObject({
        refused_by: 'orqentra-validate',
        failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE',
        failure_detail_code: 'event_type_contract',
        organization_id: ORG,
        organization_verified: true,
        connector_id: CONN,
      });
      expect(contractLookupMock.mock.invocationCallOrder[0]).toBeLessThan(publishMock.mock.invocationCallOrder[0]);
      expect(publishMock.mock.invocationCallOrder[0]).toBeLessThan(markProcessedMock.mock.invocationCallOrder[0]);
    });

    it('NO source_raw FALLBACK: a declared type only in source_raw is refused', async () => {
      await validateBody(event({ source_raw: 'order_created', payload: { order_id: 'x' } }), 'req-1');
      expect(dlqValue().failure_detail_code).toBe('event_type_contract');
    });

    it.each<[string, ConnectorContractLookupResult]>([
      ['NotFound (missing, foreign or hidden by RLS)', CONTRACT_NOT_FOUND],
      ['an EMPTY stored declaration (no longer "accept all")', contractFromRow('sap', [])],
      ['a malformed stored declaration', contractFromRow('sap', [{ event_type: '' }])],
      ['the V007 object default', contractFromRow('sap', {})],
    ])('%s → DLQ CONNECTOR_UNKNOWN_EVENT_TYPE / connector_contract', async (_l, contract) => {
      contractLookupMock.mockResolvedValue(contract);
      await validateBody(event(), 'req-1');
      expect(dlqValue()).toMatchObject({ failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE', failure_detail_code: 'connector_contract' });
    });

    it('H1c-F5: an UNKNOWN generation → DLQ CONNECTOR_UNKNOWN_EVENT_TYPE / connector_contract; lookup → DLQ → mark', async () => {
      const logs = captureLogs();
      contractLookupMock.mockResolvedValue(generationUnknown('sap'));
      await validateBody(event(), 'req-1');
      const value = dlqValue();
      expect(value).toMatchObject({
        failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE',
        failure_detail_code: 'connector_contract',
        organization_id: ORG,
        organization_verified: true,
        connector_id: CONN,
      });
      expect(contractLookupMock.mock.invocationCallOrder[0]).toBeLessThan(publishMock.mock.invocationCallOrder[0]);
      expect(publishMock.mock.invocationCallOrder[0]).toBeLessThan(markProcessedMock.mock.invocationCallOrder[0]);
      expect(logs.text()).toContain('"refusal_cause":"fence_generation_unknown"');
      // The generation is never echoed: not in the DLQ record, its headers, or any log line.
      expect(JSON.stringify(publishMock.mock.calls)).not.toContain('9007199254740993');
      expect(logs.text()).not.toContain('9007199254740993');
      logs.restore();
    });

    it('H1c-F5: the CURRENT declaration never rescues an event — the decision uses only what the generation lookup returned', async () => {
      // The lookup double answers for the event generation; there is no second lookup and no current-declaration read.
      contractLookupMock.mockResolvedValue(declaring('order_created'));
      await validateBody(event({ payload: { _source_event_type: 'order_shipped' } }), 'req-1');
      expect(contractLookupMock).toHaveBeenCalledTimes(1);
      expect(dlqValue()).toMatchObject({ failure_detail_code: 'event_type_contract' });
    });

    it('H1c-F5: the validated record carries no fence — body unchanged, the five pipeline headers + event_id only', async () => {
      const logs = captureLogs();
      await validateBody(event(), 'req-1');
      const opts = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect(opts.topic).toBe('orqentra.pipeline.validated');
      expect(Object.keys(opts.headers).sort()).toEqual(['event_id', 'organization_id', 'produced_at', 'request_id', 'schema_version', 'service_name']);
      expect(JSON.stringify(opts)).not.toContain('9007199254740993');
      expect(JSON.stringify(opts)).not.toContain('fence');
      expect(logs.text()).not.toContain('9007199254740993');
      logs.restore();
    });

    it('two NotFound refusals are identical apart from per-record identity fields', async () => {
      contractLookupMock.mockResolvedValue(CONTRACT_NOT_FOUND);
      const strip = (v: Record<string, unknown>) => {
        const { dlq_event_id: _a, refused_at: _b, source_event_id: _c, ...rest } = v;
        return rest;
      };
      await validateBody(event({ event_id: '0e30e000-0000-4000-8000-000000000001' }), 'req-1');
      await validateBody(event({ event_id: '0e30e000-0000-4000-8000-000000000002' }), 'req-1');
      const [a, b] = publishMock.mock.calls.map((c) => strip(c[0].value as Record<string, unknown>));
      expect(a).toEqual(b);
    });

    describe('a contract-lookup INFRASTRUCTURE failure is never a refusal', () => {
      it.each(['connect', 'begin', 'statement', 'row_shape', 'rollback'] as const)(
        '%s failure → THROWS the same error; no publish, no DLQ, no mark; closed log only',
        async (failure) => {
          const logs = captureLogs();
          const thrown = new ConnectorContractLookupFailed(failure);
          contractLookupMock.mockRejectedValue(thrown);

          const outcome = await validateBody(event(), 'req-1').then(() => 'resolved', (e: unknown) => e);
          expect(outcome).toBe(thrown);
          expect(publishMock).not.toHaveBeenCalled();
          expect(markProcessedMock).not.toHaveBeenCalled();
          expect(logs.text()).toContain(`"lookup_failure":"${failure}"`);
          expect(logs.text()).not.toContain('CONNECTOR_UNKNOWN_EVENT_TYPE');
          logs.restore();
        },
      );

      it('an unexpected error type also propagates unchanged, and its text never reaches a log', async () => {
        const logs = captureLogs();
        contractLookupMock.mockRejectedValue(new Error('CANARY-PG-ERROR password=hunter2 host=db.internal'));
        await expect(validateBody(event(), 'req-1')).rejects.toThrow('CANARY-PG-ERROR');
        expect(publishMock).not.toHaveBeenCalled();
        expect(markProcessedMock).not.toHaveBeenCalled();
        expect(logs.text()).toContain('"lookup_failure":"unexpected"');
        expect(logs.text()).not.toContain('CANARY');
        expect(logs.text()).not.toContain('hunter2');
        logs.restore();
      });

      it('at the RECORD boundary (handleRecord) the failure also throws — so KafkaJS commits nothing', async () => {
        contractLookupMock.mockRejectedValue(new ConnectorContractLookupFailed('connect'));
        await expect(
          service.handleRecord({
            ...SOURCE,
            value: Buffer.from(JSON.stringify(event())),
            headers: {
              schema_version: Buffer.from('1'),
              organization_id: Buffer.from(ORG),
              request_id: Buffer.from('0e30f000-0000-4000-8000-000000000001'),
              service_name: Buffer.from('orqentra-ingest'),
              produced_at: Buffer.from('2026-06-07T10:00:00.000Z'),
              event_type_fence_generation: Buffer.from('3'),
            },
          }),
        ).rejects.toBeInstanceOf(ConnectorContractLookupFailed);
        expect(contractLookupMock).toHaveBeenCalledWith(ORG, CONN, '3');
        expect(publishMock).not.toHaveBeenCalled();
        expect(markProcessedMock).not.toHaveBeenCalled();
      });
    });

    it('a DLQ publish failure on a declaration refusal → throws, NO mark', async () => {
      publishMock.mockRejectedValueOnce(new Error('dlq unavailable'));
      await expect(validateBody(event({ payload: { _source_event_type: 'order_deleted' } }), 'req-1')).rejects.toThrow('dlq unavailable');
      expect(markProcessedMock).not.toHaveBeenCalled();
    });

    it('PRIVACY: no event type, payload, source_raw or declaration reaches the DLQ record or any log', async () => {
      const logs = captureLogs();
      contractLookupMock.mockResolvedValue(
        contractFromRow('sap', [{ event_type: 'CANARY-DECLARED-TYPE', default_category: 'CANARY-DECLARATION' }]),
      );
      await validateBody(
        event({
          source_raw: 'CANARY-SOURCE-RAW',
          payload: { _source_event_type: 'CANARY-EVENT-TYPE', secret_field: 'CANARY-PAYLOAD' },
        }),
        'req-1',
      );
      const dlq = publishMock.mock.calls[0][0] as KafkaPublishOptions;
      expect((dlq.value as Record<string, unknown>).failure_detail_code).toBe('event_type_contract');
      expect(JSON.stringify(dlq)).not.toContain('CANARY');
      expect(logs.text()).toContain('"refusal_cause":"event_type_undeclared"');
      expect(logs.text()).not.toContain('CANARY');
      logs.restore();
    });

    it('the refusal log is closed: reason, detail, cause, verified organization, canonical connector id, request id', async () => {
      const logs = captureLogs();
      contractLookupMock.mockResolvedValue(CONTRACT_NOT_FOUND);
      await validateBody(event(), 'req-1');
      const line = logs.text().split('\n').find((l) => l.includes('Event refused by the connector event-type contract'))!;
      expect(JSON.parse(line.slice(line.indexOf('{')))).toEqual({
        msg: 'Event refused by the connector event-type contract',
        failure_reason: 'CONNECTOR_UNKNOWN_EVENT_TYPE',
        failure_detail_code: 'connector_contract',
        refusal_cause: 'connector_not_found',
        organization_id: ORG,
        connector_id: CONN,
        request_id: 'req-1',
      });
      logs.restore();
    });

    it('a duplicate is skipped BEFORE the lookup (no database read for a handed-off key)', async () => {
      existsMock.mockResolvedValue(true);
      await validateBody(event(), 'req-1');
      expect(contractLookupMock).not.toHaveBeenCalled();
    });

    it('H1c-F5: a DUPLICATE with a fenced envelope is skipped (no lookup, no publish, no mark)', async () => {
      existsMock.mockResolvedValue(true);
      await service.handleRecord({
        ...SOURCE,
        value: Buffer.from(JSON.stringify(event())),
        headers: {
          schema_version: Buffer.from('1'),
          organization_id: Buffer.from(ORG),
          request_id: Buffer.from('req-dup-1'),
          service_name: Buffer.from('orqentra-ingest'),
          produced_at: Buffer.from('2026-06-07T10:00:00.000Z'),
          event_type_fence_generation: Buffer.from('2'),
        },
      });
      expect(existsMock).toHaveBeenCalledTimes(1);
      expect(contractLookupMock).not.toHaveBeenCalled();
      expect(publishMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
    });

    it.each<[string, unknown]>([
      ['missing', undefined],
      ['malformed', Buffer.from('-1')],
      ['repeated', [Buffer.from('2'), Buffer.from('2')]],
    ])('H1c-F5: a duplicate is NOT a bypass — a %s fence is refused STRUCTURALLY before the dedup check', async (_l, fence) => {
      existsMock.mockResolvedValue(true); // would be a handed-off duplicate if it got that far
      const headers: Record<string, unknown> = {
        schema_version: Buffer.from('1'),
        organization_id: Buffer.from(ORG),
        request_id: Buffer.from('req-dup-2'),
        service_name: Buffer.from('orqentra-ingest'),
        produced_at: Buffer.from('2026-06-07T10:00:00.000Z'),
      };
      if (fence !== undefined) headers.event_type_fence_generation = fence;
      await service.handleRecord({ ...SOURCE, value: Buffer.from(JSON.stringify(event())), headers: headers as IHeaders });
      expect(existsMock).not.toHaveBeenCalled();
      expect(contractLookupMock).not.toHaveBeenCalled();
      expect(markProcessedMock).not.toHaveBeenCalled();
      expect(dlqValue()).toMatchObject({
        failure_reason: fence === undefined ? 'ENVELOPE_HEADER_MISSING' : 'ENVELOPE_HEADER_MALFORMED',
        failure_detail_code: 'event_type_fence_generation',
        organization_verified: false,
      });
    });
  });
});
