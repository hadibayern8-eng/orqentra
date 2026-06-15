/**
 * Odoo connector health check placeholder.
 *
 * Health state is maintained by orqentra-ingest (see connector framework docs).
 * This module exposes a test_connection helper that validates credentials
 * and Odoo reachability without producing events.
 *
 * TODO: wire up testConnection from client.ts and integrate with the
 * /v1/connectors/{connector_id}/test-connection endpoint in orqentra-ingest.
 */

export type HealthStatus = 'healthy' | 'degraded' | 'failed' | 'disabled';

export interface HealthResult {
  status: HealthStatus;
  checked_at: string;
  message: string;
}

/**
 * Validates that the connector can reach Odoo and authenticate successfully.
 * Does not produce events.
 *
 * @param vaultRef - Vault path to retrieve credentials from
 * @returns HealthResult describing reachability status
 *
 * TODO: call resolveCredentials + testConnection, map success/error to HealthResult.
 */
export async function checkHealth(_vaultRef: string): Promise<HealthResult> {
  throw new Error('checkHealth: not implemented');
}
