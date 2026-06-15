/**
 * The shape published by orqentra-validate to orqentra.pipeline.validated.
 * orqentra-resolve consumes this as its input.
 */
export interface ValidatedEvent {
  event_id: string;
  source_idempotency_key: string;
  processing_time: string;
  arrival_lag_sec: number;
  is_late_arrival: boolean;
  validation_time: string;
  organization_id: string;
  connector_id: string;
  event_time: string;
  source_category: string;
  source_system: string;
  source_raw: string;
  payload: unknown;
}

export const VALIDATED_EVENT_REQUIRED_FIELDS: (keyof ValidatedEvent)[] = [
  'event_id',
  'organization_id',
  'connector_id',
  'source_idempotency_key',
  'source_system',
  'source_raw',
  'arrival_lag_sec',
  'is_late_arrival',
  'validation_time',
];
