import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest';
import {
  fetchConnectors,
  getOdooConfig,
  configureOdooConnector,
  testOdooConnection,
  syncNowOdoo,
  getSyncHistoryOdoo,
  runOdooDiscovery,
  getOdooDiscovery,
  getOdooSyncPlan,
  backfillOdoo,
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
    await getOdooConfig();
    await testOdooConnection();
    await syncNowOdoo();
    await getSyncHistoryOdoo();
    await runOdooDiscovery();
    await getOdooDiscovery();
    await getOdooSyncPlan();
    await configureOdooConnector({} as never);
    await backfillOdoo({ mode: 'rebuild_missing_events', dry_run: true } as never);

    const urls = spy.mock.calls.map((c) => c[0] as string);
    expect(urls).toHaveLength(10);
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
    ['getOdooConfig', getOdooConfig],
    ['getOdooDiscovery', getOdooDiscovery],
    ['getOdooSyncPlan', getOdooSyncPlan],
  ])('%s returns null on 404 rather than throwing', async (_name, fn) => {
    stubFetch({ ok: false, status: 404 });
    await expect((fn as () => Promise<unknown>)()).resolves.toBeNull();
  });

  it('configureOdooConnector POSTs a JSON body', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: { id: 'c1' } }) });

    await configureOdooConnector({ url: 'https://example.odoo.com' } as never);

    const [url, init] = lastCall(spy);
    expect(url).toContain('/v1/connectors/odoo/configure');
    expect(init?.method).toBe('POST');
    expect((init?.headers as Record<string, string>)['Content-Type']).toBe('application/json');
  });

  it('never places credentials in a connector URL', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: [] }) });

    await fetchConnectors();
    await getOdooConfig();

    for (const [url] of spy.mock.calls as Array<[string, unknown]>) {
      expect(url).not.toContain('credential_ref');
      expect(url).not.toContain('vault');
      expect(url).not.toContain('password');
    }
  });

  /**
   * Backfill surfaces the server's own message because it names which models failed. The test
   * pins that behaviour so a refactor cannot silently reduce it to a bare status code.
   */
  it('backfillOdoo surfaces the server error message when present', async () => {
    stubFetch({
      ok: false,
      status: 400,
      json: () => Promise.resolve({ errors: [{ message: 'Model account.move is not syncable' }] }),
    });

    await expect(
      backfillOdoo({ mode: 'rebuild_missing_events', dry_run: true } as never),
    ).rejects.toThrow('Model account.move is not syncable');
  });

  it('backfillOdoo falls back to the status when no message is returned', async () => {
    stubFetch({ ok: false, status: 500, json: () => Promise.reject(new Error('not json')) });

    await expect(
      backfillOdoo({ mode: 'rebuild_missing_events', dry_run: true } as never),
    ).rejects.toThrow('500');
  });
});
