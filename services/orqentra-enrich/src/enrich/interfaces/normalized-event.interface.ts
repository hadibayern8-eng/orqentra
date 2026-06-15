/**
 * Universal Event Schema — the canonical normalized event published to
 * orqentra.normalized.events. Every field corresponds 1:1 to a UES property.
 * No pipeline-internal fields (routing_config, classified_route, etc.) may appear here.
 */

export interface UesEntity {
  type: string;
  canonical_id: string;
  name: string;
  role: 'causal' | 'affected' | 'notified';
}

export interface UesBusinessImpact {
  affected_services: string[];
  downstream_entities: string[];
  estimated_cost_usd: number | null;
  sla_breach_risk: boolean;
  customers_at_risk: string[];
}

export interface UesResolution {
  status: 'open' | 'acknowledged' | 'in_progress' | 'resolved' | 'closed';
  assigned_to: string | null;
  resolved_at: string | null;
  resolution: string | null;
  time_to_detect_sec: number | null;
  time_to_resolve_sec: number | null;
}

export interface NormalizedEvent {
  event_id: string;
  schema_version: string;
  raw_event_id: string | null;
  correlation_id: string | null;
  source_idempotency_key: string;
  organization_id: string;
  event_time: string;
  processing_time: string;
  arrival_lag_sec: number;
  is_late_arrival: boolean;
  source_system: string;
  source_raw: string;
  source_category: string;
  connector_id: string;
  department: string | null;
  location: string | null;
  category: string;
  subcategory: string;
  preliminary_severity: string;
  final_severity: string | null;
  severity_score: number | null;
  entities: UesEntity[];
  entity_resolution_status: string;
  payload: unknown;
  business_impact: UesBusinessImpact;
  related_event_ids: string[];
  parent_event_id: string | null;
  causal_chain_id: string | null;
  ai_tags: string[];
  anomaly_score: number | null;
  embedding_stored: boolean;
  embedding_decided_at: string | null;
  embedding_score_at_decision: number | null;
  forecast_model_ids: string[];
  resolution: UesResolution;
}
