/**
 * GENERIC CONNECTOR READS — the source-agnostic read contracts (Phase C+1-D).
 *
 * These mirror the backend's C+1-B/C+1-C1/C+1-C2 read contracts
 * (ConnectorHistoryContracts.cs, ConnectorDiscoveryReadContracts.cs,
 * ConnectorOperationContracts.cs), whose routes all live under /v1/connectors/{connectorId}/.
 * As with connectorExecution.ts, the point of the shape is the ADDRESSING:
 *
 *   organization_id  TENANT    — from the validated JWT. The client never supplies it.
 *   connector_id     INSTANCE  — from the ROUTE. The only identity the client chooses.
 *   source_system    ADAPTER   — read from the persisted connector row, never from the request.
 *
 * They replace the source-wide reads GET /v1/connectors/odoo/sync-history and
 * GET /v1/connectors/odoo/discovery, which resolved the connector by SOURCE SYSTEM and so could
 * only ever be correct while a tenant had exactly one Odoo connector. Unlike the execution routes
 * retired in D5-B2, an ambiguous READ could not run an operation against the wrong instance — but
 * it did SHOW one instance's history and discovery under another instance's name, which is its own
 * kind of wrong answer.
 *
 * Nothing here is Odoo-shaped. OdooDiscoveryDetail is the single deliberate exception and is
 * documented as such below.
 */

/**
 * One synchronization run, source-independent.
 *
 * Field-for-field identical to the legacy `OdooSyncRun` the retired source-wide route returned (its
 * frontend type was removed with that route in C+1) — the backend's own
 * ConnectorSyncRun doc comment records that every field there was already adapter-independent, so
 * nothing was renamed when the generic contract was introduced. That is why the cutover needs no
 * mapping layer: the same 13 fields arrive under the same wire names from the new route.
 */
export interface ConnectorSyncRun {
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

/**
 * One page of synchronization history.
 *
 * `total` is deliberately absent: the backend returns `pagination.total: null` for this route, so a
 * true run count is never available to the client and the UI must never present the page size as a
 * total. `hasMore` is what makes truncation honest instead.
 */
export interface ConnectorHistoryPageResult {
  runs: ConnectorSyncRun[];
  hasMore: boolean;
  /**
   * The opaque cursor for the page AFTER this one, or null when there is none.
   *
   * C+1-D has no next-page interaction and no component stores this. It is parsed and exposed
   * anyway so that adding pagination later is a UI change only, with no client redesign — and so a
   * regression that stopped returning it is caught by a test rather than discovered by the feature
   * that needs it.
   */
  cursor: string | null;
}

/**
 * One thing discovered on a connector's source system — source-neutral by construction: an Odoo
 * model, a database table, an API object or a stream all map onto it.
 *
 * `group` is whatever grouping the source reports (for Odoo, its functional domain) and is null
 * when the source groups nothing. No source-system vocabulary appears here: there is no ORM model
 * name field, no module list, no fixed domain taxonomy.
 */
export interface ConnectorDiscoveredEntity {
  name: string;
  group: string | null;
  field_count: number;
  available: boolean;
  accessible: boolean;
  recommended_for_sync: boolean;
  warnings: string[];
  access_error: string | null;
}

/**
 * The latest PERSISTED discovery snapshot for one connector instance.
 *
 * A read, never an execution: `POST /v1/connectors/{connectorId}/discovery` still runs discovery.
 * There is no "never run" status — when no snapshot has ever been persisted the route answers 404
 * and the client maps that to null, so an absent snapshot is representable exactly once.
 */
export interface ConnectorDiscoverySnapshot {
  connector_id: string;
  organization_id: string;
  status: string;
  error: string | null;
  discovered_at: string;
  entities: ConnectorDiscoveredEntity[];
}

/**
 * ODOO-SPECIFIC discovery detail — the deliberate exception in this module.
 *
 * Exactly the four fields the Odoo discovery panel renders that have no generic meaning. It comes
 * from GET /v1/connectors/{connectorId}/odoo/discovery-detail, a strongly typed Odoo-only route.
 * The C+1 architecture review explicitly REJECTED a generic "discovery detail" abstraction whose
 * response type varies by adapter, so there is no shared interface for this and no discriminator: a
 * future second adapter needing its own detail gets its own typed route and its own type.
 *
 * Every other field the legacy OdooDiscoverySnapshot/OdooSyncPlan DTOs carried (modules, sync_type,
 * priority, required_fields_available, available_fields, missing_fields, and OdooSyncPlan's
 * duplicate copies of the identity fields) is dead weight the panel never read and is deliberately
 * not carried forward.
 */
export interface OdooDiscoveryDetail {
  odoo_version: string | null;
  api_mode: string | null;
  timezone: string | null;
  date_format: string | null;
}

/**
 * WHAT THIS CONNECTOR INSTANCE MAY CURRENTLY BE ASKED TO DO (AF-4).
 *
 * Mirrors the backend ConnectorCapabilitiesResponse from GET /v1/connectors/{connectorId}/capabilities.
 * `capabilities` is the snake_case, ordinal-sorted list of the adapter's declared flags — test_connection,
 * discovery, sync, incremental_sync, backfill, polling, webhook, grpc_streaming — with one runtime rule applied
 * server-side: `polling` appears only when this deployment can actually execute scheduled runs for the source.
 *
 * This is PER-CONNECTOR truth, deliberately distinct from the AC-0 connector-TYPE capabilities in the catalog
 * (what a type can support). Row actions read this one. The UI never infers an operation from source_system,
 * connector_type, transport_mode or registration flags, and an identifier it does not recognise is ignored.
 */
export interface ConnectorCapabilitiesResult {
  connector_id: string;
  source_system: string;
  connector_type: string;
  capabilities: string[];
}
