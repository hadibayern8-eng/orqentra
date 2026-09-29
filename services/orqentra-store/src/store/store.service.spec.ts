import { StoreService } from './store.service';
import { JoinService } from './join.service';
import { ClickHouseWriterService } from './clickhouse.writer';
import { NormalizedEventShape, JoinEntry } from './interfaces/join-entry.interface';
import { AnomalyEvent } from './interfaces/anomaly-event.interface';
import { HandleSink, SourceHandle } from './partition-commit-tracker';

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
  handles: { normalized?: SourceHandle[]; anomaly?: SourceHandle[] } = {},
): JoinEntry {
  return {
    normalized: makeNormalized(normalizedOverrides),
    anomaly: makeAnomaly(anomalyOverrides),
    normalizedAt: Date.now() - 100,
    anomalyAt: Date.now() - 50,
    normalizedHandles: handles.normalized ?? [],
    anomalyHandles: handles.anomaly ?? [],
  };
}

function makeTimedOutEntry(overrides: Partial<NormalizedEventShape> = {}, handles: SourceHandle[] = []): JoinEntry {
  return {
    normalized: makeNormalized(overrides),
    anomaly: null,
    normalizedAt: Date.now() - 65000,
    anomalyAt: 0,
    normalizedHandles: handles,
    anomalyHandles: [],
  };
}

/** A recording sink: which source records were marked done, in order. */
function makeSink(): { sink: HandleSink; completed: string[] } {
  const completed: string[] = [];
  return { sink: { complete: (h) => completed.push(`${h.topic}@${h.offset}`) }, completed };
}

