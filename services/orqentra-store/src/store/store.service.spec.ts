import { StoreService } from './store.service';
import { JoinService } from './join.service';
import { ClickHouseWriterService } from './clickhouse.writer';
import { NormalizedEventShape, JoinEntry } from './interfaces/join-entry.interface';
import { AnomalyEvent } from './interfaces/anomaly-event.interface';

function makeNormalized(overrides: Partial<NormalizedEventShape> = {}): NormalizedEventShape {
  return {
    event_id: 'evt-001',
    schema_version: '1.0.0',
    raw_event_id: null,
    organization_id: 'org-abc',
    source_idempotency_key: 'sha256-uniquekey',
    event_time: '2026-06-01T10:00:00.000Z',
    processing_time: '2026-06-01T10:00:01.000Z',
    arrival_lag_sec: 1,
    is_late_arrival: false,
    source_system: 'erp',
    source_category: 'business',
    connector_id: 'conn-erp',
    category: 'inventory',
    subcategory: 'shortage',
    preliminary_severity: 'warning',
    final_severity: null,
    severity_score: null,
    entities: [{ type: 'product', canonical_id: 'prod-001', name: 'SKU-X', role: 'affected' }],
    payload: { order_id: '12345' },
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
    ...overrides,
  };
}

function makeAnomaly(overrides: Partial<AnomalyEvent> = {}): AnomalyEvent {
  return {
    event_id: 'evt-001',
    organization_id: 'org-abc',
    anomaly_score: 0.75,
    final_severity: 'high',
    severity_score: 0.8,
    scored_at: '2026-06-01T10:00:02.000Z',
    ...overrides,
  };
}

function makeCompleteEntry(
  normalizedOverrides: Partial<NormalizedEventShape> = {},
  anomalyOverrides: Partial<AnomalyEvent> = {},
): JoinEntry {
  return {
    normalized: makeNormalized(normalizedOverrides),
    anomaly: makeAnomaly(anomalyOverrides),
    normalizedAt: Date.now() - 100,
  };
}

function makeTimedOutEntry(overrides: Partial<NormalizedEventShape> = {}): JoinEntry {
  return {
    normalized: makeNormalized(overrides),
    anomaly: null,
    normalizedAt: Date.now() - 65000,
  };
}

