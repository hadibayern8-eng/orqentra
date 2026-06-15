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

const DEFAULT_API_URL = import.meta.env.VITE_ORQENTRA_API_URL ?? 'http://localhost:5000';
const DEFAULT_ORG_ID  = import.meta.env.VITE_ORQENTRA_ORGANIZATION_ID ?? 'org-integration-test-001';

export function buildConnectorsUrl(apiUrl: string, orgId: string): string {
  const url = new URL(`${apiUrl}/v1/connectors`);
  url.searchParams.set('organization_id', orgId);
  return url.toString();
}

export async function fetchConnectors(
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<Connector[]> {
  const url = buildConnectorsUrl(apiUrl, orgId);
  const res = await fetch(url);
  if (!res.ok) throw new Error(`Failed to fetch connectors: ${res.status}`);
  const json = await res.json() as { data: Connector[] };
  return json.data ?? [];
}

// ── Odoo-specific API calls ───────────────────────────────────────────────────

export async function getOdooConfig(
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<OdooConfigResponse | null> {
  const url = `${apiUrl}/v1/connectors/odoo/config?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url);
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get config failed: ${res.status}`);
  const json = await res.json() as { data: OdooConfigResponse };
  return json.data;
}

export async function configureOdooConnector(
  req: OdooConfigureRequest,
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<Connector> {
  const url = `${apiUrl}/v1/connectors/odoo/configure?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(req),
  });
  if (!res.ok) throw new Error(`Configure failed: ${res.status}`);
  const json = await res.json() as { data: Connector };
  return json.data;
}

export async function testOdooConnection(
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<OdooTestResult> {
  const url = `${apiUrl}/v1/connectors/odoo/test-connection?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url, { method: 'POST' });
  if (!res.ok) throw new Error(`Test connection failed: ${res.status}`);
  const json = await res.json() as { data: OdooTestResult };
  return json.data;
}

export async function syncNowOdoo(
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<OdooSyncResult> {
  const url = `${apiUrl}/v1/connectors/odoo/sync-now?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url, { method: 'POST' });
  if (!res.ok) throw new Error(`Sync failed: ${res.status}`);
  const json = await res.json() as { data: OdooSyncResult };
  return json.data;
}

export async function getSyncHistoryOdoo(
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<OdooSyncRun[]> {
  const url = `${apiUrl}/v1/connectors/odoo/sync-history?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url);
  if (!res.ok) throw new Error(`Sync history failed: ${res.status}`);
  const json = await res.json() as { data: OdooSyncRun[] };
  return json.data ?? [];
}

// ── Odoo discovery API calls ──────────────────────────────────────────────────

export async function runOdooDiscovery(
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<OdooDiscoverySnapshot> {
  const url = `${apiUrl}/v1/connectors/odoo/discovery/run?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url, { method: 'POST' });
  if (!res.ok) throw new Error(`Discovery failed: ${res.status}`);
  const json = await res.json() as { data: OdooDiscoverySnapshot };
  return json.data;
}

export async function getOdooDiscovery(
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<OdooDiscoverySnapshot | null> {
  const url = `${apiUrl}/v1/connectors/odoo/discovery?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url);
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get discovery failed: ${res.status}`);
  const json = await res.json() as { data: OdooDiscoverySnapshot };
  return json.data;
}

export async function backfillOdoo(
  request: OdooBackfillRequest,
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<OdooBackfillResult> {
  const url = `${apiUrl}/v1/connectors/odoo/backfill?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(request),
  });
  if (!res.ok) {
    const errJson = await res.json().catch(() => null) as { errors?: Array<{ message: string }> } | null;
    const msg = errJson?.errors?.[0]?.message ?? `Backfill failed: ${res.status}`;
    throw new Error(msg);
  }
  const json = await res.json() as { data: OdooBackfillResult };
  return json.data;
}

export async function getOdooSyncPlan(
  orgId  = DEFAULT_ORG_ID,
  apiUrl = DEFAULT_API_URL,
): Promise<OdooSyncPlan | null> {
  const url = `${apiUrl}/v1/connectors/odoo/sync-plan?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url);
  if (res.status === 404) return null;
  if (!res.ok) throw new Error(`Get sync plan failed: ${res.status}`);
  const json = await res.json() as { data: OdooSyncPlan };
  return json.data;
}
