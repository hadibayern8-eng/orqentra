import { describe, it, expect, vi, afterEach } from 'vitest';
import {
  testConnectorConnection, runConnectorDiscovery, syncConnectorNow, backfillConnector,
} from '@/services/connectorExecutionApi';

/**
 * THE CONNECTOR-INSTANCE INVARIANT.
 *
 * This suite exists for one reason: to fail if execution ever goes back to addressing operations
 * by SOURCE SYSTEM. `/v1/connectors/odoo/test-connection` is only unambiguous while a tenant has
 * exactly one Odoo connector — and the day a second one is registered, that route silently picks
 * a row. An operation that spends a credential and contacts an external system must never be
 * aimed by inference.
 *
 *   organization_id  TENANT    — from the JWT, never in the URL
 *   connector_id     INSTANCE  — in the PATH, the only identity the client chooses
 *   source_system    ADAPTER   — from the persisted row, never sent
 */
vi.mock('@/auth/accessTokenStore', () => ({
  getAccessToken: () => 'token', setAccessToken: vi.fn(), clearAccessToken: vi.fn(),
}));

const CONNECTOR_A = 'aaaaaaaa-0000-4000-8000-00000000000a';
const CONNECTOR_B = 'bbbbbbbb-0000-4000-8000-00000000000b';

function stubFetch() {
  const spy = vi.fn().mockResolvedValue({
    ok: true, status: 200, headers: new Headers(),
    json: () => Promise.resolve({ data: {} }),
  });
  vi.stubGlobal('fetch', spy);
  return spy;
}

const urlsFrom = (spy: ReturnType<typeof vi.fn>) =>
  spy.mock.calls.map(c => c[0] as string);

afterEach(() => { vi.unstubAllGlobals(); vi.restoreAllMocks(); });

describe('routes are the backend’s, verbatim', () => {
  it.each([
    ['test-connection', (id: string) => testConnectorConnection(id)],
    ['discovery',       (id: string) => runConnectorDiscovery(id)],
    ['sync',            (id: string) => syncConnectorNow(id)],
    ['backfill',        (id: string) => backfillConnector(id, { mode: 'rebuild_missing' })],
  ])('%s is POSTed to /v1/connectors/{connectorId}/%s', async (segment, call) => {
    const spy = stubFetch();

    await call(CONNECTOR_A);

    const [url, init] = spy.mock.calls[0] as [string, RequestInit];
    expect(url).toContain(`/v1/connectors/${CONNECTOR_A}/${segment}`);
    expect(init.method).toBe('POST');
  });

  /**
   * The generic controller does NOT reuse the Odoo route names: it is `discovery`, not
   * `discovery/run`, and `sync`, not `sync-now`. Guessing produces a 404 that reads like a
   * missing connector, so the exact spelling is pinned here.
   */
  it('does not use the retired Odoo route spellings', async () => {
    const spy = stubFetch();

    await runConnectorDiscovery(CONNECTOR_A);
    await syncConnectorNow(CONNECTOR_A);

    for (const url of urlsFrom(spy)) {
      expect(url).not.toContain('/discovery/run');
      expect(url).not.toContain('/sync-now');
    }
  });
});

/**
 * THE LOAD-BEARING TEST FOR THIS MIGRATION.
 *
 * Two Odoo connectors in one tenant. Every operation is triggered for B, and must reach B — never
 * A, and never a source-wide route that could resolve to either. A source-wide helper passes every
 * other test in this file; only this one catches it.
 */
