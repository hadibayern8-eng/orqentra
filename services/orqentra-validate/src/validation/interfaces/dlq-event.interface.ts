/**
 * orqentra-validate's CLOSED failure-reason vocabulary. The common pipeline DLQ schema
 * (contracts/pipeline-dlq-record.schema.json) carries service-local closed sets; these are validate's.
 */
export const VALIDATE_FAILURE_REASONS = [
  'SCHEMA_VALIDATION_FAILED',
  'CONNECTOR_UNKNOWN_EVENT_TYPE',
  // Structural refusals (contracts/kafka-message-headers.md): the record itself, before any body semantics.
  'MESSAGE_VALUE_MISSING',
  'MESSAGE_NOT_JSON',
  'ENVELOPE_HEADER_MISSING',
  'ENVELOPE_HEADER_MALFORMED',
  'ENVELOPE_VERSION_UNSUPPORTED',
  'ENVELOPE_PRODUCER_UNEXPECTED',
  'ENVELOPE_ORGANIZATION_MISMATCH',
] as const;

export type DlqFailureReason = (typeof VALIDATE_FAILURE_REASONS)[number];

/**
 * validate's CLOSED `failure_detail_code` vocabulary: the header or body field a refusal concerns, never a
 * submitted value. `body` is a body that is not a JSON object; `connector_contract` is a connector with no
 * usable registered contract (not found under RLS, no declaration history for the event's fencing generation, or an
 * empty / malformed declaration); `event_type_contract`
 * is an event whose carried type is absent, malformed or undeclared.
 */
export const VALIDATE_FAILURE_DETAIL_CODES = [
  'schema_version',
  'organization_id',
  'request_id',
  'service_name',
  'produced_at',
  // Runtime event-type H1c-F5: the raw-hop fence header is missing, repeated or not a canonical BIGINT. Names the
  // header only, never its value. Additive; dlq_schema_version unchanged.
  'event_type_fence_generation',
  'body',
  'body.event_id',
  'body.source_idempotency_key',
  'body.organization_id',
  'body.connector_id',
  'body.event_time',
  'body.source_category',
  'body.source_system',
  'body.source_raw',
  'body.payload',
  'body.arrival_lag_sec',
  'body.processing_time',
  'connector_contract',
  // Runtime event-type enforcement (E3): the carried event type (payload._source_event_type) is absent, malformed
  // or not declared by the connector. Additive; dlq_schema_version unchanged.
  'event_type_contract',
] as const;

export type DlqFailureDetailCode = (typeof VALIDATE_FAILURE_DETAIL_CODES)[number];

/**
 * THE CANONICAL PIPELINE-DLQ RECORD BODY — contracts/pipeline-dlq-record.schema.json, dlq_schema_version 1.
 *
 * Metadata and source coordinates ONLY. There is deliberately no raw event, payload, `source_raw` or free-form
 * detail: the DLQ is tenant-mixed and outlives the raw topic, so it must not copy business or personal data.
 * A refused record is located again by its coordinates while the source topic still retains it.
 * Duplicate identity is source_topic + source_partition + source_offset.
 */
export interface PipelineDlqRecord {
  readonly dlq_schema_version: 1;
  readonly dlq_event_id: string;
  readonly refused_by: 'orqentra-validate';
  readonly failure_reason: DlqFailureReason;
  readonly failure_detail_code: DlqFailureDetailCode | null;
  readonly source_topic: string;
  readonly source_partition: number;
  /** A STRING, exactly as the broker reports it — never a JS number, which loses precision past 2^53. */
  readonly source_offset: string;
  readonly source_key: string | null;
  readonly source_request_id: string | null;
  readonly organization_id: string | null;
  readonly organization_verified: boolean;
  readonly connector_id: string | null;
  readonly source_event_id: string | null;
  readonly source_idempotency_key: string | null;
  readonly refused_at: string;
}