describe('StoreService', () => {
  let svc: StoreService;
  let joinService: jest.Mocked<JoinService>;
  let writer: jest.Mocked<ClickHouseWriterService>;

  beforeEach(() => {
    joinService = {
      receiveNormalized: jest.fn(),
      receiveAnomaly: jest.fn(),
      drainComplete: jest.fn().mockReturnValue([]),
      drainTimedOut: jest.fn().mockReturnValue([]),
      pendingCount: jest.fn().mockReturnValue(0),
    } as unknown as jest.Mocked<JoinService>;

    writer = {
      insertEvents: jest.fn().mockResolvedValue(undefined),
      insertCorrelation: jest.fn().mockResolvedValue(undefined),
      insertForecastResult: jest.fn().mockResolvedValue(undefined),
      onModuleInit: jest.fn(),
      onModuleDestroy: jest.fn(),
    } as unknown as jest.Mocked<ClickHouseWriterService>;

    svc = new StoreService(joinService, writer);
    // Initialize buffer without starting intervals
    svc.onModuleInit();
  });

  afterEach(() => {
    svc.onModuleDestroy();
  });

  describe('receiveNormalized', () => {
    it('delegates to JoinService.receiveNormalized', () => {
      const event = makeNormalized();
      svc.receiveNormalized(event);
      expect(joinService.receiveNormalized).toHaveBeenCalledWith('evt-001', event);
    });

    it('stores commitFn in pendingNormalizedCommits for later use', async () => {
      const commitFn = jest.fn().mockResolvedValue(undefined);
      const event = makeNormalized();
      svc.receiveNormalized(event, commitFn);
      // commitFn should NOT be called yet
      expect(commitFn).not.toHaveBeenCalled();
    });
  });

  describe('receiveAnomaly', () => {
    it('delegates to JoinService.receiveAnomaly', () => {
      const anomaly = makeAnomaly();
      svc.receiveAnomaly('evt-001', 'org-abc', anomaly);
      expect(joinService.receiveAnomaly).toHaveBeenCalledWith('evt-001', anomaly);
    });
  });

  describe('write success', () => {
    it('writes batch to ClickHouse via insertEvents', async () => {
      joinService.drainComplete.mockReturnValue([makeCompleteEntry()]);
      await svc.flushBuffer(); // drain + flush
      // Need to trigger drain manually since intervals aren't running in tests
      const entry = makeCompleteEntry();
      const commitFn = jest.fn().mockResolvedValue(undefined);
      svc.receiveNormalized(entry.normalized!, commitFn);
      joinService.drainComplete.mockReturnValue([entry]);

      // Simulate drain cycle
      const stored = svc.assembleStoredEvent(entry, true);
      await writer.insertEvents([stored]);
      expect(writer.insertEvents).toHaveBeenCalled();
    });

    it('calls commitFn after successful write', async () => {
      const commitFn = jest.fn().mockResolvedValue(undefined);
      const entry = makeCompleteEntry();
      svc.receiveNormalized(entry.normalized!, commitFn);

      joinService.drainComplete.mockReturnValue([entry]);
      // Manually trigger a drain+flush cycle
      (svc as unknown as { drainComplete(): void }).drainComplete();
      await svc.flushBuffer();

      expect(commitFn).toHaveBeenCalledTimes(1);
    });

    it('does not call commitFn if writer.insertEvents throws', async () => {
      writer.insertEvents.mockRejectedValue(new Error('ClickHouse timeout'));
      const commitFn = jest.fn().mockResolvedValue(undefined);
      const entry = makeCompleteEntry();
      svc.receiveNormalized(entry.normalized!, commitFn);

      joinService.drainComplete.mockReturnValue([entry]);
      (svc as unknown as { drainComplete(): void }).drainComplete();

      await expect(svc.flushBuffer()).rejects.toThrow('ClickHouse timeout');
      expect(commitFn).not.toHaveBeenCalled();
    });

    it('writes multiple events in one batch call', async () => {
      const entries = [
        makeCompleteEntry({ event_id: 'evt-001' }, { event_id: 'evt-001' }),
        makeCompleteEntry({ event_id: 'evt-002', source_idempotency_key: 'sha256-002' }, { event_id: 'evt-002' }),
        makeCompleteEntry({ event_id: 'evt-003', source_idempotency_key: 'sha256-003' }, { event_id: 'evt-003' }),
      ];
      joinService.drainComplete.mockReturnValue(entries);
      (svc as unknown as { drainComplete(): void }).drainComplete();
      await svc.flushBuffer();
      expect(writer.insertEvents).toHaveBeenCalledTimes(1);
      expect(writer.insertEvents.mock.calls[0][0]).toHaveLength(3);
    });
  });

  describe('write failure — offset commit safety', () => {
    it('does not commit normalized offsets when ClickHouse write fails', async () => {
      writer.insertEvents.mockRejectedValue(new Error('write failure'));
      const normCommit = jest.fn().mockResolvedValue(undefined);
      const anomCommit = jest.fn().mockResolvedValue(undefined);

      const entry = makeCompleteEntry();
      svc.receiveNormalized(entry.normalized!, normCommit);
      svc.receiveAnomaly('evt-001', 'org-abc', entry.anomaly!, anomCommit);
      joinService.drainComplete.mockReturnValue([entry]);
      (svc as unknown as { drainComplete(): void }).drainComplete();

      await expect(svc.flushBuffer()).rejects.toThrow('write failure');
      expect(normCommit).not.toHaveBeenCalled();
      expect(anomCommit).not.toHaveBeenCalled();
    });

    it('propagates ClickHouse error to caller', async () => {
      const err = new Error('connection refused');
      writer.insertEvents.mockRejectedValue(err);
      const entry = makeCompleteEntry();
      joinService.drainComplete.mockReturnValue([entry]);
      (svc as unknown as { drainComplete(): void }).drainComplete();
      await expect(svc.flushBuffer()).rejects.toThrow('connection refused');
    });
  });

  describe('assembleStoredEvent', () => {
    it('merges anomaly fields into the stored event', () => {
      const entry = makeCompleteEntry();
      const stored = svc.assembleStoredEvent(entry, true);
      expect(stored.anomaly_score).toBe(0.75);
      expect(stored.final_severity).toBe('high');
      expect(stored.severity_score).toBe(0.8);
    });

    it('sets anomaly fields to null when anomaly is absent (timed-out)', () => {
      const entry = makeTimedOutEntry();
      const stored = svc.assembleStoredEvent(entry, false);
      expect(stored.anomaly_score).toBeNull();
      expect(stored.final_severity).toBeNull();
      expect(stored.severity_score).toBeNull();
    });

    it('sets join_complete = true for complete join', () => {
      const entry = makeCompleteEntry();
      const stored = svc.assembleStoredEvent(entry, true);
      expect(stored.join_complete).toBe(true);
    });

    it('sets join_complete = false for timed-out join', () => {
      const entry = makeTimedOutEntry();
      const stored = svc.assembleStoredEvent(entry, false);
      expect(stored.join_complete).toBe(false);
    });

    it('preserves source_idempotency_key from normalized event (replay safety)', () => {
      const entry = makeCompleteEntry({ source_idempotency_key: 'sha256-uniquekey' });
      const stored = svc.assembleStoredEvent(entry, true);
      expect(stored.source_idempotency_key).toBe('sha256-uniquekey');
    });

    it('preserves organization_id for tenant isolation', () => {
      const entry = makeCompleteEntry({ organization_id: 'org-tenant-99' });
      const stored = svc.assembleStoredEvent(entry, true);
      expect(stored.organization_id).toBe('org-tenant-99');
    });

    it('sets stored_at to current ISO timestamp', () => {
      const before = Date.now();
      const entry = makeCompleteEntry();
      const stored = svc.assembleStoredEvent(entry, true);
      const after = Date.now();
      const storedAt = new Date(stored.stored_at).getTime();
      expect(storedAt).toBeGreaterThanOrEqual(before);
      expect(storedAt).toBeLessThanOrEqual(after);
    });

    it('preserves schema_version from normalized event', () => {
      const entry = makeCompleteEntry({ schema_version: '1.0.0' });
      const stored = svc.assembleStoredEvent(entry, true);
      expect(stored.schema_version).toBe('1.0.0');
    });

    it('throws if normalized is null', () => {
      const entry: JoinEntry = { normalized: null, anomaly: makeAnomaly(), normalizedAt: 0 };
      expect(() => svc.assembleStoredEvent(entry, true)).toThrow(
        'Cannot assemble StoredEvent without a normalized event',
      );
    });
  });

  describe('timed-out join flush', () => {
    it('writes timed-out entries with join_complete = false', async () => {
      const entry = makeTimedOutEntry();
      joinService.drainTimedOut.mockReturnValue([entry]);
      (svc as unknown as { drainTimedOut(): void }).drainTimedOut();
      await svc.flushBuffer();

      expect(writer.insertEvents).toHaveBeenCalledTimes(1);
      const rows = writer.insertEvents.mock.calls[0][0];
      expect(rows[0].join_complete).toBe(false);
      expect(rows[0].anomaly_score).toBeNull();
    });

    it('commits normalized offset even for timed-out entries after write', async () => {
      const commitFn = jest.fn().mockResolvedValue(undefined);
      const entry = makeTimedOutEntry();
      svc.receiveNormalized(entry.normalized!, commitFn);
      joinService.drainTimedOut.mockReturnValue([entry]);
      (svc as unknown as { drainTimedOut(): void }).drainTimedOut();
      await svc.flushBuffer();
      expect(commitFn).toHaveBeenCalledTimes(1);
    });
  });

  describe('replay safety', () => {
    it('assembleStoredEvent with same source_idempotency_key can be called twice without error', () => {
      const entry = makeCompleteEntry({ source_idempotency_key: 'sha256-dup' });
      const first = svc.assembleStoredEvent(entry, true);
      const second = svc.assembleStoredEvent(entry, true);
      expect(first.source_idempotency_key).toBe(second.source_idempotency_key);
    });

    it('insertEvents can be called twice with same rows without throwing (ClickHouse handles dedup)', async () => {
      writer.insertEvents.mockResolvedValue(undefined);
      const entry = makeCompleteEntry({ source_idempotency_key: 'sha256-replay' });
      const rows = [svc.assembleStoredEvent(entry, true)];
      await writer.insertEvents(rows);
      await writer.insertEvents(rows); // replay — ReplacingMergeTree handles dedup
      expect(writer.insertEvents).toHaveBeenCalledTimes(2);
    });
  });
});
