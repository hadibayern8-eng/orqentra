/** Canonical UES schema version. Bump this only when the schema itself changes. */
export const UES_SCHEMA_VERSION = '1.0.0' as const;

export type SourceCategory = 'erp' | 'collaboration' | 'security' | 'infrastructure' | 'industrial';

export type EventCategory =
  | 'operational'
  | 'infrastructure'
  | 'communication'
  | 'workforce'
  | 'financial'
  | 'customer'
  | 'security'
  | 'system';

export type Severity = 'critical' | 'high' | 'warning' | 'info';
export type FinalSeverity = Severity | 'resolved';

export type EntityRole = 'causal' | 'affected' | 'notified';
export type EntityResolutionStatus = 'resolved' | 'unresolved' | 'new';
export type ResolutionStatus = 'open' | 'acknowledged' | 'in_progress' | 'resolved' | 'closed';

export interface EntityRef {
  type: string;
  canonical_id: string;
  name: string;
  role: EntityRole;
}

export interface BusinessImpact {
  affected_services?: string[];
  downstream_entities?: string[];
  estimated_cost_usd?: number | null;
  sla_breach_risk?: boolean;
  customers_at_risk?: string[];
}

export interface EventResolution {
  status: ResolutionStatus;
  assigned_to: string | null;
  resolved_at: string | null;
  resolution: string | null;
  time_to_detect_sec: number | null;
  time_to_resolve_sec: number | null;
}

/**
 * Canonical event structure. Every signal from every source is normalized
 * into this shape before storage or AI processing.
 * Mirrors /contracts/universal-event-schema.json v1.
 */
export interface UniversalEvent {
  // --- Required identity fields ---
  event_id: string;
  schema_version: string;
  organization_id: string;
  event_time: string;
  processing_time: string;
  source_system: string;
  source_category: SourceCategory;
  connector_id: string;
  category: EventCategory;
  subcategory: string;
  preliminary_severity: Severity;
  entities: EntityRef[];
  payload: Record<string, unknown>;

  // --- Optional identity fields ---
  correlation_id?: string | null;
  source_idempotency_key?: string;
  raw_event_id?: string | null;

  // --- Timing ---
  arrival_lag_sec?: number;
  is_late_arrival?: boolean;

  // --- Source context ---
  source_raw?: string;
  department?: string | null;
  location?: string | null;

  // --- Classification ---
  final_severity?: FinalSeverity | null;
  severity_score?: number | null;
  ai_tags?: string[];

  // --- Entity resolution ---
  entity_resolution_status?: EntityResolutionStatus;

  // --- Business impact ---
  business_impact?: BusinessImpact;

  // --- Causal chain ---
  related_event_ids?: string[];
  parent_event_id?: string | null;
  causal_chain_id?: string | null;

  // --- Anomaly scoring (set by orqentra-anomaly) ---
  anomaly_score?: number | null;

  // --- Vector embedding ---
  embedding_stored?: boolean;
  embedding_decided_at?: string | null;
  embedding_score_at_decision?: number | null;

  // --- Forecast ---
  forecast_model_ids?: string[];

  // --- Resolution ---
  resolution?: EventResolution;
}

/** Raw event as published by a connector to orqentra.raw.events.* */
export interface RawConnectorEvent {
  organization_id: string;
  connector_id: string;
  source_system: string;
  event_type: string;
  event_time: string;
  raw_payload: Record<string, unknown>;
  source_idempotency_key: string;
}
