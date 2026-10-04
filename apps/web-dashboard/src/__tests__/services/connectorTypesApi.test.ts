import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest';
import { fetchConnectorTypes } from '@/services/connectorTypesApi';
import { clearAccessToken, setAccessToken } from '@/auth/accessTokenStore';
import { ApiError, resetRefreshCoordinatorForTests } from '@/auth/apiClient';

/**
 * AF-1 — the connector registration catalog client: one authenticated GET of `/v1/connector-types`, the standard
 * envelope unwrapped, failures surfaced as `ApiError` with the status preserved. No organization parameter, no body,
 * no other method.
 */
describe('connectorTypesApi', () => {
  beforeEach(() => { resetRefreshCoordinatorForTests(); clearAccessToken(); });
  afterEach(() => { vi.unstubAllGlobals(); clearAccessToken(); });

  function stubFetch(response: { ok: boolean; status: number; body?: unknown }) {
    const spy = vi.fn().mockResolvedValue({
      ok: response.ok, status: response.status, json: () => Promise.resolve(response.body ?? { data: null }),
    });
    vi.stubGlobal('fetch', spy);
    return spy;
  }

  it('GETs /v1/connector-types with the bearer token and returns the envelope data unchanged', async () => {
    setAccessToken('test-access-token');
    const data = [{ source_system: 'a_system', display_name: 'A' }, { source_system: 'b_system', display_name: 'B' }];
    const spy = stubFetch({ ok: true, status: 200, body: { data } });

    const types = await fetchConnectorTypes();

    expect(spy).toHaveBeenCalledTimes(1);
    const [url, init] = spy.mock.calls[0] as [string, RequestInit];
    expect(url.endsWith('/v1/connector-types')).toBe(true);
    expect(url).not.toMatch(/organization/);
    expect(init.method ?? 'GET').toBe('GET');
    expect(init.body).toBeUndefined();
    expect((init.headers as Record<string, string>).Authorization).toBe('Bearer test-access-token');
    expect(types).toEqual(data);
  });

  it('surfaces a 403 as ApiError(403)', async () => {
    stubFetch({ ok: false, status: 403 });
    await expect(fetchConnectorTypes()).rejects.toMatchObject({ status: 403 });
    await expect(fetchConnectorTypes()).rejects.toBeInstanceOf(ApiError);
  });
});
