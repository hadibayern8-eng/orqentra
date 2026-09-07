import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { StrictMode } from 'react';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { AuthProvider, useAuth } from '@/context/AuthContext';
import { getAccessToken, clearAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';

/**
 * AuthProvider behaviour: bootstrap, sign-in, sign-out, and the storage invariants.
 *
 * A minimal probe component is used rather than the full app shell so these assertions are
 * about authentication state, not about any particular page rendering.
 */
function Probe() {
  const { status, user, signIn, signOut, signOutWarning } = useAuth();
  return (
    <div>
      <span data-testid="status">{status}</span>
      <span data-testid="org">{user?.organizationId ?? '-'}</span>
      <span data-testid="role">{user?.role ?? '-'}</span>
      <span data-testid="platform">{user?.platformRole ?? 'none'}</span>
      <span data-testid="warning">{signOutWarning ?? '-'}</span>
      {/* Catches like the real LoginPage does; without it a rejected sign-in surfaces as an
          unhandled rejection that vitest reports separately from the assertions. */}
      <button
        onClick={() => {
          signIn({ companyName: 'Contoso Global', email: 'e@x.test', password: 'p' }).catch(() => {});
        }}
      >
        sign in
      </button>
      <button onClick={() => void signOut()}>sign out</button>
    </div>
  );
}

/** Builds an unsigned JWT. Only the payload matters — the UI never verifies it. */
function makeToken(claims: Record<string, unknown>): string {
  const b64 = (o: unknown) =>
    btoa(JSON.stringify(o)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${b64({ alg: 'RS256', typ: 'JWT' })}.${b64(claims)}.sig`;
}

const TOKEN = makeToken({ sub: 'u1', org: 'org-1', role: 'admin' });
const PLATFORM_TOKEN = makeToken({ sub: 'u1', org: 'org-1', role: 'admin', platform_role: 'super_admin' });
const ORG_SUPERADMIN_TOKEN = makeToken({ sub: 'u1', org: 'org-1', role: 'super_admin' });

describe('AuthProvider', () => {
  beforeEach(() => {
    resetRefreshCoordinatorForTests();
    clearAccessToken();
    localStorage.clear();
    sessionStorage.clear();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    clearAccessToken();
  });

  const ok = (body: unknown) => ({ ok: true, status: 200, json: () => Promise.resolve(body) });
  const fail = (code: number) => ({ ok: false, status: code, json: () => Promise.resolve({}) });

  // ── Bootstrap ──────────────────────────────────────────────────────────────

  it('starts in bootstrapping and calls refresh before anything else', async () => {
    const spy = vi.fn().mockResolvedValue(ok({ accessToken: TOKEN, expiresIn: 900 }));
    vi.stubGlobal('fetch', spy);

    render(<AuthProvider><Probe /></AuthProvider>);

    // The gate that stops protected pages firing anonymous requests on reload.
    expect(screen.getByTestId('status').textContent).toBe('bootstrapping');

    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('authenticated'));
    expect(spy.mock.calls[0][0]).toContain('/v1/auth/refresh');
  });

  it('sends credentials so the HttpOnly cookie is included on bootstrap', async () => {
    const spy = vi.fn().mockResolvedValue(ok({ accessToken: TOKEN, expiresIn: 900 }));
    vi.stubGlobal('fetch', spy);

    render(<AuthProvider><Probe /></AuthProvider>);
    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('authenticated'));

    const [, init] = spy.mock.calls[0] as [string, RequestInit];
    expect(init.credentials).toBe('include');
  });

  /**
   * REGRESSION: bootstrap must go through the single-flight coordinator.
   *
   * React StrictMode mounts effects twice in development. When bootstrap called
   * authApi.refresh() directly, that produced two refreshes with the same cookie — the second
   * presenting an already-consumed token — which the backend correctly treats as a replay and
   * punishes by revoking the whole session family. Every page reload logged the user out.
   */
  it('issues only ONE refresh when the provider is mounted twice (StrictMode)', async () => {
    let refreshCount = 0;
    vi.stubGlobal(
      'fetch',
      vi.fn().mockImplementation((url: string) => {
        if (url.includes('/v1/auth/refresh')) {
          refreshCount += 1;
          // Async so both mounts have their request in flight simultaneously.
          return new Promise((resolve) =>
            setTimeout(() => resolve(ok({ accessToken: TOKEN, expiresIn: 900 })), 10),
          );
        }
        return Promise.resolve(ok({ data: null }));
      }),
    );

    render(
      <StrictMode>
        <AuthProvider><Probe /></AuthProvider>
      </StrictMode>,
    );

    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('authenticated'));

    // Two mounts, one network refresh: the cookie is spent exactly once.
    expect(refreshCount).toBe(1);
  });

  it('falls back to unauthenticated when there is no valid session', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(fail(401)));

    render(<AuthProvider><Probe /></AuthProvider>);

    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('unauthenticated'));
    expect(getAccessToken()).toBeNull();
  });

  it('populates organization and role from the token claims', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(ok({ accessToken: TOKEN, expiresIn: 900 })));

    render(<AuthProvider><Probe /></AuthProvider>);

    await waitFor(() => expect(screen.getByTestId('org').textContent).toBe('org-1'));
    expect(screen.getByTestId('role').textContent).toBe('admin');
  });

  // ── platform_role separation ───────────────────────────────────────────────

  it('exposes platform_role only when the claim is actually present', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(ok({ accessToken: PLATFORM_TOKEN, expiresIn: 900 })));

    render(<AuthProvider><Probe /></AuthProvider>);

    await waitFor(() => expect(screen.getByTestId('platform').textContent).toBe('super_admin'));
  });

  it('does NOT treat an organization role of super_admin as a platform role', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(ok({ accessToken: ORG_SUPERADMIN_TOKEN, expiresIn: 900 })));

    render(<AuthProvider><Probe /></AuthProvider>);

    await waitFor(() => expect(screen.getByTestId('role').textContent).toBe('super_admin'));
    // The separation the backend also enforces; UX must not quietly widen it.
    expect(screen.getByTestId('platform').textContent).toBe('none');
  });

  // ── Sign in ────────────────────────────────────────────────────────────────

  it('stores the access token in memory only after a successful sign-in', async () => {
    const spy = vi.fn()
      .mockResolvedValueOnce(fail(401))                                   // bootstrap
      .mockResolvedValueOnce(ok({ accessToken: TOKEN, expiresIn: 900 })); // login
    vi.stubGlobal('fetch', spy);

    render(<AuthProvider><Probe /></AuthProvider>);
    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('unauthenticated'));

    await userEvent.click(screen.getByText('sign in'));

    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('authenticated'));
    expect(getAccessToken()).toBe(TOKEN);

    // The invariant that makes an XSS unable to steal a durable credential.
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
  });

  it('surfaces a failed sign-in without establishing a session', async () => {
    const spy = vi.fn()
      .mockResolvedValueOnce(fail(401))  // bootstrap
      .mockResolvedValueOnce(fail(401)); // login rejected
    vi.stubGlobal('fetch', spy);

    render(<AuthProvider><Probe /></AuthProvider>);
    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('unauthenticated'));

    await userEvent.click(screen.getByText('sign in'));

    await waitFor(() => expect(getAccessToken()).toBeNull());
    expect(screen.getByTestId('status').textContent).toBe('unauthenticated');
  });

  it('never puts the password anywhere except the request body', async () => {
    const spy = vi.fn()
      .mockResolvedValueOnce(fail(401))
      .mockResolvedValueOnce(ok({ accessToken: TOKEN, expiresIn: 900 }));
    vi.stubGlobal('fetch', spy);

    render(<AuthProvider><Probe /></AuthProvider>);
    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('unauthenticated'));
    await userEvent.click(screen.getByText('sign in'));
    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('authenticated'));

    expect(JSON.stringify(localStorage)).not.toContain('p');
    expect(sessionStorage.length).toBe(0);
    const [url] = spy.mock.calls[1] as [string];
    expect(url).not.toContain('password'); // never in the URL
  });

  // ── Sign out ───────────────────────────────────────────────────────────────

  it('calls the real IAM logout endpoint and clears local state', async () => {
    const spy = vi.fn()
      .mockResolvedValueOnce(ok({ accessToken: TOKEN, expiresIn: 900 })) // bootstrap
      .mockResolvedValueOnce({ ok: true, status: 204 });                 // logout
    vi.stubGlobal('fetch', spy);

    render(<AuthProvider><Probe /></AuthProvider>);
    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('authenticated'));

    await userEvent.click(screen.getByText('sign out'));

    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('unauthenticated'));
    expect(getAccessToken()).toBeNull();

    const [logoutUrl, init] = spy.mock.calls[1] as [string, RequestInit];
    expect(logoutUrl).toContain('/v1/auth/logout');
    expect(init.credentials).toBe('include');
    expect(screen.getByTestId('warning').textContent).toBe('-');
  });

  it('warns rather than claiming success when server-side revocation fails', async () => {
    const spy = vi.fn()
      .mockResolvedValueOnce(ok({ accessToken: TOKEN, expiresIn: 900 })) // bootstrap
      .mockResolvedValueOnce(fail(500));                                 // logout fails
    vi.stubGlobal('fetch', spy);

    render(<AuthProvider><Probe /></AuthProvider>);
    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('authenticated'));

    await userEvent.click(screen.getByText('sign out'));

    // Local state still cleared, but the user is told the server did not confirm.
    await waitFor(() => expect(screen.getByTestId('status').textContent).toBe('unauthenticated'));
    expect(getAccessToken()).toBeNull();
    expect(screen.getByTestId('warning').textContent).toContain('could not');
  });
});