function handle(sink: HandleSink, topic: string, offset: string): SourceHandle {
  return { topic, partition: 0, offset, epoch: 1, sink };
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
      drainOrphanAnomalies: jest.fn().mockReturnValue([]),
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
    svc.onModuleInit();
  });

  afterEach(async () => {
    await svc.onModuleDestroy();
  });

  const drainComplete = () => (svc as unknown as { drainComplete(): void }).drainComplete();
  const drainTimedOut = () => (svc as unknown as { drainTimedOut(): void }).drainTimedOut();
  const drainOrphans = () => (svc as unknown as { drainOrphanAnomalies(): void }).drainOrphanAnomalies();
  const bufferSize = () => (svc as unknown as { buffer: { size(): number } }).buffer.size();

  describe('receive', () => {
    it('delegates a normalized event and its source handle to the join window', () => {
      const { sink } = makeSink();
      const h = handle(sink, 'norm', '7');
      const event = makeNormalized();
      svc.receiveNormalized(event, h);
      expect(joinService.receiveNormalized).toHaveBeenCalledWith('evt-001', event, h);
    });

    it('delegates an anomaly and its source handle to the join window', () => {
      const { sink } = makeSink();
      const h = handle(sink, 'anom', '3');
      const anomaly = makeAnomaly();
      svc.receiveAnomaly('evt-001', 'org-abc', anomaly, h);
      expect(joinService.receiveAnomaly).toHaveBeenCalledWith('evt-001', anomaly, h);
    });
  });

  describe('handles complete ONLY after a successful ClickHouse write', () => {
    it('a joined row completes BOTH streams source records after the write succeeds', async () => {
      const { sink, completed } = makeSink();
      const entry = makeCompleteEntry({}, {}, { normalized: [handle(sink, 'norm', '5')], anomaly: [handle(sink, 'anom', '9')] });
      joinService.drainComplete.mockReturnValue([entry]);
      drainComplete();
      await svc.flushBuffer();

      expect(writer.insertEvents).toHaveBeenCalledTimes(1);
      expect(completed).toEqual(['norm@5', 'anom@9']);
    });

    it('nothing is marked done while the write is still in flight', async () => {
      const { sink, completed } = makeSink();
      let release!: () => void;
      writer.insertEvents.mockImplementationOnce(() => new Promise<void>((r) => (release = r)));
      joinService.drainComplete.mockReturnValue([makeCompleteEntry({}, {}, { normalized: [handle(sink, 'norm', '1')] })]);
      drainComplete();
      const flushing = svc.flushBuffer();
      await new Promise((r) => setImmediate(r));

      expect(writer.insertEvents).toHaveBeenCalledTimes(1);
      expect(completed).toEqual([]); // the write has not resolved
      release();
      await flushing;
      expect(completed).toEqual(['norm@1']);
    });

    it('a failed write completes NO handle and RETAINS the row, which is retried and then completes', async () => {
      const { sink, completed } = makeSink();
      writer.insertEvents.mockRejectedValueOnce(new Error('ClickHouse timeout'));
      joinService.drainComplete.mockReturnValue([makeCompleteEntry({}, {}, { normalized: [handle(sink, 'norm', '4')], anomaly: [handle(sink, 'anom', '2')] })]);
      drainComplete();
      joinService.drainComplete.mockReturnValue([]);

      await svc.flushBuffer(); // resolves - never rejects - after the failed attempt
      expect(completed).toEqual([]);
      expect(bufferSize()).toBe(1); // retained, not dropped

      await new Promise((r) => setTimeout(r, 450)); // the first retry fires at 200 ms
      expect(writer.insertEvents).toHaveBeenCalledTimes(2);
      expect(writer.insertEvents.mock.calls[1][0].map((r) => r.event_id)).toEqual(['evt-001']); // the same row
      expect(completed).toEqual(['norm@4', 'anom@2']);
      expect(bufferSize()).toBe(0);
    });

    it('a normalized event that timed out without an anomaly completes only its normalized records', async () => {
      const { sink, completed } = makeSink();
      joinService.drainTimedOut.mockReturnValue([makeTimedOutEntry({}, [handle(sink, 'norm', '8')])]);
      drainTimedOut();
      await svc.flushBuffer();

      const rows = writer.insertEvents.mock.calls[0][0];
      expect(rows[0].join_complete).toBe(false);
      expect(rows[0].anomaly_score).toBeNull();
      expect(completed).toEqual(['norm@8']);
    });

    it('replayed duplicates of one event_id complete EVERY accumulated source record', async () => {
      const { sink, completed } = makeSink();
      joinService.drainComplete.mockReturnValue([makeCompleteEntry({}, {}, {
        normalized: [handle(sink, 'norm', '5'), handle(sink, 'norm', '6')],
        anomaly: [handle(sink, 'anom', '1'), handle(sink, 'anom', '2')],
      })]);
      drainComplete();
      await svc.flushBuffer();
      expect(completed).toEqual(['norm@5', 'norm@6', 'anom@1', 'anom@2']);
    });

    it('writes multiple events in one batch call', async () => {
      const entries = [
        makeCompleteEntry({ event_id: 'evt-001' }, { event_id: 'evt-001' }),
        makeCompleteEntry({ event_id: 'evt-002', source_idempotency_key: 'sha256-002' }, { event_id: 'evt-002' }),
        makeCompleteEntry({ event_id: 'evt-003', source_idempotency_key: 'sha256-003' }, { event_id: 'evt-003' }),
      ];
      joinService.drainComplete.mockReturnValue(entries);
      drainComplete();
      await svc.flushBuffer();
      expect(writer.insertEvents).toHaveBeenCalledTimes(1);
      expect(writer.insertEvents.mock.calls[0][0]).toHaveLength(3);
    });
  });

  describe('orphan anomaly (deliberate skip)', () => {
    it('an anomaly whose event never arrived completes its records with NO ClickHouse write', () => {
      const { sink, completed } = makeSink();
      joinService.drainOrphanAnomalies.mockReturnValue([{
        normalized: null, anomaly: makeAnomaly(), normalizedAt: 0, anomalyAt: Date.now() - 61000,
        normalizedHandles: [], anomalyHandles: [handle(sink, 'anom', '11'), handle(sink, 'anom', '12')],
      }]);
      drainOrphans();
      expect(completed).toEqual(['anom@11', 'anom@12']);
      expect(writer.insertEvents).not.toHaveBeenCalled();
      expect(joinService.drainOrphanAnomalies).toHaveBeenCalledWith(60000);
    });
  });

  describe('shutdown', () => {
    it('awaits the in-flight write, completes its records on success, and starts nothing new', async () => {
      const { sink, completed } = makeSink();
      let release!: () => void;
      writer.insertEvents.mockImplementationOnce(() => new Promise<void>((r) => (release = r)));
      joinService.drainComplete.mockReturnValue([makeCompleteEntry({}, {}, { normalized: [handle(sink, 'norm', '1')] })]);
      drainComplete();
      void svc.flushBuffer();
      await new Promise((r) => setImmediate(r));

      const stopping = svc.onModuleDestroy();
      release();
      await stopping;
      expect(completed).toEqual(['norm@1']);
    });

    it('a write that FAILS during shutdown leaves its records unresolved and is not retried', async () => {
      const { sink, completed } = makeSink();
      let fail!: (e: Error) => void;
      writer.insertEvents.mockImplementationOnce(() => new Promise<void>((_, rej) => (fail = rej)));
      joinService.drainComplete.mockReturnValue([makeCompleteEntry({}, {}, { normalized: [handle(sink, 'norm', '1')] })]);
      drainComplete();
      void svc.flushBuffer();
      await new Promise((r) => setImmediate(r));

      const stopping = svc.onModuleDestroy();
      fail(new Error('shutdown write failed'));
      await stopping;
      await new Promise((r) => setTimeout(r, 300));
      expect(completed).toEqual([]);
      expect(writer.insertEvents).toHaveBeenCalledTimes(1);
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
      const entry: JoinEntry = { normalized: null, anomaly: makeAnomaly(), normalizedAt: 0, anomalyAt: 1, normalizedHandles: [], anomalyHandles: [] };
      expect(() => svc.assembleStoredEvent(entry, true)).toThrow(
        'Cannot assemble StoredEvent without a normalized event',
      );
    });
  });

});
