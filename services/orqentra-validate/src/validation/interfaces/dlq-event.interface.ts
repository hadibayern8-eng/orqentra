export type DlqFailureReason =
  | 'SCHEMA_VALIDATION_FAILED'
  | 'CONNECTOR_UNKNOWN_EVENT_TYPE';

/**
 * Message shape written to orqentra.dlq.pipeline when an event fails validation.
 * Note: duplicate events are silently skipped and do NOT go to the DLQ.
 */
export interface DlqEvent {
  dlq_event_id: string;
  failure_reason: DlqFailureReason;
  failure_details: string;
  organization_id: string | null;
  connector_id: string | null;
  source_event_id: string | null;
  source_idempotency_key: string | null;
  dlq_time: string;
  raw_event: unknown;
}
