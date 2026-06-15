export interface OrqentraEvent {
  event_id: string;
  organization_id: string;
  event_time: string;
  ingestion_time: string;
  source_system: string;
  source_category: string;
  source_raw: string | null;
  connector_id: string;
  department: string | null;
  location: string | null;
  category: string;
  subcategory: string;
  preliminary_severity: string;
  final_severity: string | null;
  entity_resolution_status: string | null;
  payload: Record<string, unknown>;
  entities: EntityRef[];
}

export interface EntityRef {
  name?: string;
  type?: string;
  role?: string;
}
