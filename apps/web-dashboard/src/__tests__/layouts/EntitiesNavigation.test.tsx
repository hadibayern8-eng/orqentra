import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import type { ReactNode } from 'react';
import { render, renderHook, screen, waitFor, act } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { AuthProvider } from '@/context/AuthContext';
import { Sidebar } from '@/layouts/Sidebar';
import { useGlobalSearch } from '@/hooks/useGlobalSearch';
import { clearAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';

/**
 * S13-7 — Entities navigation follows EntityRead (admin, analyst). Other organization roles are not offered the
 * entity surface, in the sidebar or the global search shortcut. UX only: the API answers 403 regardless.
 */

const ORG = { id: 'org-1', name: 'Nav Org', slug: 'nav', timezone: 'UTC', region: 'test' };
vi.mock('@/context/OrganizationContext', () => ({
  useOrganization: () => ({ organization: ORG, loading: false, error: null, refresh: () => {} }),
  OrganizationProvider: ({ children }: { children: ReactNode }) => children,
}));

function token(claims: Record<string, unknown>): string {
  const b64 = (o: unknown) => btoa(JSON.stringify(o)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${b64({ alg: 'RS256', typ: 'JWT' })}.${b64(claims)}.sig`;
}

function signIn(role: string, platformRole?: string) {
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue({
    ok: true,
    status: 200,
    json: () => Promise.resolve({ accessToken: token({ sub: 'u1', org: 'org-1', role, ...(platformRole ? { platform_role: platformRole } : {}) }), expiresIn: 900 }),
  }));
}

const wrapper = ({ children }: { children: ReactNode }) => (
  <FluentProvider theme={webLightTheme}>
    <MemoryRouter>
      <AuthProvider>{children}</AuthProvider>
    </MemoryRouter>
  </FluentProvider>
);

beforeEach(() => {
  resetRefreshCoordinatorForTests();
  clearAccessToken();
});

afterEach(() => {
  vi.unstubAllGlobals();
  clearAccessToken();
});

describe('S13-7 Entities navigation', () => {
  it.each(['admin', 'analyst'])('%s sees Entities in the sidebar', async role => {
    signIn(role);
    render(<Sidebar collapsed={false} />, { wrapper });
    expect(await screen.findByRole('link', { name: 'Entities' })).toHaveAttribute('href', '/entities');
  });

  it.each(['manager', 'executive', 'employee'])('%s does not see Entities in the sidebar', async role => {
    signIn(role);
    render(<Sidebar collapsed={false} />, { wrapper });
    // Wait for the session to apply (Connectors is visible to every role), then assert the absence.
    await screen.findByRole('link', { name: 'Connectors' });
    expect(screen.queryByRole('link', { name: 'Entities' })).toBeNull();
  });

  it('a platform operator who is an organization employee does not see Entities (platform_role is not tenant authority)', async () => {
    signIn('employee', 'super_admin');
    render(<Sidebar collapsed={false} />, { wrapper });
    await screen.findByRole('link', { name: 'Platform Health' });
    expect(screen.queryByRole('link', { name: 'Entities' })).toBeNull();
  });

  it.each([
    ['analyst', true],
    ['admin', true],
    ['manager', false],
    ['employee', false],
  ])('global search offers the Entities shortcut to %s: %s', async (role, offered) => {
    signIn(role);
    const { result } = renderHook(() => useGlobalSearch(), { wrapper });
    // The bootstrap refresh must settle before the role is known.
    await waitFor(() => expect(vi.mocked(fetch)).toHaveBeenCalled());
    await act(async () => { await new Promise(r => setTimeout(r, 10)); });
    act(() => result.current.setQuery('ent'));
    expect(result.current.navResults.some(r => r.path === '/entities')).toBe(offered);
  });
});
