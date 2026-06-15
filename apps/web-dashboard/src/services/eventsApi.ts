import type { OrqentraEvent } from '@/types/event';

const DEFAULT_API_URL = import.meta.env.VITE_ORQENTRA_API_URL ?? 'http://localhost:5000';
const DEFAULT_ORG_ID  = import.meta.env.VITE_ORQENTRA_ORGANIZATION_ID ?? 'org-integration-test-001';

export function buildEventsUrl(apiUrl: string, orgId: string, limit: number, search?: string): string {
  const url = new URL(`${apiUrl}/v1/events`);
  url.searchParams.set('organization_id', orgId);
  url.searchParams.set('limit', String(limit));
  if (search?.trim()) url.searchParams.set('search', search.trim());
  return url.toString();
}

export async function fetchEvents(
  orgId  = DEFAULT_ORG_ID,
  limit  = 10,
  apiUrl = DEFAULT_API_URL,
  search?: string,
): Promise<OrqentraEvent[]> {
  const url = buildEventsUrl(apiUrl, orgId, limit, search);
  const res = await fetch(url);
  if (!res.ok) throw new Error(`Failed to fetch events: ${res.status}`);
  const json = await res.json() as { data: OrqentraEvent[] };
  return json.data ?? [];
}
