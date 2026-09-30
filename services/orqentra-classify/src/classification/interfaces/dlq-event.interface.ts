/**
 * orqentra-classify's CLOSED failure-reason vocabulary on the common pipeline DLQ
 * (contracts/pipeline-dlq-record.schema.json). Shared meanings reuse the same names as orqentra-validate and
 * orqentra-resolve. CONNECTOR_UNDECLARED_EVENT_TYPE is classify's own domain refusal: it is produced only when the
 * event-type contract check says "not declared" — and that check is still a permissive placeholder, so global
 * event-type enforcement is NOT active.
 */
export const CLASSIFY_FAILURE_REASONS = [
  'MESSAGE_VALUE_MISSING',
  'MESSAGE_NOT_JSON',
  'ENVELOPE_HEADER_MISSING',
  'ENVELOPE_HEADER_MALFORMED',
  'ENVELOPE_VERSION_UNSUPPORTED',
  'ENVELOPE_PRODUCER_UNEXPECTED',
  'ENVELOPE_ORGANIZATION_MISMATCH',
  'SCHEMA_VALIDATION_FAILED',
  'CONNECTOR_UNDECLARED_EVENT_TYPE',
] as const;

export type DlqFailureReason = (typeof CLASSIFY_FAILURE_REASONS)[number];

/**
 * classify's CLOSED `failure_detail_code` vocabulary: the header or body field a refusal concerns, never a
 * submitted value. `body` is a body that is not a JSON object; `body.routing_config` also covers an invalid
 * `routing_config.kafka_topic_mode`; `event_type_contract` is the server-owned event-type contract check.
 */
export const CLASSIFY_FAILURE_DETAIL_CODES = [
  'schema_version',
  'organization_id',
  'request_id',
  'service_name',
  'produced_at',
  'body',
  'body.event_id',
  'body.organization_id',
  'body.connector_id',
  'body.source_idempotency_key',
  'body.source_category',
  'body.source_system',
  'body.source_raw',
  'body.arrival_lag_sec',
  'body.is_late_arrival',
  'body.validation_time',
  'body.resolution_time',
  'body.routing_config',
  'event_type_contract',
] as const;

export type DlqFailureDetailCode = (typeof CLASSIFY_FAILURE_DETAIL_CODES)[number];

/**
 * THE CANONICAL PIPELINE-DLQ RECORD BODY — contracts/pipeline-dlq-record.schema.json, dlq_schema_version 1.
 *
 * Metadata and source coordinates ONLY: no copy of the refused event, no payload, no `source_raw`, no free-form
 * detail. The DLQ is tenant-mixed and outlives the source topic, so it must not copy business or personal data.
 * Duplicate identity is source_topic + source_partition + source_offset.
 */
export interface PipelineDlqRecord {
  readonly dlq_schema_version: 1;
  readonly dlq_event_id: string;
  readonly refused_by: 'orqentra-classify';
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
