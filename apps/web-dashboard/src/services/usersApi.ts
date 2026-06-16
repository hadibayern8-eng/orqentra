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

const DEFAULT_API_URL = import.meta.env.VITE_ORQENTRA_API_URL ?? 'http://localhost:5000';

export async function fetchUsers(
  orgId:   string,
  options: FetchUsersOptions = {},
  apiUrl = DEFAULT_API_URL,
): Promise<User[]> {
  const url = new URL(`${apiUrl}/v1/users`);
  url.searchParams.set('organization_id', orgId);
  if (options.includeDeactivated) url.searchParams.set('include_deactivated', 'true');

  const res = await fetch(url.toString());
  if (!res.ok) throw new Error(`Failed to fetch users: ${res.status}`);
  const json = await res.json() as { data: User[] };
  return json.data ?? [];
}
