import { describe, it, expect, vi } from 'vitest';
import { render, screen, fireEvent } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { TopCommandBar } from '@/layouts/TopCommandBar';
import * as OrganizationContextModule from '@/context/OrganizationContext';

vi.mock('@/context/OrganizationContext', async (importOriginal) => {
  const actual = await importOriginal<typeof OrganizationContextModule>();
  return { ...actual, useOrganization: vi.fn() };
});

vi.mock('@/hooks/useGlobalSearch', () => ({
  useGlobalSearch: vi.fn(() => ({
    query: '',
    setQuery: vi.fn(),
    isOpen: false,
    close: vi.fn(),
    navResults: [],
    eventResults: [],
    eventsLoading: false,
    eventsError: null,
  })),
}));

const minimalTheme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

function renderBar() {
  return render(
    <FluentProvider theme={minimalTheme}>
      <MemoryRouter>
        <TopCommandBar sidebarCollapsed={false} onToggleSidebar={vi.fn()} />
      </MemoryRouter>
    </FluentProvider>,
  );
}

describe('TopCommandBar — organization name', () => {
  it('displays organization name from context', () => {
    vi.mocked(OrganizationContextModule.useOrganization).mockReturnValue({
      organization: {
        id: '00000000-0000-0000-0000-000000000001',
        name: 'Integration Test Org',
        slug: 'org-integration-test-001',
        timezone: 'UTC',
        region: 'eu-west',
      },
      loading: false,
      error: null,
    });

    renderBar();
    expect(screen.getByTestId('org-name').textContent).toBe('Integration Test Org');
  });

  it('shows loading placeholder while organization is being fetched', () => {
    vi.mocked(OrganizationContextModule.useOrganization).mockReturnValue({
      organization: null,
      loading: true,
      error: null,
    });

    renderBar();
    expect(screen.getByTestId('org-name').textContent).toBe('…');
  });

  it('shows fallback label when organization fetch fails', () => {
    vi.mocked(OrganizationContextModule.useOrganization).mockReturnValue({
      organization: null,
      loading: false,
      error: 'Network error',
    });

    renderBar();
    expect(screen.getByTestId('org-name').textContent).toBe('Organization');
  });

  it('does NOT contain hardcoded "Acme Industries"', () => {
    vi.mocked(OrganizationContextModule.useOrganization).mockReturnValue({
      organization: {
        id: '00000000-0000-0000-0000-000000000001',
        name: 'My Real Org',
        slug: 'my-real-org',
        timezone: 'UTC',
        region: 'eu-west',
      },
      loading: false,
      error: null,
    });

    const { container } = renderBar();
    expect(container.textContent).not.toContain('Acme Industries');
  });

  // ── Organization dropdown (single-org display) ─────────────────────────────

  it('dropdown shows the current organization name as the current item', async () => {
    vi.mocked(OrganizationContextModule.useOrganization).mockReturnValue({
      organization: {
        id: '00000000-0000-0000-0000-000000000001',
        name: 'Integration Test Org',
        slug: 'org-integration-test-001',
        timezone: 'UTC',
        region: 'eu-west',
      },
      loading: false,
      error: null,
    });

    renderBar();
    fireEvent.click(screen.getByRole('button', { name: 'Select organization' }));

    const current = await screen.findByTestId('org-menu-current');
    expect(current.textContent).toBe('Integration Test Org');
  });

  it('dropdown no longer shows the "Organization selector placeholder" text', async () => {
    vi.mocked(OrganizationContextModule.useOrganization).mockReturnValue({
      organization: {
        id: '00000000-0000-0000-0000-000000000001',
        name: 'Integration Test Org',
        slug: 'org-integration-test-001',
        timezone: 'UTC',
        region: 'eu-west',
      },
      loading: false,
      error: null,
    });

    renderBar();
    fireEvent.click(screen.getByRole('button', { name: 'Select organization' }));

    await screen.findByTestId('org-menu-current');
    expect(document.body.textContent).not.toContain('Organization selector placeholder');
  });
});
