/**
 * GENERIC CONNECTOR EXECUTION — the source-agnostic operation contract.
 *
 * These mirror ConnectorExecutionDtos.cs, whose routes all live under
 * /v1/connectors/{connectorId}/. The point of the shape is the addressing, not the payload:
 *
 *   organization_id  TENANT    — from the validated JWT. The client never supplies it.
 *   connector_id     INSTANCE  — from the ROUTE. The only identity the client chooses.
 *   source_system    ADAPTER   — read from the persisted connector row, never from the request.
 *
 * The retired sole-instance routes (/v1/connectors/odoo/test-connection and friends) resolved the
 * connector by source system, which is only ever correct while exactly one Odoo connector exists
 * per tenant. Registering a second one made those routes ambiguous — and the ambiguity resolves
 * silently, to whichever row the server picks, which is the worst possible failure mode for an
 * operation that spends a credential and contacts an external system.
 */

/** succeeded | partially_succeeded | failed | skipped — branch on THIS, never on `message`. */
export type ConnectorOperationStatus =
  | 'succeeded'
  | 'partially_succeeded'
  | 'failed'
  | 'skipped';

/** Fields every generic execution response carries. */
export interface ConnectorOperationResponse {
  connector_id: string;
  source_system: string;
  operation: 'test_connection' | 'discovery' | 'sync' | 'backfill' | 'health' | string;
  status: ConnectorOperationStatus | string;
  started_at: string;
  completed_at: string;
  message: string | null;
  warnings: string[];
}

export interface ConnectorTestConnectionResult extends ConnectorOperationResponse {
  source_version: string | null;
}

export interface ConnectorDiscoveredEntity {
  name: string;
  available: boolean;
  accessible: boolean;
  recommended_for_sync: boolean;
  group: string | null;
  field_count: number;
}

/**
 * RUNTIME EVENT-TYPE H1c — Discovery's OBSERVATIONAL coverage report (backend ConnectorEventTypeCoverageResponse).
 *
 * `status`: covered | incomplete (some producible type is not declared; the next sync is refused until the declaration
 * is widened) | declaration_unusable | undeterminable. `missing_event_types` is the ordinal-sorted list for `incomplete`
 * and empty otherwise. Discovery never widens the declaration itself.
 */
export interface ConnectorEventTypeCoverage {
  status: 'covered' | 'incomplete' | 'declaration_unusable' | 'undeterminable' | string;
  missing_event_types: string[];
}

export interface ConnectorDiscoveryResult extends ConnectorOperationResponse {
  entities: ConnectorDiscoveredEntity[];
  entities_discovered: number;
  entities_recommended_for_sync: number;
  source_version: string | null;
  /** Null when no report applies (a failed discovery). */
  event_type_coverage?: ConnectorEventTypeCoverage | null;
}

export interface ConnectorSyncExecutionResult extends ConnectorOperationResponse {
  run_id: string;
  records_fetched: number;
  events_published: number;
  duplicates_skipped: number;
  failed_records: number;
}

/**
 * A run that did not fully succeed. Kept as a helper rather than inlined comparisons so the
 * "never parse the human-readable message" rule has one place to be enforced.
 */
export function operationSucceeded(result: ConnectorOperationResponse): boolean {
  return result.status === 'succeeded';
}

export function operationFailed(result: ConnectorOperationResponse): boolean {
  return result.status === 'failed';
}

/**
 * Backfill mode. THE GENERIC VOCABULARY, which differs from the retired Odoo route's:
 * `rebuild_missing`, not `rebuild_missing_events`. The backend maps this explicitly and throws on
 * an unknown value rather than defaulting, so a typo becomes a 400 instead of silently running the
 * safe-sounding mode.
 */
export type ConnectorBackfillMode =
  | 'rebuild_missing'
  | 'force_republish'
  | 'reset_sync_state';

export interface ConnectorBackfillRequest {
  mode: ConnectorBackfillMode;
  /** Logical units to target. Omitted means "let the adapter decide from its own plan". */
  entities?: string[];
  from?: string;
  to?: string;
  dry_run?: boolean;
  /** Required when mode is force_republish. Must be true to confirm intent. */
  confirm_force_republish?: boolean;
}

/**
 * Per-unit detail. `key` is whatever the adapter calls its execution unit — an Odoo model, and for
 * another source system whatever it processes independently. The UI must not interpret it beyond
 * displaying it.
 */
export interface ConnectorOperationItemResult {
  key: string;
  status: ConnectorOperationStatus | string;
  records_scanned: number;
  events_missing: number;
  events_published: number;
  events_already_present: number;
  failed_records: number;
  detected_from: string | null;
  error: string | null;
}

export interface ConnectorBackfillResult extends ConnectorOperationResponse {
  mode: ConnectorBackfillMode | string;
  dry_run: boolean;
  records_scanned: number;
  events_missing: number;
  events_published: number;
  events_already_present: number;
  failed_records: number;
  /** EMPTY IS VALID — it means the adapter reported totals only, not that nothing happened. */
  item_results: ConnectorOperationItemResult[];
}
