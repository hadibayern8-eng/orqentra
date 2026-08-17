import type { OrqentraEvent } from '@/types/event';
import { apiGet } from '@/auth/apiClient';

/**
 * Builds the events query path. organization_id is NOT a parameter: the tenant comes from the
 * authenticated token's org claim, server-side.
 */
export function buildEventsPath(limit: number, search?: string): string {
  const params = new URLSearchParams({ limit: String(limit) });
  if (search?.trim()) params.set('search', search.trim());
  return `/v1/events?${params.toString()}`;
}

export async function fetchEvents(limit = 10, search?: string): Promise<OrqentraEvent[]> {
  return (await apiGet<OrqentraEvent[]>(buildEventsPath(limit, search))) ?? [];
}