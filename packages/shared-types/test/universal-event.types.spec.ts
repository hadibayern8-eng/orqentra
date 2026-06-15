import { UES_SCHEMA_VERSION } from '../src/universal-event.types.js';
import type { UniversalEvent, EntityRef, Severity, SourceCategory } from '../src/universal-event.types.js';

describe('UES_SCHEMA_VERSION', () => {
  it('is exactly "1.0.0"', () => {
    expect(UES_SCHEMA_VERSION).toBe('1.0.0');
  });

  it('is a string (not a number or undefined)', () => {
    expect(typeof UES_SCHEMA_VERSION).toBe('string');
  });
});

describe('UniversalEvent type structure', () => {
  it('accepts a minimal valid event with only required fields', () => {
    const entity: EntityRef = {
      type: 'equipment',
      canonical_id: 'ent_001',
      name: 'Pump A',
      role: 'causal',
    };

    const event: UniversalEvent = {
      event_id: '550e8400-e29b-41d4-a716-446655440000',
      schema_version: UES_SCHEMA_VERSION,
      organization_id: 'org_test',
      event_time: '2026-06-01T10:00:00.000Z',
      processing_time: '2026-06-01T10:00:00.200Z',
      source_system: 'SCADA',
      source_category: 'industrial',
      connector_id: '660e8400-e29b-41d4-a716-446655440001',
      category: 'operational',
      subcategory: 'equipment_threshold',
      preliminary_severity: 'warning',
      entities: [entity],
      payload: { temperature_c: 98.5 },
    };

    expect(event.event_id).toBe('550e8400-e29b-41d4-a716-446655440000');
    expect(event.organization_id).toBe('org_test');
    expect(event.entities).toHaveLength(1);
    expect(event.entities[0]?.role).toBe('causal');
  });

  it('accepts a fully populated event', () => {
    const event: UniversalEvent = {
      event_id: 'aaa',
      schema_version: UES_SCHEMA_VERSION,
      organization_id: 'org_test',
      event_time: '2026-06-01T10:00:00Z',
      processing_time: '2026-06-01T10:00:00.200Z',
      source_system: 'Odoo',
      source_category: 'erp',
      connector_id: 'bbb',
      category: 'financial',
      subcategory: 'supplier_delay',
      preliminary_severity: 'high',
      entities: [],
      payload: {},
      final_severity: 'high',
      anomaly_score: 0.82,
      severity_score: 0.75,
      ai_tags: ['escalation_needed'],
      embedding_stored: false,
      resolution: {
        status: 'open',
        assigned_to: null,
        resolved_at: null,
        resolution: null,
        time_to_detect_sec: null,
        time_to_resolve_sec: null,
      },
    };

    expect(event.final_severity).toBe('high');
    expect(event.anomaly_score).toBe(0.82);
    expect(event.ai_tags).toContain('escalation_needed');
  });

  it('accepts all valid severity values', () => {
    const severities: Severity[] = ['critical', 'high', 'warning', 'info'];
    severities.forEach((s) => {
      const partial: Pick<UniversalEvent, 'preliminary_severity'> = { preliminary_severity: s };
      expect(partial.preliminary_severity).toBe(s);
    });
  });

  it('accepts all valid source categories', () => {
    const categories: SourceCategory[] = ['erp', 'collaboration', 'security', 'infrastructure', 'industrial'];
    categories.forEach((c) => {
      const partial: Pick<UniversalEvent, 'source_category'> = { source_category: c };
      expect(partial.source_category).toBe(c);
    });
  });
});
