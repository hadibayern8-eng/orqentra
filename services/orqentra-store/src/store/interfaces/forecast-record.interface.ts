export interface ForecastRecord {
  forecast_id: string;
  organization_id: string;
  model_id: string;
  trigger_event_id: string | null;
  probability: number;
  predicted_event_type: string;
  predicted_at: string;
  forecast_window_hours: number;
  antecedents: unknown;
}
