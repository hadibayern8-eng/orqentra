import { describe, it, expect, vi, afterEach } from 'vitest';
import {
  getConnectorSyncHistory, getConnectorDiscovery, getConnectorCapabilities,
} from '@/services/connectorReadApi';

/**
 * THE CONNECTOR-INSTANCE INVARIANT, FOR READS (Phase C+1-D).
 *
 * The sibling of connectorExecutionApi.test.ts, and it exists for the same reason: to fail if a
 * read ever goes back to addressing a connector by SOURCE SYSTEM.
 * `/v1/connectors/odoo/sync-history` is only unambiguous while a tenant has exactly one Odoo
 * connector. An ambiguous READ could not run an operation against the wrong instance — but it did
 * SHOW one instance's history and discovery under another instance's name, so both adapter rows of
 * a two-Odoo tenant displayed identical data.
 *
 *   organization_id  TENANT    — from the JWT, never in the URL
 *   connector_id     INSTANCE  — in the PATH, the only identity the client chooses
 *   source_system    ADAPTER   — from the persisted row, never sent
 */
vi.mock('@/auth/accessTokenStore', () => ({
  getAccessToken: () => 'read-token', setAccessToken: vi.fn(), clearAccessToken: vi.fn(),
}));

const CONNECTOR_A = 'aaaaaaaa-0000-4000-8000-00000000000a';
const CONNECTOR_B = 'bbbbbbbb-0000-4000-8000-00000000000b';

function stubFetch(response: Record<string, unknown> = {}) {
  const spy = vi.fn().mockResolvedValue({
    ok: true, status: 200, headers: new Headers(),
    json: () => Promise.resolve({ data: [], pagination: null }),
    ...response,
  });
  vi.stubGlobal('fetch', spy);
  return spy;
}

const urlOf = (spy: ReturnType<typeof vi.fn>, i = 0) => spy.mock.calls[i][0] as string;

afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

// ── Addressing ──────────────────────────────────────────────────────────────

describe('reads are addressed by connector instance', () => {
  it('sync history uses /v1/connectors/{connectorId}/sync-history', async () => {
    const spy = stubFetch();
    await getConnectorSyncHistory(CONNECTOR_A);
    expect(urlOf(spy)).toContain(`/v1/connectors/${CONNECTOR_A}/sync-history`);
  });

  it('discovery uses /v1/connectors/{connectorId}/discovery', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: null }) });
    await getConnectorDiscovery(CONNECTOR_A);
    expect(urlOf(spy)).toContain(`/v1/connectors/${CONNECTOR_A}/discovery`);
  });

  it('two connectors never borrow each other’s id', async () => {
    const spy = stubFetch();
    await getConnectorSyncHistory(CONNECTOR_A);
    await getConnectorSyncHistory(CONNECTOR_B);

    expect(urlOf(spy, 0)).toContain(CONNECTOR_A);
    expect(urlOf(spy, 0)).not.toContain(CONNECTOR_B);
    expect(urlOf(spy, 1)).toContain(CONNECTOR_B);
    expect(urlOf(spy, 1)).not.toContain(CONNECTOR_A);
  });

  it('never sends an organization id or a source system', async () => {
    const spy = stubFetch();
    await getConnectorSyncHistory(CONNECTOR_A, { limit: 5, cursor: 'abc' });
    await getConnectorDiscovery(CONNECTOR_A);

    for (const [url] of spy.mock.calls as Array<[string, unknown]>) {
      expect(url).not.toContain('organization_id');
      // The only legitimate "odoo" in a read URL is the discovery-detail route, which lives in the
      // Odoo-scoped client — never in this generic module.
      expect(url).not.toContain('/odoo/');
      expect(url).not.toContain('connectors/odoo');
    }
  });

  it('attaches the bearer token from the shared client', async () => {
    const spy = stubFetch();
    await getConnectorSyncHistory(CONNECTOR_A);
    const [, init] = spy.mock.calls[0] as [string, RequestInit];
    expect((init.headers as Record<string, string>).Authorization).toBe('Bearer read-token');
  });
});

// ── Query encoding ──────────────────────────────────────────────────────────

