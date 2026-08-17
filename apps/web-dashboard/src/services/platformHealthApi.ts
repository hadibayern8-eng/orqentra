import { apiFetch } from '@/auth/apiClient';

export type HealthState = 'healthy' | 'degraded' | 'down';

export interface InfrastructureHealth {
  component: string;
  status: HealthState;
  latency_ms: number | null;
  reason: string | null;
}

/**
 * A pipeline stage.
 *
 * consumer_group / active_members / lag are NULLABLE and null means NOT APPLICABLE,
 * not zero. orqentra-ingest is an HTTP producer with no Kafka consumer group, so the
 * UI must render a dash for it rather than a fabricated "0 consumers, 0 lag".
 */
export interface PipelineStageHealth {
  stage: string;
  status: HealthState;
  service_reachable: boolean;
  consumer_group: string | null;
  active_members: number | null;
  lag: number | null;
  last_processed_at: string | null;
  freshness: string | null;
  reason: string | null;
}

export interface PlatformHealth {
  overall: HealthState;
  infrastructure: InfrastructureHealth[];
  pipeline: PipelineStageHealth[];
  checked_at: string;
}

export class PlatformAccessDeniedError extends Error {
  constructor() {
    super('Platform health requires the platform operator role.');
    this.name = 'PlatformAccessDeniedError';
  }
}

/**
 * The bearer token is attached by the shared authenticated client; this module no longer takes
 * one as a parameter. A 403 here means the token is valid but lacks platform_role, which the
 * client deliberately does NOT treat as a refresh trigger.
 */
export async function fetchPlatformHealth(): Promise<PlatformHealth> {
  const res = await apiFetch('/v1/platform/health');

  // The API is the security boundary; the UI simply reflects its decision.
  if (res.status === 401 || res.status === 403) throw new PlatformAccessDeniedError();
  if (!res.ok) throw new Error(`Failed to fetch platform health: ${res.status}`);

  return (await res.json()) as PlatformHealth;
}

/** Human-readable text for the fixed reason vocabulary returned by the API. */
export function describeReason(reason: string | null): string | null {
  if (!reason) return null;
  const map: Record<string, string> = {
    unreachable: 'Unreachable',
    timeout: 'Timed out',
    auth_failed: 'Authentication failed',
    sealed: 'Vault is sealed — operator unseal required',
    uninitialized: 'Vault is not initialized',
    query_failed: 'Query failed',
    not_configured: 'Not configured',
    no_active_consumer: 'No active consumer in the group',
    lag_above_warning: 'Consumer lag above warning threshold',
    lag_above_critical: 'Consumer lag above critical threshold',
    service_unhealthy: 'Service reported not ready',
  };
  return map[reason] ?? reason;
}
