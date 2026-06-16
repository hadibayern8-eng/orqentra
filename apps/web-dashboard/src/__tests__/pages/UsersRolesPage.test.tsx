import { describe, it, expect, vi, beforeEach } from 'vitest';
import type { ReactNode } from 'react';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { UsersRolesPage } from '@/pages/UsersRolesPage';
import { useUsers } from '@/hooks/useUsers';
import type { User } from '@/services/usersApi';

vi.mock('@/context/OrganizationContext', () => ({
  useOrganization: () => ({
    organization: {
      id:       '00000000-0000-0000-0000-000000000001',
      name:     'Integration Test Org',
      slug:     'org-integration-test-001',
      timezone: 'UTC',
      region:   'eu-west',
    },
    loading:  false,
    error:    null,
    refresh:  vi.fn(),
  }),
  OrganizationProvider: ({ children }: { children: ReactNode }) => children,
}));

vi.mock('@/hooks/useUsers', () => ({ useUsers: vi.fn() }));

const minimalTheme = createLightTheme({
  10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff',
  60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff',
  110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff',
});

function renderPage() {
  return render(
    <FluentProvider theme={minimalTheme}>
      <MemoryRouter>
        <UsersRolesPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

const mockUsers: User[] = [
  {
    id:          'u1',
    email:       'admin@test.local',
    role:        'admin',
    mfa_enabled: false,
    created_at:  '2026-01-01T00:00:00Z',
  },
  {
    id:          'u2',
    email:       'analyst@test.local',
    role:        'analyst',
    mfa_enabled: true,
    created_at:  '2026-01-02T00:00:00Z',
  },
];

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(useUsers).mockReturnValue({ users: mockUsers, loading: false, error: null });
});

// ── 1. Page loads users for OrganizationContext org ───────────────────────────
// The hook exposes users derived from OrganizationContext; the page renders them.
// (useUsers.test.ts verifies the hook calls fetchUsers with the correct org ID.)

describe('Loaded state', () => {
  it('renders user rows from hook data', () => {
    renderPage();
    expect(screen.getByTestId('users-table')).toBeInTheDocument();
    expect(screen.getByText('admin@test.local')).toBeInTheDocument();
    expect(screen.getByText('analyst@test.local')).toBeInTheDocument();
  });

  it('shows role badges', () => {
    renderPage();
    expect(screen.getByTestId('role-badge-u1')).toHaveTextContent('admin');
    expect(screen.getByTestId('role-badge-u2')).toHaveTextContent('analyst');
  });

  it('shows MFA on/off indicators', () => {
    renderPage();
    expect(screen.getByTestId('mfa-off-u1')).toBeInTheDocument();
    expect(screen.getByTestId('mfa-on-u2')).toBeInTheDocument();
  });

  it('shows Active status badge for active users', () => {
    renderPage();
    expect(screen.getByTestId('status-badge-u1')).toHaveTextContent('Active');
  });
});

// ── 2. Loading state ──────────────────────────────────────────────────────────

describe('Loading state', () => {
  it('renders spinner while loading, no table', () => {
    vi.mocked(useUsers).mockReturnValue({ users: [], loading: true, error: null });
    renderPage();
    expect(screen.getByTestId('users-loading')).toBeInTheDocument();
    expect(screen.queryByTestId('users-table')).not.toBeInTheDocument();
  });
});

// ── 3. Empty state ────────────────────────────────────────────────────────────

describe('Empty state', () => {
  it('renders empty message when no users returned', () => {
    vi.mocked(useUsers).mockReturnValue({ users: [], loading: false, error: null });
    renderPage();
    expect(screen.getByTestId('users-empty')).toBeInTheDocument();
    expect(screen.queryByTestId('users-table')).not.toBeInTheDocument();
  });
});

// ── 4. Error state ────────────────────────────────────────────────────────────

describe('Error state', () => {
  it('renders error bar, no table', () => {
    vi.mocked(useUsers).mockReturnValue({ users: [], loading: false, error: 'Failed to fetch users: 500' });
    renderPage();
    expect(screen.getByTestId('users-error')).toBeInTheDocument();
    expect(screen.getByTestId('users-error')).toHaveTextContent('Failed to fetch users: 500');
    expect(screen.queryByTestId('users-table')).not.toBeInTheDocument();
  });
});

// ── 5. Actions absent (read-only Step 6B) ────────────────────────────────────

describe('Read-only guard (Step 6B)', () => {
  it('invite button is present but disabled (coming soon)', () => {
    renderPage();
    const btn = screen.getByTestId('invite-user-btn');
    expect(btn).toBeInTheDocument();
    expect(btn).toBeDisabled();
  });

  it('no role-edit button is rendered', () => {
    renderPage();
    expect(screen.queryByRole('button', { name: /edit role/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /change role/i })).not.toBeInTheDocument();
  });

  it('no deactivate button is rendered', () => {
    renderPage();
    expect(screen.queryByRole('button', { name: /deactivate/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /remove user/i })).not.toBeInTheDocument();
  });
});
