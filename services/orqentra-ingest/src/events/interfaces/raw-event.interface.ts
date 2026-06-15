/**
 * The message shape written to orqentra.raw.events.
 *
 * This is NOT a full UES event — it is the pre-normalization payload.
 * Fields like category, subcategory, severity, entities, and ai_tags
 * are absent here and are added by downstream normalization stages
 * (orqentra-validate → orqentra-resolve → orqentra-classify → orqentra-enrich).
 *
 * Fields added by orqentra-ingest:
 *   event_id              — uuid-v4, stable across retries for this ingestion
 *   source_idempotency_key — sha256 of source+connector+event_time+payload
 *   processing_time       — ISO timestamp of when ingest received the event
 *   arrival_lag_sec       — seconds between event_time and processing_time
 *
 * source_category drives Kafka topic routing (orqentra.raw.events.{category}).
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
