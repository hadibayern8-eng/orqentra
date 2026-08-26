import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { apiFetch, apiGet, resetRefreshCoordinatorForTests } from '@/auth/apiClient';
import { setAccessToken, clearAccessToken, getAccessToken } from '@/auth/accessTokenStore';

/**
 * Transport-level guarantees.
 *
 * The single-flight assertion is the security-critical one: since Batch B the backend treats
 * reuse of a consumed refresh token as a replay attack and revokes the whole session family.
 * If the browser fired one refresh per 401, it would revoke its own session.
 */
describe('apiClient', () => {
  beforeEach(() => {
    resetRefreshCoordinatorForTests();
    clearAccessToken();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    clearAccessToken();
  });

  const ok = (body: unknown = { data: null }) => ({
    ok: true,
    status: 200,
    json: () => Promise.resolve(body),
  });
  const status = (code: number) => ({ ok: false, status: code, json: () => Promise.resolve({}) });

  it('attaches the bearer token from memory', async () => {
    setAccessToken('tok-1');
    const spy = vi.fn().mockResolvedValue(ok());
    vi.stubGlobal('fetch', spy);

    await apiFetch('/v1/connectors');

    const [, init] = spy.mock.calls[0] as [string, RequestInit];
    expect((init.headers as Record<string, string>).Authorization).toBe('Bearer tok-1');
  });

  it('does not send an Authorization header when unauthenticated', async () => {
    const spy = vi.fn().mockResolvedValue(ok());
    vi.stubGlobal('fetch', spy);

    await apiFetch('/v1/connectors');

    const [, init] = spy.mock.calls[0] as [string, RequestInit];
    expect((init.headers as Record<string, string>).Authorization).toBeUndefined();
  });

  // ── 401 → refresh → retry ──────────────────────────────────────────────────

  it('refreshes once on 401 and retries the original request with the new token', async () => {
    setAccessToken('stale');
    const calls: string[] = [];

    const spy = vi.fn().mockImplementation((url: string) => {
      calls.push(url);
      if (url.includes('/v1/auth/refresh')) {
        return Promise.resolve(ok({ accessToken: 'fresh', expiresIn: 900 }));
      }
      // First resource attempt 401s; the retry (after refresh) succeeds.
      return Promise.resolve(calls.filter((c) => c.includes('/v1/connectors')).length === 1 ? status(401) : ok());
    });
    vi.stubGlobal('fetch', spy);

    const res = await apiFetch('/v1/connectors');

    expect(res.status).toBe(200);
    expect(calls.filter((c) => c.includes('/v1/auth/refresh'))).toHaveLength(1);
    expect(getAccessToken()).toBe('fresh');
  });

  it('retries only once — a second 401 propagates instead of looping', async () => {
    setAccessToken('stale');
    let refreshCount = 0;

    const spy = vi.fn().mockImplementation((url: string) => {
      if (url.includes('/v1/auth/refresh')) {
        refreshCount += 1;
        return Promise.resolve(ok({ accessToken: 'fresh', expiresIn: 900 }));
      }
      return Promise.resolve(status(401)); // always 401
    });
    vi.stubGlobal('fetch', spy);

    const res = await apiFetch('/v1/connectors');

    expect(res.status).toBe(401);
    expect(refreshCount).toBe(1);
  });

  // ── HARD GATE: single-flight ───────────────────────────────────────────────

  it('coalesces concurrent 401s into exactly ONE refresh request', async () => {
    setAccessToken('stale');
    let refreshCount = 0;
    const resourceAttempts: Record<string, number> = {};

    const spy = vi.fn().mockImplementation((url: string) => {
      if (url.includes('/v1/auth/refresh')) {
        refreshCount += 1;
        // Deliberately async so all three resource calls are in flight simultaneously.
        return new Promise((resolve) =>
          setTimeout(() => resolve(ok({ accessToken: 'fresh', expiresIn: 900 })), 10),
        );
      }
      resourceAttempts[url] = (resourceAttempts[url] ?? 0) + 1;
      return Promise.resolve(resourceAttempts[url] === 1 ? status(401) : ok());
    });
    vi.stubGlobal('fetch', spy);

    const results = await Promise.all([
      apiFetch('/v1/connectors'),
      apiFetch('/v1/users'),
      apiFetch('/v1/memberships'),
    ]);

    // The property that protects the session family from the browser racing itself.
    expect(refreshCount).toBe(1);
    expect(results.every((r) => r.status === 200)).toBe(true);
  });

  it('clears the token when refresh fails and does not loop', async () => {
    setAccessToken('stale');
    let refreshCount = 0;

    const spy = vi.fn().mockImplementation((url: string) => {
      if (url.includes('/v1/auth/refresh')) {
        refreshCount += 1;
        return Promise.resolve(status(401));
      }
      return Promise.resolve(status(401));
    });
    vi.stubGlobal('fetch', spy);

    const res = await apiFetch('/v1/connectors');

    expect(res.status).toBe(401);
    expect(refreshCount).toBe(1);
    expect(getAccessToken()).toBeNull();
  });

  it('allows a later refresh after an earlier one failed (no stuck promise)', async () => {
    setAccessToken('stale');
    let refreshCount = 0;
    let failFirst = true;

    const spy = vi.fn().mockImplementation((url: string) => {
      if (url.includes('/v1/auth/refresh')) {
        refreshCount += 1;
        if (failFirst) {
          failFirst = false;
          return Promise.resolve(status(401));
        }
        return Promise.resolve(ok({ accessToken: 'fresh', expiresIn: 900 }));
      }
      return Promise.resolve(status(401));
    });
    vi.stubGlobal('fetch', spy);

    await apiFetch('/v1/connectors');
    setAccessToken('stale-again');
    await apiFetch('/v1/connectors');

    // Two independent attempts, not one cached rejection replayed forever.
    expect(refreshCount).toBe(2);
  });

  // ── 403 is authorization, not authentication ───────────────────────────────

  it('does NOT refresh on 403', async () => {
    setAccessToken('valid');
    let refreshCount = 0;

    const spy = vi.fn().mockImplementation((url: string) => {
      if (url.includes('/v1/auth/refresh')) {
        refreshCount += 1;
        return Promise.resolve(ok({ accessToken: 'fresh', expiresIn: 900 }));
      }
      return Promise.resolve(status(403));
    });
    vi.stubGlobal('fetch', spy);

    const res = await apiFetch('/v1/platform/health');

    expect(res.status).toBe(403);
    // A new token would carry identical claims, so refreshing would burn a rotation for nothing.
    expect(refreshCount).toBe(0);
    expect(getAccessToken()).toBe('valid');
  });

  // ── Graceful 403 (Phase D3D-C) ───────────────────────────────────────────
  //
  // Role-aware rendering means a user should rarely reach a 403, but "rarely" is not "never": a
  // stale tab, a bookmarked view, a role changed mid-session, a direct API call or a future UI
  // defect all produce one. None of those should surface a bare status code.
  //
  // Frontend hiding is UX; this is the fallback that has to hold when hiding was not enough.

  it('gives a 403 human-readable copy instead of a bare status', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(status(403)));

    await expect(apiGet('/v1/connectors/odoo/sync-now')).rejects.toThrow(
      "You don't have permission to perform this action.",
    );
  });

  it('does not leak a policy name, role or internal rule in the 403 message', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(status(403)));

    const error = await apiGet('/v1/connectors/odoo/configure').catch((e: Error) => e);

    expect(error).toBeInstanceOf(Error);
    const message = (error as Error).message;
    expect(message).not.toMatch(/ConnectorRead|ConnectorOperate|ConnectorManage|OrganizationAdmin/);
    expect(message).not.toMatch(/admin|manager|analyst|employee|executive/i);
    expect(message).not.toContain('403');
  });

  it('still carries the status on the error, so callers can branch on it', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(status(403)));

    const error = await apiGet('/v1/connectors').catch((e: unknown) => e);
    expect((error as { status: number }).status).toBe(403);
  });

  it('leaves other failure statuses reported as before', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(status(500)));

    await expect(apiGet('/v1/connectors')).rejects.toThrow('Request failed: 500');
  });

  it('apiGet unwraps the standard data envelope', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(ok({ data: { id: 'org-1' } })));
    await expect(apiGet<{ id: string }>('/v1/organizations/me')).resolves.toEqual({ id: 'org-1' });
  });
});
