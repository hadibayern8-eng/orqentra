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
  let setNxExMock: jest.Mock;
  let contractLookupMock: jest.Mock;

  beforeEach(async () => {
    publishMock = jest.fn().mockResolvedValue(undefined);
    setNxExMock = jest.fn().mockResolvedValue(true); // default: new event
    contractLookupMock = jest.fn().mockResolvedValue(DEFAULT_CONTRACT);

    const module: TestingModule = await Test.createTestingModule({
      providers: [
        ValidationService,
        { provide: KafkaProducerService, useValue: { publish: publishMock } },
        { provide: RedisService, useValue: { setNxEx: setNxExMock } },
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
      expect(setNxExMock).not.toHaveBeenCalled();
    });
  });

  // ── Duplicate events ──────────────────────────────────────────────────────

  describe('duplicate event handling', () => {
    it('skips a duplicate event without publishing to Kafka or DLQ', async () => {
      setNxExMock.mockResolvedValue(false); // Redis key already exists

      await service.validate(buildRawEvent(), 'req-1');

      expect(publishMock).not.toHaveBeenCalled();
    });

    it('calls Redis SETNX with the correct dedup key', async () => {
      const event = buildRawEvent({ source_idempotency_key: 'b'.repeat(64) });
      await service.validate(event, 'req-1');

      expect(setNxExMock).toHaveBeenCalledWith(`dedup:${'b'.repeat(64)}`, expect.any(Number));
    });

    it('does not call connector contract lookup for a duplicate', async () => {
      setNxExMock.mockResolvedValue(false);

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
});
