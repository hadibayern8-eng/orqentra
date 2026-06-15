/**
 * Shape of the message published by orqentra-ingest to orqentra.raw.events.{category}.
 * orqentra-validate reads this and must not modify payload or any source fields.
 */
export interface RawEvent {
  event_id: string;
  source_idempotency_key: string;
  processing_time: string;
  arrival_lag_sec: number;

  organization_id: string;
  connector_id: string;
  event_time: string;
  source_category: string;
  source_system: string;
  source_raw: string;
  payload: Record<string, unknown>;

  department?: string;
  location?: string;
  correlation_id?: string;
}

export const RAW_EVENT_REQUIRED_FIELDS: (keyof RawEvent)[] = [
  'event_id',
  'source_idempotency_key',
  'organization_id',
  'connector_id',
  'event_time',
  'source_category',
  'source_system',
  'source_raw',
  'payload',
  'arrival_lag_sec',
  'processing_time',
];
