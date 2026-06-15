export interface AnomalyEvent {
  event_id: string;
  organization_id: string;
  anomaly_score: number;
  final_severity: string;
  severity_score: number;
  scored_at: string;
  model_version?: string;
}
