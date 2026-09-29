import {
  buildKafkaHeaders,
  serializeHeaders,
  parseKafkaHeaders,
  incrementRetryCount,
} from '../src/kafka-headers.js';

const SERVICE = 'orqentra-ingest';
const ORG_ID = 'org_test_123';
const REQUEST_ID = 'req_550e8400-e29b-41d4-a716-446655440000';

describe('buildKafkaHeaders', () => {
  it('includes all required header fields', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID);
    expect(headers.schema_version).toBe('1'); // the Kafka envelope version, not the UES body version '1.0.0'
    expect(headers.organization_id).toBe(ORG_ID);
    expect(headers.request_id).toBe(REQUEST_ID);
    expect(headers.service_name).toBe(SERVICE);
    expect(typeof headers.produced_at).toBe('string');
  });

  it('produced_at is a valid ISO 8601 date', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID);
    expect(new Date(headers.produced_at).toISOString()).toBe(headers.produced_at);
  });

  it('merges optional headers', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID, {
      connector_id: 'conn_abc',
      event_type: 'order_created',
      correlation_id: 'corr_xyz',
    });
    expect(headers.connector_id).toBe('conn_abc');
    expect(headers.event_type).toBe('order_created');
    expect(headers.correlation_id).toBe('corr_xyz');
  });

  it('does not include retry_count by default', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID);
    expect(headers.retry_count).toBeUndefined();
  });
});

describe('serializeHeaders', () => {
  it('converts all values to strings', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID);
    const wire = serializeHeaders(headers);
    for (const value of Object.values(wire)) {
      expect(typeof value).toBe('string');
    }
  });

  it('omits undefined optional fields', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID);
    const wire = serializeHeaders(headers);
    expect(wire['retry_count']).toBeUndefined();
    expect(wire['connector_id']).toBeUndefined();
  });
});

describe('parseKafkaHeaders', () => {
  it('parses string headers correctly', () => {
    const raw = {
      schema_version: '1.0',
      organization_id: ORG_ID,
      request_id: REQUEST_ID,
      service_name: SERVICE,
      produced_at: '2026-06-01T10:00:00.000Z',
    };
    const parsed = parseKafkaHeaders(raw);
    expect(parsed.organization_id).toBe(ORG_ID);
    expect(parsed.schema_version).toBe('1.0');
  });

  it('parses Buffer headers correctly', () => {
    const raw = {
      schema_version: Buffer.from('1.0'),
      organization_id: Buffer.from(ORG_ID),
      request_id: Buffer.from(REQUEST_ID),
      service_name: Buffer.from(SERVICE),
      produced_at: Buffer.from('2026-06-01T10:00:00.000Z'),
    };
    const parsed = parseKafkaHeaders(raw);
    expect(parsed.organization_id).toBe(ORG_ID);
  });

  it('throws when a required header is missing', () => {
    const raw = {
      schema_version: '1.0',
      organization_id: ORG_ID,
      // request_id intentionally missing
      service_name: SERVICE,
      produced_at: '2026-06-01T10:00:00.000Z',
    };
    expect(() => parseKafkaHeaders(raw)).toThrow('Missing required Kafka header: request_id');
  });

  it('includes optional headers when present', () => {
    const raw = {
      schema_version: '1.0',
      organization_id: ORG_ID,
      request_id: REQUEST_ID,
      service_name: SERVICE,
      produced_at: '2026-06-01T10:00:00.000Z',
      connector_id: 'conn_123',
      retry_count: '2',
    };
    const parsed = parseKafkaHeaders(raw);
    expect(parsed.connector_id).toBe('conn_123');
    expect(parsed.retry_count).toBe('2');
  });
});

describe('incrementRetryCount', () => {
  it('starts retry_count at 1 when undefined', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID);
    const retried = incrementRetryCount(headers);
    expect(retried.retry_count).toBe('1');
  });

  it('increments an existing retry_count', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID, { retry_count: '2' });
    const retried = incrementRetryCount(headers);
    expect(retried.retry_count).toBe('3');
  });

  it('does not mutate the original headers', () => {
    const headers = buildKafkaHeaders(SERVICE, ORG_ID, REQUEST_ID);
    incrementRetryCount(headers);
    expect(headers.retry_count).toBeUndefined();
  });
});
