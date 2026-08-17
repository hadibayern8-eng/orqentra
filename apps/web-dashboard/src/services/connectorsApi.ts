import type {
  Connector,
  OdooConfigureRequest,
  OdooConfigResponse,
  OdooTestResult,
  OdooSyncResult,
  OdooSyncRun,
  OdooDiscoverySnapshot,
  OdooSyncPlan,
  OdooBackfillRequest,
  OdooBackfillResult,
} from '@/types/connector';
import { apiFetch, apiGet, apiSend } from '@/auth/apiClient';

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

/** Returns null when no Odoo connector is configured for this tenant yet. */
export async function getOdooConfig(): Promise<OdooConfigResponse | null> {
  const res = await apiFetch('/v1/connectors/odoo/config');
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get config failed: ${res.status}`);
  const json = (await res.json()) as { data: OdooConfigResponse };
  return json.data;
}

export async function configureOdooConnector(req: OdooConfigureRequest): Promise<Connector> {
  return apiSend<Connector>('/v1/connectors/odoo/configure', 'POST', req);
}

export async function testOdooConnection(): Promise<OdooTestResult> {
  return apiSend<OdooTestResult>('/v1/connectors/odoo/test-connection', 'POST');
}

export async function syncNowOdoo(): Promise<OdooSyncResult> {
  return apiSend<OdooSyncResult>('/v1/connectors/odoo/sync-now', 'POST');
}

export async function getSyncHistoryOdoo(): Promise<OdooSyncRun[]> {
  return (await apiGet<OdooSyncRun[]>('/v1/connectors/odoo/sync-history')) ?? [];
}

export async function runOdooDiscovery(): Promise<OdooDiscoverySnapshot> {
  return apiSend<OdooDiscoverySnapshot>('/v1/connectors/odoo/discovery/run', 'POST');
}

/** Returns null when discovery has never been run for this tenant. */
export async function getOdooDiscovery(): Promise<OdooDiscoverySnapshot | null> {
  const res = await apiFetch('/v1/connectors/odoo/discovery');
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get discovery failed: ${res.status}`);
  const json = (await res.json()) as { data: OdooDiscoverySnapshot };
  return json.data;
}

/**
 * Backfill surfaces the server's own error message when present, because it carries actionable
 * detail (which models failed, why) rather than a bare status.
 */
export async function backfillOdoo(request: OdooBackfillRequest): Promise<OdooBackfillResult> {
  const res = await apiFetch('/v1/connectors/odoo/backfill', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
  });
  if (!res.ok) {
    const errJson = (await res.json().catch(() => null)) as
      | { errors?: Array<{ message: string }> }
      | null;
    throw new Error(errJson?.errors?.[0]?.message ?? `Backfill failed: ${res.status}`);
  }
  const json = (await res.json()) as { data: OdooBackfillResult };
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
