import { generateIdempotencyKey } from './idempotency.util';

describe('generateIdempotencyKey', () => {
  const source = 'scada';
  const connectorId = 'conn-abc123';
  const eventTime = '2026-01-15T10:30:00.000Z';
  const payload = { metric: 'vibration', value: 87, unit: 'Hz' };

  it('returns a 64-character lowercase hex string (SHA-256)', () => {
    const key = generateIdempotencyKey(source, connectorId, eventTime, payload);
    expect(key).toMatch(/^[a-f0-9]{64}$/);
  });

  it('is deterministic — same inputs always produce the same key', () => {
    const key1 = generateIdempotencyKey(source, connectorId, eventTime, payload);
    const key2 = generateIdempotencyKey(source, connectorId, eventTime, payload);
    expect(key1).toBe(key2);
  });

  it('changes when source_system changes', () => {
    const key1 = generateIdempotencyKey('scada', connectorId, eventTime, payload);
    const key2 = generateIdempotencyKey('erp', connectorId, eventTime, payload);
    expect(key1).not.toBe(key2);
  });

  it('changes when connector_id changes', () => {
    const key1 = generateIdempotencyKey(source, 'conn-aaa', eventTime, payload);
    const key2 = generateIdempotencyKey(source, 'conn-bbb', eventTime, payload);
    expect(key1).not.toBe(key2);
  });

  it('changes when event_time changes', () => {
    const key1 = generateIdempotencyKey(source, connectorId, '2026-01-15T10:30:00.000Z', payload);
    const key2 = generateIdempotencyKey(source, connectorId, '2026-01-15T10:30:01.000Z', payload);
    expect(key1).not.toBe(key2);
  });

  it('changes when payload changes', () => {
    const key1 = generateIdempotencyKey(source, connectorId, eventTime, { value: 87 });
    const key2 = generateIdempotencyKey(source, connectorId, eventTime, { value: 88 });
    expect(key1).not.toBe(key2);
  });

  it('handles an empty payload object', () => {
    const key = generateIdempotencyKey(source, connectorId, eventTime, {});
    expect(key).toMatch(/^[a-f0-9]{64}$/);
  });
});
