import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { AuthProvider } from '@/context/AuthContext';
import { Sidebar } from '@/layouts/Sidebar';
import { clearAccessToken } from '@/auth/accessTokenStore';
import { resetRefreshCoordinatorForTests } from '@/auth/apiClient';

/**
 * platform_role UX separation.
 *
 * Platform surfaces must be hidden from users who lack `platform_role`, and — the point that
 * matters — an ORGANIZATION role of `super_admin` must not satisfy it. The two are different
 * concepts and the frontend must not quietly conflate them.
 *
 * This is UX only. PlatformAdminPolicy on orqentra-api answers 403 regardless of what the
 * sidebar renders, so hiding the link is convenience, never the control.
 */
function makeToken(claims: Record<string, unknown>): string {
  const b64 = (o: unknown) =>
    btoa(JSON.stringify(o)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${b64({ alg: 'RS256', typ: 'JWT' })}.${b64(claims)}.sig`;
}

function renderSidebarAs(claims: Record<string, unknown>) {
  vi.stubGlobal(
    'fetch',
    vi.fn().mockResolvedValue({
      ok: true,
      status: 200,
      json: () => Promise.resolve({ accessToken: makeToken(claims), expiresIn: 900 }),
    }),
  );

  return render(
    <FluentProvider theme={webLightTheme}>
      <MemoryRouter>
        <AuthProvider>
          <Sidebar collapsed={false} />
        </AuthProvider>
      </MemoryRouter>
    </FluentProvider>,
  );
}

describe('platform_role navigation gating', () => {
  beforeEach(() => {
    resetRefreshCoordinatorForTests();
    clearAccessToken();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    clearAccessToken();
  });

  it('shows Platform Health to a holder of platform_role', async () => {
    renderSidebarAs({ sub: 'u1', org: 'org-1', role: 'admin', platform_role: 'super_admin' });

    await waitFor(() => expect(screen.queryByText('Platform Health')).toBeInTheDocument());
  });

  it('hides Platform Health from an ordinary organization admin', async () => {
    renderSidebarAs({ sub: 'u1', org: 'org-1', role: 'admin' });

    // Wait for a non-platform item so we know the sidebar actually rendered before asserting
    // absence — otherwise this would pass trivially against an empty tree.
    await waitFor(() => expect(screen.queryByText('Connectors')).toBeInTheDocument());
    expect(screen.queryByText('Platform Health')).not.toBeInTheDocument();
  });

  it('hides Platform Health from an ORGANIZATION-level super_admin', async () => {
    // The separation that matters: a tenant role literally named super_admin carries no
    // platform authority. Both IAM and the API assert this too.
    renderSidebarAs({ sub: 'u1', org: 'org-1', role: 'super_admin' });

    await waitFor(() => expect(screen.queryByText('Connectors')).toBeInTheDocument());
    expect(screen.queryByText('Platform Health')).not.toBeInTheDocument();
  });
});
