export interface ConnectorLastError {
  message: string;
  occurred_at: string;
}

export interface ConnectorHealth {
  health_status: string;
  last_successful_sync_at: string | null;
  last_error: ConnectorLastError | null;
  /** Count of events actually stored in ClickHouse today — the source of truth for Events Today. */
  events_ingested_today: number;
  /** Total records fetched from the source system across all sync runs today. */
  records_fetched_today: number;
  /** Total duplicate records skipped (idempotency hits) across all sync runs today. */
  duplicates_skipped_today: number;
  consecutive_failures: number;
}

export interface Connector {
  connector_id: string;
  organization_id: string;
  connector_type: string;
  source_system: string;
  auth_method: string;
  // credentials_configured: REMOVED in D5. Reference presence is not secret presence;
  // GET /v1/connectors/{id}/configuration is authoritative.
  transport_mode: string;
  polling_interval_sec: number | null;
  version: string;
  enabled: boolean;
  backfill_supported: boolean | null;
  incremental_sync_supported: boolean | null;
  data_retention_policy: string | null;
  sync_log_retention_days: number | null;
  created_at: string;
  updated_at: string;
  health: ConnectorHealth;
}

// ── Odoo-specific types ───────────────────────────────────────────────────────

export type OdooApiMode = 'auto' | 'xmlrpc' | 'json2' | 'legacy_jsonrpc';

export interface OdooConfigureRequest {
  url: string;
  database: string;
  username: string;
  api_key: string;
  api_mode?: OdooApiMode;
}

export interface OdooConfigResponse {
  url: string;
  database: string;
  username: string;
  api_mode: OdooApiMode;
  detected_api_mode?: OdooApiMode | null;
  detected_odoo_version?: string | null;
}

export interface OdooTestResult {
  success: boolean;
  message: string;
  checked_at: string;
  mock_mode: boolean;
  detected_api_mode?: OdooApiMode | null;
  odoo_version?: string | null;
}

export interface OdooModelSyncResult {
  model: string;
  records_fetched: number;
  events_dispatched: number;
  duplicates_skipped: number;
  failed_records: number;
  status: 'success' | 'partial_success' | 'failed';
}

export interface OdooSkippedModelResult {
  model: string;
  reason: string;
}

export interface OdooSyncResult {
  sync_run_id: string;
  events_dispatched: number;
  sync_mode: string;
  status: string;
  completed_at: string;
  records_fetched?: number;
  duplicates_skipped?: number;
  failed_records?: number;
  error: string | null;
  models?: OdooModelSyncResult[] | null;
  skipped_models?: OdooSkippedModelResult[] | null;
  warnings?: string[] | null;
}

export interface OdooSyncRun {
  sync_run_id: string;
  connector_id: string;
  organization_id: string;
  mode: string;
  trigger: string;
  started_at: string;
  finished_at: string | null;
  status: string;
  records_fetched: number;
  events_dispatched: number;
  duplicates_skipped: number;
  failed_records: number;
  error_message: string | null;
}

export type OdooConnectorState =
  | 'idle'
  | 'configuring'
  | 'testing'
  | 'connection-healthy'
  /**
   * The source answered, but the backend could not certify the configuration that was tested —
   * it changed mid-test, a credential change is in flight, or the connector went away. A caveat,
   * NOT an error: rendering this red would tell an operator to fix a connector that is working.
   */
  | 'connection-warning'
  | 'connection-error'
  | 'syncing'
  | 'sync-complete'
  | 'sync-error';

// ── Odoo backfill types ───────────────────────────────────────────────────────

export type OdooBackfillMode =
  | 'rebuild_missing_events'
  | 'force_republish'
  | 'reset_sync_state';

export interface OdooBackfillRequest {
  mode: OdooBackfillMode;
  models?: string[];
  from?: string;
  to?: string;
  dry_run?: boolean;
  /** Required when mode = 'force_republish'. Must be true to confirm intent. */
  confirm_force_republish?: boolean;
}

export interface OdooBackfillModelResult {
  model: string;
  records_scanned: number;
  events_missing: number;
  events_republished: number;
  events_already_present: number;
  failed_records: number;
  status: 'success' | 'partial_success' | 'failed' | 'skipped' | 'dry_run' | 'cleared';
  error?: string | null;
  /** Auto-detected recovery window start (max event_time from ClickHouse). Null = no prior events found. */
  detected_from?: string | null;
}

export interface OdooBackfillResult {
  mode: OdooBackfillMode;
  dry_run: boolean;
  models: OdooBackfillModelResult[];
  total_records_scanned: number;
  total_events_missing: number;
  total_events_republished: number;
  total_events_already_present: number;
  total_failed_records: number;
  status: string;
  started_at: string;
  completed_at: string;
  warnings: string[];
}

// ── Odoo discovery types ──────────────────────────────────────────────────────

export interface OdooDiscoveryModelResult {
  model: string;
  available: boolean;
  accessible: boolean;
  sync_enabled_recommended: boolean;
  sync_type: string;
  priority: 'core' | 'optional' | 'context';
  required_fields_available: boolean;
  available_fields: string[];
  missing_fields: string[];
  warnings: string[];
  access_error: string | null;
}

export interface OdooDiscoveryDomain {
  domain: string;
  status: 'available' | 'partial' | 'unavailable';
  priority: string;
  models: OdooDiscoveryModelResult[];
}

export interface OdooSyncPlan {
  organization_id: string;
  connector_id: string;
  odoo_version: string | null;
  api_mode: string | null;
  timezone: string | null;
  date_format: string | null;
  modules_detected: string[];
  domains: OdooDiscoveryDomain[];
  recommended_next_syncs: string[];
}

export interface OdooDiscoverySnapshot {
  snapshot_id: string;
  organization_id: string;
  connector_id: string;
  odoo_version: string | null;
  api_mode: string | null;
  timezone: string | null;
  date_format: string | null;
  modules: string[];
  sync_plan: OdooSyncPlan;
  status: 'success' | 'partial' | 'failed' | 'pending';
  error: string | null;
  discovered_at: string;
}