describe('history query encoding', () => {
  it('sends NO query string when no options are supplied', async () => {
    // The default request is the bare route: the server owns the default page size, and pinning it
    // client-side would duplicate that decision.
    const spy = stubFetch();
    await getConnectorSyncHistory(CONNECTOR_A);
    expect(urlOf(spy)).toContain(`/v1/connectors/${CONNECTOR_A}/sync-history`);
    expect(urlOf(spy)).not.toContain('?');
    expect(urlOf(spy).endsWith('/sync-history')).toBe(true);
  });

  it('encodes limit when supplied', async () => {
    const spy = stubFetch();
    await getConnectorSyncHistory(CONNECTOR_A, { limit: 50 });
    expect(urlOf(spy)).toContain(`/v1/connectors/${CONNECTOR_A}/sync-history?limit=50`);
    expect(urlOf(spy).endsWith('?limit=50')).toBe(true);
  });

  it('URL-encodes the opaque cursor rather than pasting it raw', async () => {
    const spy = stubFetch();
    // A real cursor is base64 and can carry +, / and = — all of which change meaning unescaped.
    await getConnectorSyncHistory(CONNECTOR_A, { cursor: 'ey+J/abc==' });

    const url = urlOf(spy);
    expect(url).toContain('cursor=ey%2BJ%2Fabc%3D%3D');
    expect(url).not.toContain('cursor=ey+J/abc==');
  });

  it('encodes both parameters together', async () => {
    const spy = stubFetch();
    await getConnectorSyncHistory(CONNECTOR_A, { limit: 10, cursor: 'c1' });
    expect(urlOf(spy)).toContain(`/v1/connectors/${CONNECTOR_A}/sync-history?limit=10&cursor=c1`);
    expect(urlOf(spy).endsWith('?limit=10&cursor=c1')).toBe(true);
  });
});

// ── Envelope parsing ────────────────────────────────────────────────────────

describe('history envelope parsing', () => {
  const run = {
    sync_run_id: 'r1', connector_id: CONNECTOR_A, organization_id: 'org',
    mode: 'incremental', trigger: 'manual',
    started_at: '2026-09-01T10:00:00Z', finished_at: '2026-09-01T10:00:05Z',
    status: 'success', records_fetched: 3, events_dispatched: 3,
    duplicates_skipped: 0, failed_records: 0, error_message: null,
  };

  it('returns the runs array', async () => {
    stubFetch({ json: () => Promise.resolve({ data: [run], pagination: null }) });
    const page = await getConnectorSyncHistory(CONNECTOR_A);
    expect(page.runs).toEqual([run]);
  });

  it('parses pagination.has_more === true', async () => {
    stubFetch({
      json: () => Promise.resolve({ data: [run], pagination: { has_more: true, cursor: 'next-1' } }),
    });
    const page = await getConnectorSyncHistory(CONNECTOR_A);
    expect(page.hasMore).toBe(true);
    expect(page.cursor).toBe('next-1');
  });

  it('parses pagination.has_more === false with a null cursor', async () => {
    stubFetch({
      json: () => Promise.resolve({ data: [run], pagination: { has_more: false, cursor: null } }),
    });
    const page = await getConnectorSyncHistory(CONNECTOR_A);
    expect(page.hasMore).toBe(false);
    expect(page.cursor).toBeNull();
  });

  it('defaults to an empty list and hasMore=false when the envelope omits them', async () => {
    stubFetch({ json: () => Promise.resolve({}) });
    const page = await getConnectorSyncHistory(CONNECTOR_A);
    expect(page.runs).toEqual([]);
    expect(page.hasMore).toBe(false);
    expect(page.cursor).toBeNull();
  });

  it('treats a non-boolean has_more as false rather than truthy', async () => {
    // Guards against `has_more: "false"` or similar ever reading as "there is more".
    stubFetch({ json: () => Promise.resolve({ data: [], pagination: { has_more: null } }) });
    const page = await getConnectorSyncHistory(CONNECTOR_A);
    expect(page.hasMore).toBe(false);
  });

  it('throws the shared ApiError shape on a non-ok status', async () => {
    stubFetch({ ok: false, status: 500 });
    await expect(getConnectorSyncHistory(CONNECTOR_A)).rejects.toThrow('500');
  });

  it('uses the shared human 403 copy, naming no policy or role', async () => {
    stubFetch({ ok: false, status: 403 });
    await expect(getConnectorSyncHistory(CONNECTOR_A))
      .rejects.toThrow("You don't have permission to perform this action.");
  });
});

