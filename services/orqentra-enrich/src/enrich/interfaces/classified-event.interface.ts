/**
 * Shape consumed from orqentra.pipeline.classified.
 * Includes all pipeline-internal fields (routing_config, classified_route, etc.)
 * that are stripped before publishing the normalized UES event.
 */
export interface ClassifiedEntity {
  canonical_id: string;
  type: string;
  name: string;
  role: 'causal' | 'affected' | 'notified';
  resolution_method: 'exact' | 'fuzzy' | 'proposed';
  similarity?: number;
}

export interface ClassifiedEvent {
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
  entities: ClassifiedEntity[];
  entity_resolution_status: 'resolved' | 'unresolved' | 'new';
  routing_config: {
    graph_engine: 'age' | 'neo4j';
    kafka_topic_mode: 'priority' | 'bulk';
  };
  resolution_time: string;
  category: string;
  subcategory: string;
  preliminary_severity: string;
  ai_tags: string[];
  classification_time: string;
  classification_rule_id: string;
  classified_route: 'priority' | 'bulk';
  // Optional UES fields that may be carried through the pipeline
  correlation_id?: string | null;
  department?: string | null;
  location?: string | null;
}

export const CLASSIFIED_EVENT_REQUIRED_FIELDS: (keyof ClassifiedEvent)[] = [
  'event_id',
  'organization_id',
  'connector_id',
  'source_idempotency_key',
  'source_category',
  'source_system',
  'processing_time',
  'event_time',
  'category',
  'subcategory',
  'preliminary_severity',
  'entities',
  'payload',
  'classified_route',
];
