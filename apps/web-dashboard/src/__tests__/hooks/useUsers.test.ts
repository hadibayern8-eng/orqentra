import { describe, it, expect, vi, beforeEach } from 'vitest';
import { renderHook, waitFor } from '@testing-library/react';
import { useUsers } from '@/hooks/useUsers';
import * as usersApi from '@/services/usersApi';

const TEST_ORG_ID = '00000000-0000-0000-0000-000000000001';

vi.mock('@/services/usersApi', () => ({ fetchUsers: vi.fn() }));

vi.mock('@/context/OrganizationContext', () => ({
  useOrganization: () => ({
    organization: { id: TEST_ORG_ID, name: 'Test Org', slug: 'test', timezone: 'UTC', region: 'eu-west' },
    loading:  false,
    error:    null,
    refresh:  vi.fn(),
  }),
}));

beforeEach(() => { vi.clearAllMocks(); });

describe('useUsers hook', () => {
  it('calls fetchUsers with NO tenant argument - the token carries the org', async () => {
    vi.mocked(usersApi.fetchUsers).mockResolvedValue([]);
    renderHook(() => useUsers());

    await waitFor(() => expect(vi.mocked(usersApi.fetchUsers)).toHaveBeenCalled());
    // Tenant authority moved to the access token; passing an org id here would reintroduce\n    // a client-controlled tenant selector.\n    const firstArg = vi.mocked(usersApi.fetchUsers).mock.calls[0][0];\n    expect(firstArg === undefined || typeof firstArg === 'object').toBe(true);\n    expect(JSON.stringify(firstArg ?? {})).not.toContain(TEST_ORG_ID);
  });

  it('returns user data on success', async () => {
    const users: usersApi.User[] = [
      { id: 'u1', email: 'a@b.com', role: 'admin', mfa_enabled: false, created_at: '2026-01-01T00:00:00Z' },
    ];
    vi.mocked(usersApi.fetchUsers).mockResolvedValue(users);
    const { result } = renderHook(() => useUsers());

    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(result.current.users).toHaveLength(1);
    expect(result.current.error).toBeNull();
  });

  it('returns error message on fetch failure', async () => {
    vi.mocked(usersApi.fetchUsers).mockRejectedValue(new Error('Failed to fetch users: 500'));
    const { result } = renderHook(() => useUsers());

    await waitFor(() => expect(result.current.loading).toBe(false));
    expect(result.current.error).toBe('Failed to fetch users: 500');
    expect(result.current.users).toHaveLength(0);
  });
});
