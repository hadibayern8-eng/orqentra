import type {
  Connector,
  OdooSyncRun,
  OdooDiscoverySnapshot,
  OdooSyncPlan,
} from '@/types/connector';
import { apiFetch, apiGet } from '@/auth/apiClient';

/**
 * Connector and Odoo endpoints.
 *
 * No function takes an organization id. The tenant is resolved server-side from the
 * authenticated token's `org` claim, so the client cannot choose which organization it reads or
 * writes — that authority was removed with the `?organization_id=` fallback.
 */

export async function fetchConnectors(): Promise<Connector[]> {
  return (await apiGet<Connector[]>('/v1/connectors')) ?? [];
}

// ── Odoo-specific API calls ───────────────────────────────────────────────────

// getOdooConfig and configureOdooConnector were REMOVED in D5-B2.
//
// Both routes are now 410 tombstones. Configuration moved to the generic, source-agnostic API in
// services/connectorConfigurationApi.ts, addressed by connector id.
//
// The read had a second reason to go: it returned the FROZEN legacy snapshot, so from the adoption
// candidate onwards it would have disagreed with GET /v1/connectors/{id}/configuration — two
// representations of the same thing, differing.

// testOdooConnection, syncNowOdoo, runOdooDiscovery and backfillOdoo were REMOVED in the
// D5-B2 correction.
//
// They addressed operations by SOURCE SYSTEM (/v1/connectors/odoo/test-connection), which cannot
// name which Odoo connector to run once a tenant has more than one. Execution now goes through
// services/connectorExecutionApi.ts, where every route carries the connector id:
//
//   POST /v1/connectors/{connectorId}/test-connection
//   POST /v1/connectors/{connectorId}/discovery
//   POST /v1/connectors/{connectorId}/sync
//   POST /v1/connectors/{connectorId}/backfill
//
// The three GET helpers below still use sole-instance routes because no generic connector-id
// equivalent exists for them yet. They are READS of persisted state, not execution: they spend no
// credential and contact no external system, so an ambiguous instance cannot cause a wrong-target
// operation. They are carried debt, tracked for the phase that adds generic read routes.

export async function getSyncHistoryOdoo(): Promise<OdooSyncRun[]> {
  return (await apiGet<OdooSyncRun[]>('/v1/connectors/odoo/sync-history')) ?? [];
}

/** Returns null when discovery has never been run for this tenant. */
export async function getOdooDiscovery(): Promise<OdooDiscoverySnapshot | null> {
  const res = await apiFetch('/v1/connectors/odoo/discovery');
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get discovery failed: ${res.status}`);
  const json = (await res.json()) as { data: OdooDiscoverySnapshot };
  return json.data;
}

/** Returns null when no sync plan exists yet. */
export async function getOdooSyncPlan(): Promise<OdooSyncPlan | null> {
  const res = await apiFetch('/v1/connectors/odoo/sync-plan');
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get sync plan failed: ${res.status}`);
  const json = (await res.json()) as { data: OdooSyncPlan };
  return json.data;
}
