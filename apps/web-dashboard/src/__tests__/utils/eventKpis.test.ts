import { describe, it, expect, vi, afterEach } from 'vitest';
import {
  toSeverity,
  effectiveSeverity,
  effectiveSource,
  parseEventTimeMs,
  formatEventTime,
  computeKpis,
  topCounts,
} from '@/utils/eventKpis';
import type { OrqentraEvent } from '@/types/event';

function makeEvent(overrides: Partial<OrqentraEvent> = {}): OrqentraEvent {
  return {
    event_id: 'evt-1',
    organization_id: 'org-test',
    event_time: '2026-06-10 12:00:00.000',
    ingestion_time: '2026-06-10 12:00:01.000',
    source_system: 'odoo',
    source_category: 'erp',
    source_raw: 'SO/2026/001',
    connector_id: 'odoo-connector',
    department: 'Sales',
    location: 'Warehouse',
    category: 'operational',
    subcategory: 'logistics',
    preliminary_severity: 'info',
    final_severity: null,
    entity_resolution_status: 'new',
    payload: {},
    entities: [],
    ...overrides,
  };
}

describe('toSeverity', () => {
  it.each([
    ['critical',      'critical'],
    ['high',          'high'],
    ['warning',       'warning'],
    ['warn',          'warning'],
    ['info',          'info'],
    ['resolved',      'resolved'],
    ['CRITICAL',      'critical'],
    ['unknown',       'unclassified'],
    ['',              'unclassified'],
  ])('maps %s → %s', (input, expected) => {
    expect(toSeverity(input)).toBe(expected);
  });

  it('returns unclassified for null', () => {
    expect(toSeverity(null)).toBe('unclassified');
  });

  it('returns unclassified for undefined', () => {
    expect(toSeverity(undefined)).toBe('unclassified');
  });
});

describe('effectiveSeverity', () => {
  it('uses final_severity when set', () => {
    const ev = makeEvent({ final_severity: 'critical', preliminary_severity: 'info' });
    expect(effectiveSeverity(ev)).toBe('critical');
  });

  it('falls back to preliminary_severity when final_severity is null', () => {
    const ev = makeEvent({ final_severity: null, preliminary_severity: 'high' });
    expect(effectiveSeverity(ev)).toBe('high');
  });
});

describe('effectiveSource', () => {
  it('returns source_raw when available', () => {
    const ev = makeEvent({ source_raw: 'SO/2026/999', source_system: 'odoo' });
    expect(effectiveSource(ev)).toBe('SO/2026/999');
  });

  it('falls back to source_system when source_raw is null', () => {
    const ev = makeEvent({ source_raw: null, source_system: 'odoo' });
    expect(effectiveSource(ev)).toBe('odoo');
  });

  it('returns — when both are empty', () => {
    const ev = makeEvent({ source_raw: null, source_system: '' });
    expect(effectiveSource(ev)).toBe('—');
  });

  it('prefers payload._display_title over source_raw', () => {
    const ev = makeEvent({
      source_raw: 'S00005',
      payload: { _display_title: 'Sale Order: S00005' },
    });
    expect(effectiveSource(ev)).toBe('Sale Order: S00005');
  });

  it('falls back to source_raw when payload._display_title is absent', () => {
    const ev = makeEvent({
      source_raw: 'Sale Order: S00005',
      payload: { _source_record_model: 'sale.order' },
    });
    expect(effectiveSource(ev)).toBe('Sale Order: S00005');
  });
});

describe('parseEventTimeMs', () => {
  it('parses ClickHouse DateTime64 format', () => {
    const ms = parseEventTimeMs('2026-06-10 12:00:00.000');
    expect(ms).toBeGreaterThan(0);
    expect(new Date(ms).getUTCFullYear()).toBe(2026);
  });

  it('parses ISO format', () => {
    const ms = parseEventTimeMs('2026-06-10T12:00:00Z');
    expect(ms).toBeGreaterThan(0);
  });

  it('returns 0 for null', () => {
    expect(parseEventTimeMs(null)).toBe(0);
  });

  it('returns 0 for undefined', () => {
    expect(parseEventTimeMs(undefined)).toBe(0);
  });
});

