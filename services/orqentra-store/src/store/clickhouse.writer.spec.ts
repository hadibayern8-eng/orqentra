import { ClickHouseWriterService } from './clickhouse.writer';
import { StoredEvent } from './interfaces/stored-event.interface';
import { CorrelationRecord } from './interfaces/correlation-record.interface';
import { ForecastRecord } from './interfaces/forecast-record.interface';

const mockInsert = jest.fn().mockResolvedValue(undefined);
const mockClose = jest.fn().mockResolvedValue(undefined);

jest.mock('@clickhouse/client', () => ({
  createClient: jest.fn(() => ({
    insert: mockInsert,
    close: mockClose,
  })),
}));

function makeStoredEvent(overrides: Partial<StoredEvent> = {}): StoredEvent {
  return {
    event_id: 'evt-001',
    schema_version: '1.0.0',
    raw_event_id: null,
    correlation_id: null,
    source_idempotency_key: 'sha256-key',
    organization_id: 'org-abc',
    event_time: '2026-06-01T10:00:00.000Z',
    processing_time: '2026-06-01T10:00:01.000Z',
    arrival_lag_sec: 1,
    is_late_arrival: false,
    source_system: 'erp',
    source_raw: null,
    source_category: 'business',
    connector_id: 'conn-001',
    department: null,
    location: null,
    category: 'inventory',
    subcategory: 'shortage',
    preliminary_severity: 'warning',
    final_severity: 'high',
    severity_score: 0.8,
    entities: [{ type: 'product', canonical_id: 'prod-001', name: 'SKU-X', role: 'affected' }],
    entity_resolution_status: null,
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
    ai_tags: null,
    anomaly_score: 0.75,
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
    stored_at: '2026-06-01T10:00:03.000Z',
    join_complete: true,
    ...overrides,
  };
}

