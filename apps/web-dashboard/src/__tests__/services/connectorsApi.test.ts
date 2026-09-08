import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import {
  fetchConnectors,
  getOdooDiscoveryDetail,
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
const CONNECTOR_A = 'aaaaaaaa-0000-4000-8000-00000000000a';
const CONNECTOR_B = 'bbbbbbbb-0000-4000-8000-00000000000b';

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
    await getOdooDiscoveryDetail(CONNECTOR_A);
    await getOdooSyncPlan();

    // 3, not 8: the four execution helpers moved to connectorExecutionApi in the D5-B2 correction,
    // and the two source-wide READ helpers (getSyncHistoryOdoo, getOdooDiscovery) were removed in
    // C+1-D for the same class of reason — they could not name WHICH Odoo connector they meant.
    // Their replacements are asserted in connectorReadApi.test.ts.
    const urls = spy.mock.calls.map((c) => c[0] as string);
    expect(urls).toHaveLength(3);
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
    ['getOdooDiscoveryDetail', () => getOdooDiscoveryDetail(CONNECTOR_A)],
    ['getOdooSyncPlan', () => getOdooSyncPlan()],
  ])('%s returns null on 404 rather than throwing', async (_name, fn) => {
    stubFetch({ ok: false, status: 404 });
    await expect(fn()).resolves.toBeNull();
  });

  // ── Odoo discovery detail (C+1-D) ──────────────────────────────────────────

  describe('getOdooDiscoveryDetail', () => {
    const detail = {
      odoo_version: '17.0', api_mode: 'xmlrpc',
      timezone: 'UTC', date_format: '%Y-%m-%d',
    };

    it('is addressed by connector instance, with `odoo` selecting only the contract', async () => {
      const spy = stubFetch({ json: () => Promise.resolve({ data: detail }) });
      await getOdooDiscoveryDetail(CONNECTOR_A);

      const [url] = lastCall(spy);
      expect(url).toContain(`/v1/connectors/${CONNECTOR_A}/odoo/discovery-detail`);
      expect(url.endsWith('/odoo/discovery-detail')).toBe(true);
    });

    it('never borrows another connector’s id', async () => {
      const spy = stubFetch({ json: () => Promise.resolve({ data: detail }) });
      await getOdooDiscoveryDetail(CONNECTOR_A);
      await getOdooDiscoveryDetail(CONNECTOR_B);

      const urls = spy.mock.calls.map(c => c[0] as string);
      expect(urls[0]).toContain(CONNECTOR_A);
      expect(urls[0]).not.toContain(CONNECTOR_B);
      expect(urls[1]).toContain(CONNECTOR_B);
      expect(urls[1]).not.toContain(CONNECTOR_A);
    });

    it('returns exactly the four approved fields', async () => {
      stubFetch({ json: () => Promise.resolve({ data: detail }) });
      await expect(getOdooDiscoveryDetail(CONNECTOR_A)).resolves.toEqual(detail);
    });

    it('throws on a non-404 failure', async () => {
      stubFetch({ ok: false, status: 500 });
      await expect(getOdooDiscoveryDetail(CONNECTOR_A)).rejects.toThrow('500');
    });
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

  // ── C+1-D: ZERO PRODUCTION CALLERS OF THE SOURCE-WIDE READS ────────────────

  it('exposes NO source-wide READ helper, and no production module requests those routes', async () => {
    // The cutover's completion condition, asserted rather than assumed. Both helpers read routes
    // that resolve the connector by SOURCE SYSTEM, so with two Odoo connectors in one tenant they
    // returned the same data for both adapter rows. Their ABSENCE is the property.
    //
    // The BACKEND routes remain live and unchanged — C+1-D removes callers only. Retiring them is
    // C+1-E's separately approved decision.
    const api = await import('@/services/connectorsApi');

    expect(Object.keys(api)).not.toContain('getSyncHistoryOdoo');
    expect(Object.keys(api)).not.toContain('getOdooDiscovery');

    // Scoped to PRODUCTION frontend modules: this inspects compiled function bodies from the
    // service layer, so documentation, test descriptions and backend C# cannot make it fail.
    const [readApi, executionApi] = await Promise.all([
      import('@/services/connectorReadApi'),
      import('@/services/connectorExecutionApi'),
    ]);

    const productionSource = [api, readApi, executionApi]
      .flatMap(mod => Object.values(mod))
      .filter(v => typeof v === 'function')
      .map(fn => (fn as () => void).toString())
      .join(' ');

    expect(productionSource).not.toContain('/v1/connectors/odoo/sync-history');
    expect(productionSource).not.toContain("/v1/connectors/odoo/discovery'");
    expect(productionSource).not.toContain('/v1/connectors/odoo/discovery`');

    // getOdooSyncPlan is deliberately STILL HERE: production-dead, zero callers, but carried to
    // C+1-E so its route, its legacy DTOs and the three backend suites that pin it retire together.
    expect(Object.keys(api)).toContain('getOdooSyncPlan');
  });

  // ── C+1-E: the source-wide legacy READ boundary, frozen ────────────────────

  /**
   * WHY THIS SCANS THE SOURCE TREE RATHER THAN MODULE EXPORTS.
   *
   * The guard above introspects the three service modules at runtime, which cannot see a COMPONENT
   * that imports a legacy helper or hand-rolls a source-wide fetch — and a component is exactly
   * where such a regression would appear, because that is where all three legacy reads lived until
   * C+1-D. This walks every production file instead.
   *
   * C+1-E RETIRES NOTHING. The three backend routes remain live; this only freezes the caller
   * reality the cutover established, so the eventual — separately approved — retirement diff is
   * explicit rather than a silent disappearance.
   */
  describe('source-wide legacy reads have zero production callers', () => {
    /** Production frontend sources: everything under src/ except the test tree. */
    function productionSources(): Array<{ file: string; code: string }> {
      const here = path.dirname(fileURLToPath(import.meta.url)); // src/__tests__/services
      const root = path.resolve(here, '../..');                 // -> src/
      const out: Array<{ file: string; code: string }> = [];

      const walk = (dir: string) => {
        for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
          const full = path.join(dir, entry.name);
          if (entry.isDirectory()) {
            if (entry.name === '__tests__') continue;          // tests assert ABSENCE; not callers
            walk(full);
          } else if (/\.(ts|tsx)$/.test(entry.name)) {
            out.push({ file: path.relative(root, full), code: stripComments(fs.readFileSync(full, 'utf8')) });
          }
        }
      };
      walk(root);
      return out;
    }

    /** Comments explaining a retired route are documentation, not a call site. */
    function stripComments(code: string): string {
      return code
        .replace(/\/\*[\s\S]*?\*\//g, '')
        .replace(/(^|[^:])\/\/.*$/gm, '$1');
    }

    // Anti-vacuity: if the walk ever found nothing, every assertion below would pass while
    // proving nothing at all.
    it('finds the production source tree', () => {
      const sources = productionSources();
      expect(sources.length).toBeGreaterThan(20);
      expect(sources.map(s => s.file)).toContain(path.join('services', 'connectorsApi.ts'));
      expect(sources.every(s => !s.file.includes('__tests__'))).toBe(true);
    });

    it.each([
      ['/v1/connectors/odoo/sync-history'],
      ['/v1/connectors/odoo/discovery'],
    ])('no production file issues a request to %s', (route) => {
      const offenders = productionSources()
        .filter(s => s.code.includes(route))
        .map(s => s.file);

      expect(offenders).toEqual([]);
    });

    it('the sync-plan route string exists ONLY inside its retained compatibility helper', () => {
      // Deliberately different from the two above: this route is NOT caller-free by absence — the
      // dead helper still contains it. The property is that nothing ELSE does.
      const offenders = productionSources()
        .filter(s => s.code.includes('/v1/connectors/odoo/sync-plan'))
        .map(s => s.file);

      expect(offenders).toEqual([path.join('services', 'connectorsApi.ts')]);
    });

    it('getOdooSyncPlan is defined but called by nothing in production', () => {
      const mentions = productionSources()
        .filter(s => s.code.includes('getOdooSyncPlan'))
        .map(s => s.file);

      // Its own definition, and nowhere else. An import or a call site anywhere would add a file.
      expect(mentions).toEqual([path.join('services', 'connectorsApi.ts')]);

      // And within that file it must be a definition, never a self-call.
      const own = productionSources().find(s => s.file === path.join('services', 'connectorsApi.ts'))!;
      expect(own.code.match(/getOdooSyncPlan/g)).toHaveLength(1);
    });

    it('no production file imports the deleted source-wide read helpers', () => {
      const offenders = productionSources()
        .filter(s => /getSyncHistoryOdoo|getOdooDiscovery\b/.test(s.code))
        .map(s => s.file);

      expect(offenders).toEqual([]);
    });
  });

  it('never places credentials in a connector URL', async () => {
    const spy = stubFetch({ json: () => Promise.resolve({ data: [] }) });

    await fetchConnectors();
    await getOdooDiscoveryDetail(CONNECTOR_A);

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
