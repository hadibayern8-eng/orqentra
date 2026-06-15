import type { AnomalyEvent } from './anomaly-event.interface';

export interface NormalizedEventShape {
  event_id: string;
  schema_version: string;
  raw_event_id?: string | null;
  organization_id: string;
  source_idempotency_key: string;
  correlation_id?: string | null;
  event_time: string;
  processing_time: string;
  arrival_lag_sec: number;
  is_late_arrival: boolean;
  source_system: string;
  source_raw?: string | null;
  source_category: string;
  connector_id: string;
  department?: string | null;
  location?: string | null;
  category: string;
  subcategory: string;
  preliminary_severity: string;
  final_severity: null;
  severity_score: null;
  entities: Array<{ type: string; canonical_id: string; name: string; role: string }>;
  entity_resolution_status?: string | null;
  payload: Record<string, unknown>;
  business_impact: {
    affected_services: string[];
    downstream_entities: string[];
    estimated_cost_usd: number | null;
    sla_breach_risk: boolean;
    customers_at_risk: string[];
  };
  related_event_ids: string[];
  parent_event_id: string | null;
  causal_chain_id: string | null;
  ai_tags?: string[] | null;
  anomaly_score: null;
  embedding_stored: boolean;
  embedding_decided_at: string | null;
  embedding_score_at_decision: number | null;
  forecast_model_ids: string[];
  resolution: {
    status: string;
    assigned_to: string | null;
    resolved_at: string | null;
    resolution: string | null;
    time_to_detect_sec: number | null;
    time_to_resolve_sec: number | null;
  };
}

export interface JoinEntry {
  normalized: NormalizedEventShape | null;
  anomaly: AnomalyEvent | null;
  normalizedAt: number;
}
