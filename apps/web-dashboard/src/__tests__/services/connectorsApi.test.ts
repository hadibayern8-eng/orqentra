import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest';
import {
  fetchConnectors,
  getSyncHistoryOdoo,
  getOdooDiscovery,
  getOdooSyncPlan,
} from '@/services/connectorsApi';
import { setAccessToken, clearAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';

/**
 * Connector service contract after the authenticated-client migration.
 *
 * The previous suite asserted `organization_id` was present in every URL. That parameter was
 * the client-supplied tenant authority, and its absence is now the property worth protecting —
 * these tests fail if it comes back.
 */
describe('connectorsApi', () => {
  beforeEach(() => {
    resetRefreshCoordinatorForTests();
    clearAccessToken();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    clearAccessToken();
  });

  function stubFetch(response: Partial<Response> & { json?: () => Promise<unknown> } = {}) {
    const spy = vi.fn().mockResolvedValue({
      ok: true,
      status: 200,
      json: () => Promise.resolve({ data: null }),
      ...response,
    });
    vi.stubGlobal('fetch', spy);
    return spy;
  }

  const lastCall = (spy: ReturnType<typeof vi.fn>) =>
    spy.mock.calls[spy.mock.calls.length - 1] as [string, RequestInit | undefined];

  // ── Tenant-authority invariant ─────────────────────────────────────────────

  it('sends no organization_id on ANY connector endpoint', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: [] }) });

    await fetchConnectors();
    await getSyncHistoryOdoo();
    await getOdooDiscovery();
    await getOdooSyncPlan();

    // 4, not 8: all FOUR execution helpers moved to connectorExecutionApi in the D5-B2
    // correction, because they addressed operations by source system and so could not name which
    // connector instance to run. Their tenant-authority invariant is asserted in that suite.
    const urls = spy.mock.calls.map((c) => c[0] as string);
    expect(urls).toHaveLength(4);
    for (const url of urls) {
      expect(url).not.toContain('organization_id');
    }
  });

  it('attaches the bearer token from the in-memory store', async () => {
    setAccessToken('connector-token');
    const spy = stubFetch({ json: () => Promise.resolve({ data: [] }) });

    await fetchConnectors();

    const [, init] = lastCall(spy);
    expect((init?.headers as Record<string, string>).Authorization).toBe('Bearer connector-token');
  });

  it('omits the Authorization header entirely when no token is held', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: [] }) });

    await fetchConnectors();

    const [, init] = lastCall(spy);
    expect((init?.headers as Record<string, string>).Authorization).toBeUndefined();
  });

  // ── Endpoint behaviour ─────────────────────────────────────────────────────

  it('fetchConnectors returns the data array', async () => {
    const mockData = [{ connector_id: 'c1', source_system: 'odoo' }];
    stubFetch({ json: () => Promise.resolve({ data: mockData }) });
    await expect(fetchConnectors()).resolves.toEqual(mockData);
  });

  it('fetchConnectors returns an empty array when data is absent', async () => {
    stubFetch({ json: () => Promise.resolve({}) });
    await expect(fetchConnectors()).resolves.toEqual([]);
  });

  it('fetchConnectors throws on a non-ok status', async () => {
    stubFetch({ ok: false, status: 500 });
    await expect(fetchConnectors()).rejects.toThrow('500');
  });

  it.each([
    ['getOdooDiscovery', getOdooDiscovery],
    ['getOdooSyncPlan', getOdooSyncPlan],
  ])('%s returns null on 404 rather than throwing', async (_name, fn) => {
    stubFetch({ ok: false, status: 404 });
    await expect((fn as () => Promise<unknown>)()).resolves.toBeNull();
  });

  it('exposes NO helper that calls a retired legacy configuration route', async () => {
    // SUPERSEDES the configureOdooConnector POST test. Configuration moved to the generic,
    // connector-id-addressed API; both legacy routes answer 410. A helper surviving here would be
    // a live path to a tombstone, so its ABSENCE is the assertion.
    const api = await import('@/services/connectorsApi');

    expect(Object.keys(api)).not.toContain('configureOdooConnector');
    expect(Object.keys(api)).not.toContain('getOdooConfig');

    // And no SOURCE-WIDE EXECUTION helper either. These three moved to connectorExecutionApi
    // because `/v1/connectors/odoo/test-connection` cannot say WHICH Odoo connector to run.
    expect(Object.keys(api)).not.toContain('testOdooConnection');
    expect(Object.keys(api)).not.toContain('syncNowOdoo');
    expect(Object.keys(api)).not.toContain('runOdooDiscovery');
    expect(Object.keys(api)).not.toContain('backfillOdoo');

    const source = Object.values(api)
      .filter(v => typeof v === 'function')
      .map(fn => fn.toString())
      .join(' ');
    expect(source).not.toContain('/v1/connectors/odoo/configure');
    expect(source).not.toContain("/v1/connectors/odoo/config'");

    // No sole-instance EXECUTION route may survive in this module.
    expect(source).not.toContain('/v1/connectors/odoo/test-connection');
    expect(source).not.toContain('/v1/connectors/odoo/sync-now');
    expect(source).not.toContain('/v1/connectors/odoo/discovery/run');
    expect(source).not.toContain('/v1/connectors/odoo/backfill');
  });

  it('never places credentials in a connector URL', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: [] }) });

    await fetchConnectors();
    await getSyncHistoryOdoo();

    for (const [url] of spy.mock.calls as Array<[string, unknown]>) {
      expect(url).not.toContain('credential_ref');
      expect(url).not.toContain('vault');
      expect(url).not.toContain('password');
    }
  });

  /**
   * SUPERSEDED. The two backfill error-surfacing tests moved with the helper to
   * connectorExecutionApi.test.ts, which asserts the same behaviour — server message preferred,
   * status code as fallback — against the connector-id addressed route.
   */
});
