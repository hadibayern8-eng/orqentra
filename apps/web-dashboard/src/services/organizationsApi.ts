import { apiGet, apiSend } from '@/auth/apiClient';

export interface Organization {
  id:       string;
  name:     string;
  slug:     string;
  timezone: string;
  region:   string;
}

export interface UpdateOrganizationPatch {
  name?:     string;
  timezone?: string;
}

/**
 * The organization is resolved entirely from the authenticated token's `org` claim on the
 * server. No organization_id is sent: the client has no say in which tenant it reads, which is
 * the whole point of retiring the query-parameter fallback.
 */
export async function fetchCurrentOrganization(): Promise<Organization> {
  return apiGet<Organization>('/v1/organizations/me');
}

export async function updateOrganization(
  patch: UpdateOrganizationPatch,
): Promise<Organization> {
  return apiSend<Organization>('/v1/organizations/me', 'PATCH', patch);
}
