/**
 * orqentra-enrich's CLOSED failure-reason vocabulary on the common pipeline DLQ
 * (contracts/pipeline-dlq-record.schema.json). Shared meanings reuse the same names as validate, resolve and
 * classify. UES_VALIDATION_FAILURE is enrich's own: the classified INPUT passed its ingress checks, but the final
 * assembled Universal Event did not pass contracts/universal-event-schema.json. It stays distinct from
 * SCHEMA_VALIDATION_FAILED (the classified input itself was structurally invalid).
 */
export const ENRICH_FAILURE_REASONS = [
  'MESSAGE_VALUE_MISSING',
  'MESSAGE_NOT_JSON',
  'ENVELOPE_HEADER_MISSING',
  'ENVELOPE_HEADER_MALFORMED',
  'ENVELOPE_VERSION_UNSUPPORTED',
  'ENVELOPE_PRODUCER_UNEXPECTED',
  'ENVELOPE_ORGANIZATION_MISMATCH',
  'SCHEMA_VALIDATION_FAILED',
  'UES_VALIDATION_FAILURE',
] as const;

export type DlqFailureReason = (typeof ENRICH_FAILURE_REASONS)[number];

/**
 * The top-level properties of the Universal Event Schema (contracts/universal-event-schema.json) — pinned to the
 * schema by dlq-record.spec.ts. A final-UES refusal names at most ONE of these, never a deeper path or a value.
 */
export const UES_TOP_LEVEL_PROPERTIES = [
  'event_id',
  'schema_version',
  'raw_event_id',
  'correlation_id',
  'source_idempotency_key',
  'organization_id',
  'event_time',
  'processing_time',
  'arrival_lag_sec',
  'is_late_arrival',
  'source_system',
  'source_raw',
  'source_category',
  'connector_id',
  'department',
  'location',
  'category',
  'subcategory',
  'preliminary_severity',
  'final_severity',
  'severity_score',
  'entities',
  'entity_resolution_status',
  'payload',
  'business_impact',
  'related_event_ids',
  'parent_event_id',
  'causal_chain_id',
  'ai_tags',
  'anomaly_score',
  'embedding_stored',
  'embedding_decided_at',
  'embedding_score_at_decision',
  'forecast_model_ids',
  'resolution',
] as const;

/**
 * enrich's CLOSED `failure_detail_code` vocabulary: the header, classified-body field or final-UES property a
 * refusal concerns — never a submitted value, a validator message or a deep path. `body` is a body that is not a
 * JSON object; `ues` is a final-UES failure with no safe top-level property to name.
 */
export const ENRICH_FAILURE_DETAIL_CODES = [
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
  'body.processing_time',
  'body.event_time',
  'body.category',
  'body.subcategory',
  'body.preliminary_severity',
  'body.entities',
  'body.payload',
  'body.classified_route',
  'ues',
  'ues.event_id',
  'ues.schema_version',
  'ues.raw_event_id',
  'ues.correlation_id',
  'ues.source_idempotency_key',
  'ues.organization_id',
  'ues.event_time',
  'ues.processing_time',
  'ues.arrival_lag_sec',
  'ues.is_late_arrival',
  'ues.source_system',
  'ues.source_raw',
  'ues.source_category',
  'ues.connector_id',
  'ues.department',
  'ues.location',
  'ues.category',
  'ues.subcategory',
  'ues.preliminary_severity',
  'ues.final_severity',
  'ues.severity_score',
  'ues.entities',
  'ues.entity_resolution_status',
  'ues.payload',
  'ues.business_impact',
  'ues.related_event_ids',
  'ues.parent_event_id',
  'ues.causal_chain_id',
  'ues.ai_tags',
  'ues.anomaly_score',
  'ues.embedding_stored',
  'ues.embedding_decided_at',
  'ues.embedding_score_at_decision',
  'ues.forecast_model_ids',
  'ues.resolution',
] as const;

export type DlqFailureDetailCode = (typeof ENRICH_FAILURE_DETAIL_CODES)[number];

/**
 * THE CANONICAL PIPELINE-DLQ RECORD BODY — contracts/pipeline-dlq-record.schema.json, dlq_schema_version 1.
 *
 * Metadata and source coordinates ONLY: no copy of the refused event, no payload, no `source_raw`, no entities, no
 * classification values, no validator text. The DLQ is tenant-mixed and outlives the source topic, so it must not
 * copy business or personal data. Duplicate identity is source_topic + source_partition + source_offset.
 */
export interface PipelineDlqRecord {
  readonly dlq_schema_version: 1;
  readonly dlq_event_id: string;
  readonly refused_by: 'orqentra-enrich';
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
