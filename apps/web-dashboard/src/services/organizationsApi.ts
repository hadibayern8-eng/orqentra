export interface Organization {
  id:       string;
  name:     string;
  slug:     string;
  timezone: string;
  region:   string;
}

const DEFAULT_API_URL = import.meta.env.VITE_ORQENTRA_API_URL ?? 'http://localhost:5000';

export async function fetchCurrentOrganization(
  orgId: string,
  apiUrl = DEFAULT_API_URL,
): Promise<Organization> {
  const url = `${apiUrl}/v1/organizations/me?organization_id=${encodeURIComponent(orgId)}`;
  const res = await fetch(url);
  if (!res.ok) throw new Error(`Failed to fetch organization: ${res.status}`);
  const json = await res.json() as { data: Organization };
  return json.data;
}