describe('formatEventTime', () => {
  it('returns — for null', () => {
    expect(formatEventTime(null)).toBe('—');
  });

  it('returns — for undefined', () => {
    expect(formatEventTime(undefined)).toBe('—');
  });

  it('formats ClickHouse DateTime64 as readable string', () => {
    const result = formatEventTime('2026-06-10 12:00:00.000');
    expect(result).toContain('Jun');
    expect(result).toContain('10');
  });
});

describe('computeKpis', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('counts total events', () => {
    const events = [makeEvent({ event_id: '1' }), makeEvent({ event_id: '2' })];
    expect(computeKpis(events).total).toBe(2);
  });

  it('returns zero counts for empty array', () => {
    const kpis = computeKpis([]);
    expect(kpis.total).toBe(0);
    expect(kpis.openCount).toBe(0);
    expect(kpis.sourceSystemsCount).toBe(0);
    expect(kpis.departmentsCount).toBe(0);
  });

  it('counts bySeverity using effectiveSeverity', () => {
    const events = [
      makeEvent({ final_severity: 'critical', preliminary_severity: 'info' }),
      makeEvent({ final_severity: null,       preliminary_severity: 'high' }),
      makeEvent({ final_severity: null,       preliminary_severity: 'info' }),
    ];
    const { bySeverity } = computeKpis(events);
    expect(bySeverity.critical).toBe(1);
    expect(bySeverity.high).toBe(1);
    expect(bySeverity.info).toBe(1);
  });

  it('counts openCount — excludes resolved and closed', () => {
    const events = [
      makeEvent({ event_id: '1', entity_resolution_status: 'new' }),
      makeEvent({ event_id: '2', entity_resolution_status: 'resolved' }),
      makeEvent({ event_id: '3', entity_resolution_status: 'closed' }),
      makeEvent({ event_id: '4', entity_resolution_status: null }),
    ];
    expect(computeKpis(events).openCount).toBe(2); // new + null
  });

  it('counts unique source systems (ignores nulls)', () => {
    const events = [
      makeEvent({ event_id: '1', source_system: 'odoo' }),
      makeEvent({ event_id: '2', source_system: 'odoo' }),
      makeEvent({ event_id: '3', source_system: 'sap' }),
    ];
    expect(computeKpis(events).sourceSystemsCount).toBe(2);
  });

  it('counts unique non-null departments', () => {
    const events = [
      makeEvent({ event_id: '1', department: 'Sales' }),
      makeEvent({ event_id: '2', department: null }),
      makeEvent({ event_id: '3', department: 'Finance' }),
    ];
    expect(computeKpis(events).departmentsCount).toBe(2);
  });

  it('counts last24h using Date.now()', () => {
    const recent = new Date(Date.now() - 60 * 60 * 1000).toISOString(); // 1h ago
    const old    = '2020-01-01 00:00:00.000';
    const events = [
      makeEvent({ event_id: '1', event_time: recent }),
      makeEvent({ event_id: '2', event_time: old }),
    ];
    expect(computeKpis(events).last24h).toBe(1);
  });
});

describe('topCounts', () => {
  it('returns top N by frequency', () => {
    const events = [
      makeEvent({ event_id: '1', source_system: 'odoo' }),
      makeEvent({ event_id: '2', source_system: 'odoo' }),
      makeEvent({ event_id: '3', source_system: 'sap' }),
    ];
    const result = topCounts(events, e => e.source_system, 5);
    expect(result[0]).toEqual({ label: 'odoo', count: 2 });
    expect(result[1]).toEqual({ label: 'sap', count: 1 });
  });

  it('ignores null and empty values', () => {
    const events = [
      makeEvent({ event_id: '1', department: null }),
      makeEvent({ event_id: '2', department: '' }),
      makeEvent({ event_id: '3', department: 'Sales' }),
    ];
    const result = topCounts(events, e => e.department);
    expect(result).toHaveLength(1);
    expect(result[0].label).toBe('Sales');
  });

  it('respects n limit', () => {
    const events = ['a', 'b', 'c', 'd'].map((s, i) =>
      makeEvent({ event_id: String(i), source_system: s }),
    );
    expect(topCounts(events, e => e.source_system, 2)).toHaveLength(2);
  });
});