// ── Discovery ───────────────────────────────────────────────────────────────

describe('discovery read', () => {
  const snapshot = {
    connector_id: CONNECTOR_A, organization_id: 'org',
    status: 'success', error: null, discovered_at: '2026-09-01T10:00:00Z',
    entities: [{
      name: 'sale.order', group: 'sales', field_count: 3,
      available: true, accessible: true, recommended_for_sync: true,
      warnings: [], access_error: null,
    }],
  };

  it('returns the snapshot on success', async () => {
    stubFetch({ json: () => Promise.resolve({ data: snapshot }) });
    await expect(getConnectorDiscovery(CONNECTOR_A)).resolves.toEqual(snapshot);
  });

  it('returns null on 404 — no snapshot has ever been persisted', async () => {
    // Never a synthetic "never_run" status: absent is representable exactly once, as null.
    stubFetch({ ok: false, status: 404 });
    await expect(getConnectorDiscovery(CONNECTOR_A)).resolves.toBeNull();
  });

  it('throws on a non-404 failure rather than silently reporting "no snapshot"', async () => {
    stubFetch({ ok: false, status: 500 });
    await expect(getConnectorDiscovery(CONNECTOR_A)).rejects.toThrow('500');
  });
});

// ── Module boundary ─────────────────────────────────────────────────────────

describe('the generic read module stays source-agnostic', () => {
  it('contains no Odoo route and exports no Odoo-specific helper', async () => {
    const api = await import('@/services/connectorReadApi');

    expect(Object.keys(api)).not.toContain('getOdooDiscoveryDetail');
    expect(Object.keys(api)).not.toContain('getSyncHistoryOdoo');
    expect(Object.keys(api)).not.toContain('getOdooDiscovery');

    const source = Object.values(api)
      .filter(v => typeof v === 'function')
      .map(fn => (fn as unknown as () => void).toString())
      .join(' ');
    expect(source).not.toContain('odoo');
    expect(source).not.toContain('organization_id');
  });
});

// ── AF-4: per-connector capabilities ─────────────────────────────────────────

describe('getConnectorCapabilities', () => {
  const body = (data: unknown) => ({ json: () => Promise.resolve({ data }) });

  it('GETs /v1/connectors/{connectorId}/capabilities with no body and no organization', async () => {
    const spy = stubFetch(body({ connector_id: CONNECTOR_A, source_system: 'x', connector_type: 'erp', capabilities: ['sync'] }));
    const result = await getConnectorCapabilities(CONNECTOR_A);
    expect(urlOf(spy)).toMatch(new RegExp(`/v1/connectors/${CONNECTOR_A}/capabilities$`));
    const init = (spy.mock.calls[0][1] ?? {}) as RequestInit;
    expect(init.method ?? 'GET').toBe('GET');
    expect(init.body).toBeUndefined();
    expect(urlOf(spy)).not.toMatch(/organization|org_id/i);
    expect(result.capabilities).toEqual(['sync']);
  });

  it('two connectors never borrow each other’s id', async () => {
    const spy = stubFetch(body({ connector_id: CONNECTOR_A, source_system: 'x', connector_type: 'erp', capabilities: [] }));
    await getConnectorCapabilities(CONNECTOR_A);
    await getConnectorCapabilities(CONNECTOR_B);
    expect(urlOf(spy, 0)).toContain(CONNECTOR_A);
    expect(urlOf(spy, 1)).toContain(CONNECTOR_B);
    expect(urlOf(spy, 1)).not.toContain(CONNECTOR_A);
  });

  it.each([403, 404, 409, 500])('HTTP %i throws ApiError carrying the status — never an empty or default set', async status => {
    stubFetch({ ok: false, status });
    await expect(getConnectorCapabilities(CONNECTOR_A)).rejects.toMatchObject({ status });
  });

  it.each([
    ['null data', null],
    ['missing list', { connector_id: CONNECTOR_A }],
    ['non-array', { connector_id: CONNECTOR_A, capabilities: 'sync' }],
    ['non-string entry', { connector_id: CONNECTOR_A, capabilities: ['sync', 7] }],
  ])('an unusable payload (%s) throws rather than guessing', async (_label, data) => {
    stubFetch(body(data));
    await expect(getConnectorCapabilities(CONNECTOR_A)).rejects.toThrow();
  });
});
