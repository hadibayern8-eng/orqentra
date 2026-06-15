export interface CorrelationRecord {
  correlation_id: string;
  organization_id: string;
  root_cause_event_id: string;
  affected_event_ids: string[];
  rca_summary: string;
  rca_confidence: number;
  causal_chain: unknown;
  correlated_at: string;
}
