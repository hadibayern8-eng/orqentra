/**
 * AC-0 — one entry of `GET /v1/connector-types`: server-owned metadata about a connector TYPE that may be added.
 *
 * Mirrors the backend `ConnectorTypeResponse` exactly. It describes an adapter type, never a connector instance: there
 * is no connector id, organization, credential reference, configuration or secret here. `source_system` is the type's
 * canonical identity — a plain lookup value, never a module path or a component name.
 */
export interface ConnectorTypeEventDefinition {
  event_type: string;
  default_category: string;
  default_subcategory: string;
  default_severity: string;
  default_ai_tags: string[];
}

export interface ConnectorTypeRegistrationDefaults {
  retry_policy: { max_retries: number; backoff_strategy: string; dlq_topic: string };
  rate_limit_policy: { max_requests_per_minute: number; burst_ceiling: number };
  ues_mapping: Record<string, Record<string, string>>;
  version: string;
  backfill_supported: boolean;
  incremental_sync_supported: boolean;
}

export interface ConnectorType {
  source_system: string;
  display_name: string;
  connector_type: string;
  /** What the TYPE implements. Per-connector executability is the capabilities endpoint, not this. */
  capabilities: string[];
  auth_methods: string[];
  transport_modes: string[];
  default_polling_interval_sec: number | null;
  declarable_event_types: ConnectorTypeEventDefinition[];
  required_event_types: string[];
  initial_event_type_definitions: ConnectorTypeEventDefinition[];
  registration_defaults: ConnectorTypeRegistrationDefaults;
}
