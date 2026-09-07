import { describe, it, expect, vi, beforeEach } from 'vitest';
import type { ReactNode } from 'react';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { OrganizationSettingsPage } from '@/pages/OrganizationSettingsPage';
import * as organizationsApi from '@/services/organizationsApi';
import { ApiError } from '@/auth/apiClient';

const TEST_ORG = {
  id:       '00000000-0000-0000-0000-000000000001',
  name:     'Acme Corp',
  slug:     'acme-corp',
  timezone: 'UTC',
  region:   'eu-west',
};

const mockRefresh = vi.fn();

vi.mock('@/services/organizationsApi', () => ({
  fetchCurrentOrganization: vi.fn(),
  updateOrganization:       vi.fn(),
}));

vi.mock('@/context/OrganizationContext', () => ({
  useOrganization: vi.fn(),
  OrganizationProvider: ({ children }: { children: ReactNode }) => children,
}));

import { useOrganization } from '@/context/OrganizationContext';

const minimalTheme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

function renderPage() {
  return render(
    <FluentProvider theme={minimalTheme}>
      <MemoryRouter>
        <OrganizationSettingsPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

function mockOrgLoaded(overrides: Partial<typeof TEST_ORG> = {}) {
  vi.mocked(useOrganization).mockReturnValue({
    organization: { ...TEST_ORG, ...overrides },
    loading:      false,
    error:        null,
    refresh:      mockRefresh,
  });
}

beforeEach(() => {
  vi.clearAllMocks();
  mockOrgLoaded();
});

// ── Loading state ─────────────────────────────────────────────────────────────

describe('Loading state', () => {
  it('shows spinner while organization is loading', () => {
    vi.mocked(useOrganization).mockReturnValue({
      organization: null,
      loading:      true,
      error:        null,
      refresh:      mockRefresh,
    });
    renderPage();
    expect(screen.getByTestId('org-settings-loading')).toBeInTheDocument();
    expect(screen.queryByTestId('org-name-input')).not.toBeInTheDocument();
  });
});

// ── Error state ───────────────────────────────────────────────────────────────

describe('Error state', () => {
  it('shows error bar when context fails to load', () => {
    vi.mocked(useOrganization).mockReturnValue({
      organization: null,
      loading:      false,
      error:        'Failed to fetch organization: 500',
      refresh:      mockRefresh,
    });
    renderPage();
    expect(screen.getByTestId('org-settings-error')).toHaveTextContent('Failed to fetch organization: 500');
    expect(screen.queryByTestId('org-name-input')).not.toBeInTheDocument();
  });
});

// ── Pre-fill from context ─────────────────────────────────────────────────────

describe('Pre-fill from context', () => {
  it('pre-fills name input from organization.name', () => {
    renderPage();
    const input = screen.getByTestId('org-name-input') as HTMLInputElement;
    expect(input.value).toBe('Acme Corp');
  });

  it('pre-fills timezone input from organization.timezone', () => {
    renderPage();
    const input = screen.getByTestId('org-timezone-input') as HTMLInputElement;
    expect(input.value).toBe('UTC');
  });

  it('shows slug as read-only with org slug value', () => {
    renderPage();
    const input = screen.getByTestId('org-slug-input') as HTMLInputElement;
    expect(input.value).toBe('acme-corp');
    expect(input).toBeDisabled();
  });

  it('shows region as read-only with org region value', () => {
    renderPage();
    const input = screen.getByTestId('org-region-input') as HTMLInputElement;
    expect(input.value).toBe('eu-west');
    expect(input).toBeDisabled();
  });
});

// ── Dirty state tracking ──────────────────────────────────────────────────────

describe('Dirty state tracking', () => {
  it('save button is disabled when no changes made', () => {
    renderPage();
    expect(screen.getByTestId('save-changes-btn')).toBeDisabled();
  });

  it('cancel button is disabled when no changes made', () => {
    renderPage();
    expect(screen.getByTestId('cancel-btn')).toBeDisabled();
  });

  it('save button is enabled after editing name', () => {
    renderPage();
    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'New Name' } });
    expect(screen.getByTestId('save-changes-btn')).not.toBeDisabled();
  });
});

