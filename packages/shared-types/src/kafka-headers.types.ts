/**
 * Kafka message header types.
 * Mirrors /contracts/kafka-message-headers.md.
 * Every Kafka message produced by any Orqentra service must include
 * all RequiredKafkaHeaders.
 */

export interface RequiredKafkaHeaders {
  /** Version of the message schema, e.g. "1.0" */
  schema_version: string;
  /** Tenant identifier — enforced for isolation */
  organization_id: string;
  /** Injected at the gateway; traces through all services */
  request_id: string;
  /** Name of the producing service, e.g. "orqentra-ingest" */
  service_name: string;
  /** ISO 8601 UTC — when this message was produced */
  produced_at: string;
}

export interface OptionalKafkaHeaders {
  /** Event type for routing, e.g. "order_created" */
  event_type?: string;
  /** Connector that produced the original event */
  connector_id?: string;
  /** Causal chain identifier */
  correlation_id?: string;
  /** Number of times this message has been retried, as a string, e.g. "0" */
  retry_count?: string;
}

export type KafkaHeaders = RequiredKafkaHeaders & OptionalKafkaHeaders;

/** All header values are strings on the wire (Kafka spec) */
export type KafkaHeadersWire = Record<string, string>;
