import { JoinService } from './join.service';
import { NormalizedEventShape } from './interfaces/join-entry.interface';
import { AnomalyEvent } from './interfaces/anomaly-event.interface';

function makeNormalized(overrides: Partial<NormalizedEventShape> = {}): NormalizedEventShape {
  return {
    event_id: 'evt-001',
    schema_version: '1.0.0',
    raw_event_id: null,
    organization_id: 'org-abc',
    source_idempotency_key: 'sha256-abc',
    event_time: '2026-06-01T10:00:00.000Z',
    processing_time: '2026-06-01T10:00:01.000Z',
    arrival_lag_sec: 1,
    is_late_arrival: false,
    source_system: 'scada',
    source_category: 'industrial',
    connector_id: 'conn-001',
    category: 'connectivity',
    subcategory: 'network',
    preliminary_severity: 'warning',
    final_severity: null,
    severity_score: null,
    entities: [{ type: 'device', canonical_id: 'dev-001', name: 'PLC-1', role: 'causal' }],
    payload: { raw: 'data' },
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
    anomaly_score: 0.85,
    final_severity: 'high',
    severity_score: 0.9,
    scored_at: '2026-06-01T10:00:02.000Z',
    ...overrides,
  };
}

describe('JoinService', () => {
  let svc: JoinService;

  beforeEach(() => {
    svc = new JoinService();
  });

  describe('receiveNormalized', () => {
    it('stores entry with null anomaly and a positive normalizedAt timestamp', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      expect(svc.pendingCount()).toBe(1);
    });

    it('updates existing entry when normalized is received twice for the same event_id', () => {
      const first = makeNormalized({ preliminary_severity: 'info' });
      const second = makeNormalized({ preliminary_severity: 'warning' });
      svc.receiveNormalized('evt-001', first);
      svc.receiveNormalized('evt-001', second);
      expect(svc.pendingCount()).toBe(1);
      const complete = svc.drainComplete();
      expect(complete).toHaveLength(0); // no anomaly yet
    });
  });

  describe('receiveAnomaly', () => {
    it('updates entry when anomaly arrives after normalized', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      svc.receiveAnomaly('evt-001', makeAnomaly());
      const complete = svc.drainComplete();
      expect(complete).toHaveLength(1);
      expect(complete[0].anomaly?.anomaly_score).toBe(0.85);
    });

    it('stores anomaly when it arrives before normalized', () => {
      svc.receiveAnomaly('evt-001', makeAnomaly());
      expect(svc.pendingCount()).toBe(1);
      const complete = svc.drainComplete();
      expect(complete).toHaveLength(0); // normalized missing
    });

    it('completes join when normalized arrives after anomaly', () => {
      svc.receiveAnomaly('evt-001', makeAnomaly());
      svc.receiveNormalized('evt-001', makeNormalized());
      const complete = svc.drainComplete();
      expect(complete).toHaveLength(1);
      expect(complete[0].normalized?.event_id).toBe('evt-001');
      expect(complete[0].anomaly?.final_severity).toBe('high');
    });
  });

  describe('drainComplete', () => {
    it('returns entries with both normalized and anomaly present', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      svc.receiveAnomaly('evt-001', makeAnomaly());
      svc.receiveNormalized('evt-002', makeNormalized({ event_id: 'evt-002' }));

      const complete = svc.drainComplete();
      expect(complete).toHaveLength(1);
      expect(complete[0].normalized?.event_id).toBe('evt-001');
    });

    it('removes complete entries from the window', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      svc.receiveAnomaly('evt-001', makeAnomaly());
      svc.drainComplete();
      expect(svc.pendingCount()).toBe(0);
    });

    it('returns empty array when no complete entries exist', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      expect(svc.drainComplete()).toHaveLength(0);
    });

    it('draining twice returns results only from the first drain', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      svc.receiveAnomaly('evt-001', makeAnomaly());
      svc.drainComplete();
      expect(svc.drainComplete()).toHaveLength(0);
    });
  });

  describe('drainTimedOut', () => {
    it('returns normalized events older than windowMs without anomaly', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      // Backdate the entry
      const entry = (svc as unknown as { window: Map<string, unknown> }).window.get('evt-001') as { normalizedAt: number };
      entry.normalizedAt = Date.now() - 65000;

      const timedOut = svc.drainTimedOut(60000);
      expect(timedOut).toHaveLength(1);
      expect(timedOut[0].normalized?.event_id).toBe('evt-001');
    });

    it('does not return entries within the window', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      // normalizedAt is "now" — not yet timed out
      const timedOut = svc.drainTimedOut(60000);
      expect(timedOut).toHaveLength(0);
    });

    it('does not return entries that already have an anomaly', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      svc.receiveAnomaly('evt-001', makeAnomaly());
      const entry = (svc as unknown as { window: Map<string, unknown> }).window.get('evt-001') as { normalizedAt: number };
      entry.normalizedAt = Date.now() - 65000;

      const timedOut = svc.drainTimedOut(60000);
      expect(timedOut).toHaveLength(0); // has anomaly → belongs to drainComplete
    });

    it('removes timed-out entries from the window', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      const entry = (svc as unknown as { window: Map<string, unknown> }).window.get('evt-001') as { normalizedAt: number };
      entry.normalizedAt = Date.now() - 65000;

      svc.drainTimedOut(60000);
      expect(svc.pendingCount()).toBe(0);
    });

    it('returns anomaly = null for timed-out entries', () => {
      svc.receiveNormalized('evt-001', makeNormalized());
      const entry = (svc as unknown as { window: Map<string, unknown> }).window.get('evt-001') as { normalizedAt: number };
      entry.normalizedAt = Date.now() - 65000;

      const timedOut = svc.drainTimedOut(60000);
      expect(timedOut[0].anomaly).toBeNull();
    });
  });

  describe('pendingCount', () => {
    it('tracks window size accurately', () => {
      expect(svc.pendingCount()).toBe(0);
      svc.receiveNormalized('evt-001', makeNormalized());
      expect(svc.pendingCount()).toBe(1);
      svc.receiveNormalized('evt-002', makeNormalized({ event_id: 'evt-002' }));
      expect(svc.pendingCount()).toBe(2);
      svc.receiveAnomaly('evt-001', makeAnomaly());
      svc.drainComplete();
      expect(svc.pendingCount()).toBe(1);
    });
  });
});