// ── Save ──────────────────────────────────────────────────────────────────────

describe('Save', () => {
  it('calls updateOrganization with correct payload', async () => {
    vi.mocked(organizationsApi.updateOrganization).mockResolvedValue({
      ...TEST_ORG,
      name: 'New Name',
    });
    renderPage();

    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'New Name' } });
    fireEvent.click(screen.getByTestId('save-changes-btn'));

    await waitFor(() =>
      expect(vi.mocked(organizationsApi.updateOrganization)).toHaveBeenCalledWith(
        { name: 'New Name', timezone: 'UTC' },
      ),
    );
  });

  it('shows success message after save', async () => {
    vi.mocked(organizationsApi.updateOrganization).mockResolvedValue({
      ...TEST_ORG,
      name: 'New Name',
    });
    renderPage();

    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'New Name' } });
    fireEvent.click(screen.getByTestId('save-changes-btn'));

    await waitFor(() =>
      expect(screen.getByTestId('save-success')).toBeInTheDocument(),
    );
  });

  it('calls refresh after successful save', async () => {
    vi.mocked(organizationsApi.updateOrganization).mockResolvedValue({
      ...TEST_ORG,
      name: 'New Name',
    });
    renderPage();

    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'New Name' } });
    fireEvent.click(screen.getByTestId('save-changes-btn'));

    await waitFor(() => expect(mockRefresh).toHaveBeenCalledOnce());
  });

  it('shows error message when save fails', async () => {
    vi.mocked(organizationsApi.updateOrganization).mockRejectedValue(
      new Error('Failed to save organization: 500'),
    );
    renderPage();

    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'New Name' } });
    fireEvent.click(screen.getByTestId('save-changes-btn'));

    await waitFor(() =>
      expect(screen.getByTestId('save-error')).toHaveTextContent('Failed to save organization: 500'),
    );
    expect(screen.queryByTestId('save-success')).not.toBeInTheDocument();
  });

  it('explains a 409 as a company-name collision', async () => {
    // Since login resolves a tenant BY company name, two active organizations sharing a
    // normalized name would lock both of them out - so the server refuses the rename with 409.
    // The generic "Request failed: 409" would leave the admin with nothing to act on.
    vi.mocked(organizationsApi.updateOrganization).mockRejectedValue(
      new ApiError('Request failed: 409', 409),
    );
    renderPage();

    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'Contoso Global' } });
    fireEvent.click(screen.getByTestId('save-changes-btn'));

    await waitFor(() =>
      expect(screen.getByTestId('save-error')).toHaveTextContent(
        /another organization already uses that company name/i,
      ),
    );
    expect(screen.queryByTestId('save-success')).not.toBeInTheDocument();
  });

  it('the collision message does not name the other organization', async () => {
    vi.mocked(organizationsApi.updateOrganization).mockRejectedValue(
      new ApiError('Request failed: 409', 409),
    );
    renderPage();

    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'Contoso Global' } });
    fireEvent.click(screen.getByTestId('save-changes-btn'));

    const banner = await screen.findByTestId('save-error');
    expect(banner.textContent).not.toMatch(
      /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i,
    );
  });
});

// ── Cancel ────────────────────────────────────────────────────────────────────

describe('Cancel', () => {
  it('resets name input to original value', () => {
    renderPage();

    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'Changed Name' } });
    expect((screen.getByTestId('org-name-input') as HTMLInputElement).value).toBe('Changed Name');

    fireEvent.click(screen.getByTestId('cancel-btn'));
    expect((screen.getByTestId('org-name-input') as HTMLInputElement).value).toBe('Acme Corp');
  });

  it('disables save and cancel after cancel', () => {
    renderPage();

    fireEvent.change(screen.getByTestId('org-name-input'), { target: { value: 'Changed Name' } });
    fireEvent.click(screen.getByTestId('cancel-btn'));

    expect(screen.getByTestId('save-changes-btn')).toBeDisabled();
    expect(screen.getByTestId('cancel-btn')).toBeDisabled();
  });
});
