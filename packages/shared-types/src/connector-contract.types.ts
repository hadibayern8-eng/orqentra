import type { EventCategory, Severity } from './universal-event.types.js';

export type ConnectorType = 'erp' | 'collaboration' | 'it_infrastructure' | 'industrial';
export type AuthMethod = 'oauth2' | 'api_key' | 'basic' | 'mtls' | 'saml';
export type TransportMode = 'polling' | 'webhook' | 'grpc_stream';
export type BackoffStrategy = 'linear' | 'exponential';

export interface EventTypeDefinition {
  event_type: string;
  default_category: EventCategory;
  default_subcategory: string;
  default_severity: Severity;
  default_ai_tags?: string[];
}

/** Source field → UES field mapping. Keys are event_type names. */
export type UesMapping = Record<string, Record<string, string>>;

export interface RetryPolicy {
  max_retries: number;
  backoff_strategy: BackoffStrategy;
  dlq_topic: string;
}

export interface RateLimitPolicy {
  max_requests_per_minute: number;
  burst_ceiling: number;
}

/**
 * Registered connector configuration.
 * Mirrors /contracts/connector-contract.schema.json v1.
 *
 * Invariants:
 * - Connectors publish ONLY to orqentra.raw.events.* topics
 * - credential_ref is always a Vault path — never a credential value
 * - Every connector must implement test_connection without producing events
 * - event_type_definitions must be declared before events of that type are accepted
 */
export interface ConnectorContract {
  connector_id: string;
  connector_type: ConnectorType;
  source_system: string;
  auth_method: AuthMethod;
  /** Vault path — NEVER the actual credential value */
  credential_ref: string;
  transport_mode: TransportMode;
  /** Required when transport_mode = 'polling' */
  polling_interval_sec?: number;
  event_type_definitions: EventTypeDefinition[];
  ues_mapping: UesMapping;
  retry_policy: RetryPolicy;
  rate_limit_policy: RateLimitPolicy;
  organization_id: string;
  version: string;
  enabled: boolean;
  backfill_supported?: boolean;
  incremental_sync_supported?: boolean;
  data_retention_policy?: string;
  sync_log_retention_days?: number;
}

/** Runtime health snapshot — not part of the persisted contract */
export interface ConnectorHealthStatus {
  connector_id: string;
  organization_id: string;
  is_healthy: boolean;
  last_successful_sync_at: string | null;
  last_error: string | null;
  consecutive_failures: number;
  checked_at: string;
}
