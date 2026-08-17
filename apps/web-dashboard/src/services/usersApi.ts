import { apiGet } from '@/auth/apiClient';

export interface User {
  id:              string;
  email:           string;
  role:            string;
  mfa_enabled:     boolean;
  created_at:      string;
  deactivated_at?: string | null;
}

export interface FetchUsersOptions {
  includeDeactivated?: boolean;
}

/** Tenant scope comes from the authenticated token, never from a client-supplied id. */
export async function fetchUsers(options: FetchUsersOptions = {}): Promise<User[]> {
  const params = new URLSearchParams();
  if (options.includeDeactivated) params.set('include_deactivated', 'true');
  const qs = params.toString();
  return (await apiGet<User[]>(`/v1/users${qs ? `?${qs}` : ''}`)) ?? [];
}