describe('two instances of the same source system', () => {
  it.each([
    ['test connection', (id: string) => testConnectorConnection(id)],
    ['discovery',       (id: string) => runConnectorDiscovery(id)],
    ['sync',            (id: string) => syncConnectorNow(id)],
    ['backfill',        (id: string) => backfillConnector(id, { mode: 'rebuild_missing' })],
  ])('%s for connector B addresses B and never A', async (_label, call) => {
    const spy = stubFetch();

    await call(CONNECTOR_B);

    const urls = urlsFrom(spy);
    expect(urls).toHaveLength(1);
    expect(urls[0]).toContain(CONNECTOR_B);
    expect(urls[0]).not.toContain(CONNECTOR_A);

    // The route may not be source-addressed at all: no `/v1/connectors/odoo/...` execution path.
    expect(urls[0]).not.toMatch(
      /\/v1\/connectors\/[a-z_]+\/(test-connection|discovery|sync|backfill)/);
  });

  it.each([
    ['test connection', (id: string) => testConnectorConnection(id)],
    ['backfill',        (id: string) => backfillConnector(id, { mode: 'rebuild_missing' })],
  ])('%s: running A then B targets each in turn, with no shared source-wide path',
  async (_label, call) => {
    const spy = stubFetch();

    await call(CONNECTOR_A);
    await call(CONNECTOR_B);

    const urls = urlsFrom(spy);
    expect(urls[0]).toContain(CONNECTOR_A);
    expect(urls[0]).not.toContain(CONNECTOR_B);
    expect(urls[1]).toContain(CONNECTOR_B);
    expect(urls[1]).not.toContain(CONNECTOR_A);
    // Two DISTINCT URLs. A source-wide helper would make these identical.
    expect(urls[0]).not.toBe(urls[1]);
  });
});

describe('what execution must never send', () => {
  it('sends no organization_id and no credentials in the URL', async () => {
    const spy = stubFetch();

    await testConnectorConnection(CONNECTOR_A);
    await runConnectorDiscovery(CONNECTOR_A);
    await syncConnectorNow(CONNECTOR_A);
    await backfillConnector(CONNECTOR_A, { mode: 'rebuild_missing' });

    for (const url of urlsFrom(spy)) {
      expect(url).not.toContain('organization_id');
      expect(url).not.toContain('credential_ref');
      expect(url).not.toContain('vault');
      expect(url).not.toContain('password');
      expect(url).not.toContain('api_key');
    }
  });

  /**
   * Test connection validates what the instance ALREADY has stored. Accepting credentials here
   * would let one connector be tested with another's secret.
   */
  it('sends no body carrying credentials', async () => {
    const spy = stubFetch();

    await testConnectorConnection(CONNECTOR_A);

    const [, init] = spy.mock.calls[0] as [string, RequestInit];
    const body = typeof init.body === 'string' ? init.body : '';
    for (const forbidden of ['api_key', 'password', 'credential']) {
      expect(body).not.toContain(forbidden);
    }
  });

  it('exposes no adopt, activate or configuration helper', async () => {
    const api = await import('@/services/connectorExecutionApi');
    const names = Object.keys(api).join(' ').toLowerCase();

    expect(names).not.toContain('adopt');
    expect(names).not.toContain('activate');
    expect(names).not.toContain('configur');

    const source = Object.values(api)
      .filter(v => typeof v === 'function')
      .map(fn => (fn as unknown as () => void).toString())
      .join(' ');
    expect(source).not.toContain('/configuration');
    expect(source).not.toContain('adopt-legacy');
    expect(source).not.toContain('activate-legacy');
  });
});

/**
 * MOVED FROM connectorsApi.test.ts with the helper. Backfill surfaces the server's own message
 * because it names which units failed; a bare status code would lose that.
 */
describe('backfill error reporting', () => {
  it('prefers the server message', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: false, status: 400, headers: new Headers(),
      json: () => Promise.resolve({
        errors: [{ message: 'Model account.move is not syncable' }],
      }),
    }));

    await expect(
      backfillConnector(CONNECTOR_A, { mode: 'rebuild_missing', dry_run: true }),
    ).rejects.toThrow('Model account.move is not syncable');
  });

  it('falls back to the status when no message is returned', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
      ok: false, status: 500, headers: new Headers(),
      json: () => Promise.reject(new Error('not json')),
    }));

    await expect(
      backfillConnector(CONNECTOR_A, { mode: 'rebuild_missing', dry_run: true }),
    ).rejects.toThrow('500');
  });

  it('sends the generic mode vocabulary, not the retired Odoo one', async () => {
    const spy = stubFetch();

    await backfillConnector(CONNECTOR_A, { mode: 'rebuild_missing', dry_run: true });

    const [, init] = spy.mock.calls[0] as [string, RequestInit];
    const body = JSON.parse(init.body as string);
    // The backend throws on an unknown mode rather than defaulting, so the old spelling would be
    // a 400 — not a silent fallback to the safe-sounding mode.
    expect(body.mode).toBe('rebuild_missing');
    expect(body.mode).not.toBe('rebuild_missing_events');
  });
});
