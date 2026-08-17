import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { OrganizationProvider, useOrganization } from '@/context/OrganizationContext';

const minimalTheme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

function OrgDisplay() {
  const { organization, loading, error } = useOrganization();
  if (loading)  return <div data-testid="loading">loading</div>;
  if (error)    return <div data-testid="error">{error}</div>;
  if (!organization) return <div data-testid="no-org">no org</div>;
  return <div data-testid="org-name">{organization.name}</div>;
}

function renderWithProvider() {
  return render(
    <FluentProvider theme={minimalTheme}>
      <OrganizationProvider>
        <OrgDisplay />
      </OrganizationProvider>
    </FluentProvider>,
  );
}

const mockOrg = {
  id:       '00000000-0000-0000-0000-000000000001',
  name:     'Integration Test Org',
  slug:     'org-integration-test-001',
  timezone: 'UTC',
  region:   'eu-west',
};

beforeEach(() => {
  vi.stubGlobal('fetch', vi.fn());
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('OrganizationProvider', () => {
  it('shows loading state while fetching', () => {
    vi.mocked(fetch).mockReturnValue(new Promise(() => {}));
    renderWithProvider();
    expect(screen.getByTestId('loading')).toBeInTheDocument();
  });

  it('provides organization data after successful fetch', async () => {
    vi.mocked(fetch).mockResolvedValue({
      ok: true,
      json: async () => ({ data: mockOrg }),
    } as Response);

    renderWithProvider();

    await waitFor(() =>
      expect(screen.getByTestId('org-name')).toBeInTheDocument(),
    );
    expect(screen.getByTestId('org-name').textContent).toBe('Integration Test Org');
  });

  it('shows error state when fetch fails', async () => {
    vi.mocked(fetch).mockResolvedValue({
      ok: false,
      status: 404,
      json: async () => ({}),
    } as Response);

    renderWithProvider();

    await waitFor(() =>
      expect(screen.getByTestId('error')).toBeInTheDocument(),
    );
    expect(screen.getByTestId('error').textContent).toContain('404');
  });

  it('makes one fetch call to organizations/me on mount', async () => {
    vi.mocked(fetch).mockResolvedValue({
      ok: true,
      json: async () => ({ data: mockOrg }),
    } as Response);

    renderWithProvider();

    await waitFor(() => expect(screen.getByTestId('org-name')).toBeInTheDocument());

    expect(vi.mocked(fetch)).toHaveBeenCalledTimes(1);
    const url = vi.mocked(fetch).mock.calls[0][0] as string;
    expect(url).toContain('/v1/organizations/me');
  });

  it('resolves the organization from the token, sending no organization_id', async () => {
    vi.mocked(fetch).mockResolvedValue({
      ok: true,
      json: async () => ({ data: mockOrg }),
    } as Response);

    renderWithProvider();

    await waitFor(() => expect(vi.mocked(fetch)).toHaveBeenCalled());

    const url = vi.mocked(fetch).mock.calls[0][0] as string;
    // The tenant is resolved server-side from the access token. A client-supplied\n    // organization_id here would be exactly the tenant-authority fallback that was removed.
    expect(url).toContain('/v1/organizations/me');
    expect(url).not.toContain('organization_id');
  });
});
