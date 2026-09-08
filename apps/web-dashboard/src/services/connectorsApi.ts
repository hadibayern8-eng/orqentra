import type { Connector, OdooSyncPlan } from '@/types/connector';
import type { OdooDiscoveryDetail } from '@/types/connectorRead';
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
// getSyncHistoryOdoo and getOdooDiscovery were REMOVED in C+1-D.
//
// They read /v1/connectors/odoo/sync-history and /v1/connectors/odoo/discovery, which resolve the
// connector by SOURCE SYSTEM. Unlike the execution routes retired in D5-B2, an ambiguous read could
// not run an operation against the wrong instance — but it did show ONE instance's history and
// discovery under ANOTHER instance's name, and with two Odoo connectors in a tenant both adapter
// rows displayed identical data. The replacements are addressed by connector id:
//
//   GET /v1/connectors/{connectorId}/sync-history        services/connectorReadApi.ts
//   GET /v1/connectors/{connectorId}/discovery           services/connectorReadApi.ts
//   GET /v1/connectors/{connectorId}/odoo/discovery-detail   below — Odoo-specific, so it stays here
//
// The two backend routes remain LIVE and unchanged; C+1-D only removes the frontend callers.
// Retirement is C+1-E's separately approved decision.

/**
 * ODOO-SPECIFIC discovery detail for exactly this connector instance.
 *
 * The four fields the Odoo discovery panel renders that have no generic meaning — odoo_version,
 * api_mode, timezone, date_format. It lives in this Odoo-scoped module, not in the generic
 * connectorReadApi.ts, because the `odoo` path segment selects a SOURCE-SPECIFIC CONTRACT and the
 * C+1 architecture review explicitly rejected a generic detail abstraction whose response type
 * varies by adapter.
 *
 * The connector instance is still named by `{connectorId}` alone — the `odoo` segment never selects
 * it. Returns null on 404, which is the answer both when no snapshot exists and when the connector
 * is not an Odoo connector at all; the backend deliberately makes those indistinguishable so a
 * wrong-source connector's existence is never disclosed.
 */
export async function getOdooDiscoveryDetail(
  connectorId: string,
): Promise<OdooDiscoveryDetail | null> {
  const res = await apiFetch(`/v1/connectors/${connectorId}/odoo/discovery-detail`);
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get Odoo discovery detail failed: ${res.status}`);
  const json = (await res.json()) as { data: OdooDiscoveryDetail };
  return json.data;
}

/**
 * Returns null when no sync plan exists yet.
 *
 * PRODUCTION-DEAD since C+1-D: no component calls this. It is deliberately CARRIED, not deleted —
 * its route, its legacy DTOs and the three backend test suites that pin the route by literal path
 * retire together in C+1-E, and splitting that across two subphases would leave C+1-E reading a
 * partial diff. Do not reintroduce it as a fallback for either cut-over read.
 */
export async function getOdooSyncPlan(): Promise<OdooSyncPlan | null> {
  const res = await apiFetch('/v1/connectors/odoo/sync-plan');
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get sync plan failed: ${res.status}`);
  const json = (await res.json()) as { data: OdooSyncPlan };
  return json.data;
}
