import type { KafkaHeaders, KafkaHeadersWire, OptionalKafkaHeaders } from '@orqentra/shared-types';

// The Kafka ENVELOPE version (contracts/kafka-message-headers.md) — distinct from the UES body version "1.0.0".
const SCHEMA_VERSION = '1';

/**
 * Builds the required Kafka headers that every Orqentra message must include.
 * Source: /contracts/kafka-message-headers.md
 */
export function buildKafkaHeaders(
  serviceName: string,
  organizationId: string,
  requestId: string,
  optional: OptionalKafkaHeaders = {},
): KafkaHeaders {
  return {
    schema_version: SCHEMA_VERSION,
    organization_id: organizationId,
    request_id: requestId,
    service_name: serviceName,
    produced_at: new Date().toISOString(),
    ...optional,
  };
}

/**
 * Serializes KafkaHeaders to the wire format (all values must be strings).
 * Pass the result directly to kafkajs's `headers` field.
 */
export function serializeHeaders(headers: KafkaHeaders): KafkaHeadersWire {
  const wire: KafkaHeadersWire = {};
  for (const [key, value] of Object.entries(headers)) {
    if (value !== undefined) {
      wire[key] = String(value);
    }
  }
  return wire;
}

/**
 * Parses wire-format Kafka headers (Buffer or string values) into a typed object.
 * Throws if any required header is missing.
 */
export function parseKafkaHeaders(raw: Record<string, Buffer | string | undefined>): KafkaHeaders {
  const get = (key: string): string => {
    const val = raw[key];
    if (val === undefined) throw new Error(`Missing required Kafka header: ${key}`);
    return Buffer.isBuffer(val) ? val.toString('utf8') : val;
  };

  const optional: OptionalKafkaHeaders = {};
  if (raw['event_type']) optional.event_type = String(raw['event_type']);
  if (raw['connector_id']) optional.connector_id = String(raw['connector_id']);
  if (raw['correlation_id']) optional.correlation_id = String(raw['correlation_id']);
  if (raw['retry_count']) optional.retry_count = String(raw['retry_count']);

  return {
    schema_version: get('schema_version'),
    organization_id: get('organization_id'),
    request_id: get('request_id'),
    service_name: get('service_name'),
    produced_at: get('produced_at'),
    ...optional,
  };
}

/** Increments the retry_count header, defaulting to 0 if absent */
export function incrementRetryCount(headers: KafkaHeaders): KafkaHeaders {
  const current = parseInt(headers.retry_count ?? '0', 10);
  return { ...headers, retry_count: String(current + 1) };
}