describe('ClickHouseWriterService', () => {
  let writer: ClickHouseWriterService;

  beforeEach(() => {
    jest.clearAllMocks();
    writer = new ClickHouseWriterService();
    writer.onModuleInit();
  });

  afterEach(async () => {
    await writer.onModuleDestroy();
  });

  describe('insertEvents', () => {
    it('calls client.insert with the events table', async () => {
      const rows = [makeStoredEvent()];
      await writer.insertEvents(rows);
      expect(mockInsert).toHaveBeenCalledWith(
        expect.objectContaining({ table: 'orqentra_events', format: 'JSONEachRow' }),
      );
    });

    it('passes all rows to client.insert', async () => {
      const rows = [
        makeStoredEvent({ event_id: 'evt-001' }),
        makeStoredEvent({ event_id: 'evt-002', source_idempotency_key: 'sha256-002' }),
      ];
      await writer.insertEvents(rows);
      const call = mockInsert.mock.calls[0][0] as { values: StoredEvent[] };
      expect(call.values).toHaveLength(2);
    });

    it('converts ISO timestamps with Z suffix to ClickHouse DateTime64 format', async () => {
      const event = makeStoredEvent({
        event_time: '2026-06-10T17:04:48.604Z',
        processing_time: '2026-06-10T17:04:49.001Z',
      });
      await writer.insertEvents([event]);
      const call = mockInsert.mock.calls[0][0] as { values: Record<string, unknown>[] };
      expect(call.values[0]['event_time']).toBe('2026-06-10 17:04:48.604');
      expect(call.values[0]['processing_time']).toBe('2026-06-10 17:04:49.001');
    });

    it('converts timestamps with +00:00 offset to ClickHouse format (Odoo sync fix)', async () => {
      const event = makeStoredEvent({
        event_time: '2026-06-12T07:18:49.002+00:00',
        processing_time: '2026-06-12T07:18:50.001+00:00',
      });
      await writer.insertEvents([event]);
      const call = mockInsert.mock.calls[0][0] as { values: Record<string, unknown>[] };
      expect(call.values[0]['event_time']).toBe('2026-06-12 07:18:49.002');
      expect(call.values[0]['processing_time']).toBe('2026-06-12 07:18:50.001');
    });

    it('converts space-separated timestamps with +00:00 offset to ClickHouse format', async () => {
      const event = makeStoredEvent({
        event_time: '2026-06-12 07:18:49.002+00:00',
        processing_time: '2026-06-12 07:18:50.001+00:00',
      });
      await writer.insertEvents([event]);
      const call = mockInsert.mock.calls[0][0] as { values: Record<string, unknown>[] };
      expect(call.values[0]['event_time']).toBe('2026-06-12 07:18:49.002');
      expect(call.values[0]['processing_time']).toBe('2026-06-12 07:18:50.001');
    });

    it('skips a single bad-timestamp event without failing the batch', async () => {
      const good = makeStoredEvent({ event_id: 'evt-good' });
      const bad  = makeStoredEvent({ event_id: 'evt-bad', event_time: 'not-a-date' });
      await writer.insertEvents([bad, good]);
      const call = mockInsert.mock.calls[0][0] as { values: Record<string, unknown>[] };
      // Only the good event should appear in the insert call
      expect(call.values).toHaveLength(1);
      expect(call.values[0]['event_id']).toBe('evt-good');
    });

    it('does not call client.insert when all rows have invalid timestamps', async () => {
      const bad = makeStoredEvent({ event_time: 'bad', processing_time: 'bad' });
      await writer.insertEvents([bad]);
      expect(mockInsert).not.toHaveBeenCalled();
    });

    it('serializes entities array and payload object to JSON strings', async () => {
      const event = makeStoredEvent();
      await writer.insertEvents([event]);
      const call = mockInsert.mock.calls[0][0] as { values: Record<string, unknown>[] };
      expect(typeof call.values[0]['entities']).toBe('string');
      expect(typeof call.values[0]['payload']).toBe('string');
    });

    it('converts null ai_tags to empty array', async () => {
      const event = makeStoredEvent({ ai_tags: null });
      await writer.insertEvents([event]);
      const call = mockInsert.mock.calls[0][0] as { values: Record<string, unknown>[] };
      expect(call.values[0]['ai_tags']).toEqual([]);
    });

    it('maps source_raw, department, location, entity_resolution_status when present', async () => {
      const event = makeStoredEvent({
        source_raw: 'raw-text-body',
        department: 'Engineering',
        location: 'BH-MN-DC1',
        entity_resolution_status: 'resolved',
      });
      await writer.insertEvents([event]);
      const call = mockInsert.mock.calls[0][0] as { values: Record<string, unknown>[] };
      expect(call.values[0]['source_raw']).toBe('raw-text-body');
      expect(call.values[0]['department']).toBe('Engineering');
      expect(call.values[0]['location']).toBe('BH-MN-DC1');
      expect(call.values[0]['entity_resolution_status']).toBe('resolved');
    });

    it('maps source_raw, department, location, entity_resolution_status as null when absent', async () => {
      const event = makeStoredEvent({
        source_raw: null,
        department: null,
        location: null,
        entity_resolution_status: null,
      });
      await writer.insertEvents([event]);
      const call = mockInsert.mock.calls[0][0] as { values: Record<string, unknown>[] };
      expect(call.values[0]['source_raw']).toBeNull();
      expect(call.values[0]['department']).toBeNull();
      expect(call.values[0]['location']).toBeNull();
      expect(call.values[0]['entity_resolution_status']).toBeNull();
    });

    it('skips client.insert when rows array is empty', async () => {
      await writer.insertEvents([]);
      expect(mockInsert).not.toHaveBeenCalled();
    });

    it('propagates client.insert errors to the caller', async () => {
      mockInsert.mockRejectedValueOnce(new Error('ClickHouse unreachable'));
      await expect(writer.insertEvents([makeStoredEvent()])).rejects.toThrow('ClickHouse unreachable');
    });
  });

  describe('insertCorrelation', () => {
    it('calls client.insert with the correlations table', async () => {
      const record: CorrelationRecord = {
        correlation_id: 'corr-001',
        organization_id: 'org-abc',
        root_cause_event_id: 'evt-001',
        affected_event_ids: ['evt-002', 'evt-003'],
        rca_summary: 'ISP routing failure caused PLC disconnect',
        rca_confidence: 0.92,
        causal_chain: [],
        correlated_at: '2026-06-01T10:00:10.000Z',
      };
      await writer.insertCorrelation(record);
      expect(mockInsert).toHaveBeenCalledWith(
        expect.objectContaining({ table: 'orqentra_correlations', format: 'JSONEachRow' }),
      );
    });
  });

  describe('insertForecastResult', () => {
    it('calls client.insert with the forecasts table', async () => {
      const record: ForecastRecord = {
        forecast_id: 'forecast-001',
        organization_id: 'org-abc',
        model_id: 'model-net-outage',
        trigger_event_id: 'evt-001',
        probability: 0.78,
        predicted_event_type: 'network_outage',
        predicted_at: '2026-06-01T10:00:15.000Z',
        forecast_window_hours: 4,
        antecedents: [],
      };
      await writer.insertForecastResult(record);
      expect(mockInsert).toHaveBeenCalledWith(
        expect.objectContaining({ table: 'orqentra_forecast_results', format: 'JSONEachRow' }),
      );
    });
  });

  describe('onModuleDestroy', () => {
    it('closes the ClickHouse client', async () => {
      await writer.onModuleDestroy();
      expect(mockClose).toHaveBeenCalledTimes(1);
    });
  });
});
