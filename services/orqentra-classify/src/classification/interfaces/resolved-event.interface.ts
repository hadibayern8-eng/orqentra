/**
 * The shape published by orqentra-resolve to orqentra.pipeline.resolved.
 * orqentra-classify consumes this as its input.
 */
export interface ResolvedEntity {
  canonical_id: string;
  type: string;
  name: string;
  role: 'causal' | 'affected' | 'notified';
  resolution_method: 'exact' | 'fuzzy' | 'proposed';
  similarity?: number;
}

export interface RoutingConfig {
  graph_engine: 'age' | 'neo4j';
  kafka_topic_mode: 'priority' | 'bulk';
}

export interface ResolvedEvent {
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
  entities: ResolvedEntity[];
  entity_resolution_status: 'resolved' | 'unresolved' | 'new';
  routing_config: RoutingConfig;
  resolution_time: string;
}

export const RESOLVED_EVENT_REQUIRED_FIELDS: (keyof ResolvedEvent)[] = [
  'event_id',
  'organization_id',
  'connector_id',
  'source_idempotency_key',
  'source_category',
  'source_system',
  'source_raw',
  'arrival_lag_sec',
  'is_late_arrival',
  'validation_time',
  'resolution_time',
  'routing_config',
];
