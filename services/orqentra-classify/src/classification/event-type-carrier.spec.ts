import { readSourceEventType, SOURCE_EVENT_TYPE_KEY } from './event-type-carrier';

describe('readSourceEventType (the canonical carrier payload._source_event_type)', () => {
  it('reads payload._source_event_type', () => {
    expect(SOURCE_EVENT_TYPE_KEY).toBe('_source_event_type');
    expect(readSourceEventType({ _source_event_type: 'customer_snapshot' })).toBe('customer_snapshot');
  });

  it('returns the value VERBATIM: case preserved', () => {
    expect(readSourceEventType({ _source_event_type: 'Sales_Order_Upserted' })).toBe('Sales_Order_Upserted');
  });

  it('does not trim or otherwise normalize, including whitespace-only values', () => {
    expect(readSourceEventType({ _source_event_type: ' customer_snapshot ' })).toBe(' customer_snapshot ');
    expect(readSourceEventType({ _source_event_type: '   ' })).toBe('   ');
  });

  it('returns null for a missing payload', () => {
    expect(readSourceEventType(undefined)).toBeNull();
    expect(readSourceEventType(null)).toBeNull();
  });

  it('returns null for a non-object payload', () => {
    expect(readSourceEventType('customer_snapshot')).toBeNull();
    expect(readSourceEventType(42)).toBeNull();
    expect(readSourceEventType(['customer_snapshot'])).toBeNull();
  });

  it('returns null when the key is absent', () => {
    expect(readSourceEventType({ order_id: 'ORD-1' })).toBeNull();
  });

  it('returns null for a non-string value', () => {
    expect(readSourceEventType({ _source_event_type: 7 })).toBeNull();
    expect(readSourceEventType({ _source_event_type: { v: 'x' } })).toBeNull();
    expect(readSourceEventType({ _source_event_type: null })).toBeNull();
  });

  it('returns null for an empty string', () => {
    expect(readSourceEventType({ _source_event_type: '' })).toBeNull();
  });

  it('never falls back to source_raw or any other field', () => {
    // The whole EVENT is handed in by mistake: source_raw sits right there, and must not be used.
    expect(readSourceEventType({ source_raw: 'customer_snapshot', payload: { x: 1 } })).toBeNull();
    expect(readSourceEventType({ source_event_type: 'customer_snapshot', eventType: 'customer_snapshot' })).toBeNull();
  });
});
