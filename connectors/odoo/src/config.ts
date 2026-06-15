/**
 * Loads and validates all runtime configuration for the Odoo connector
 * from environment variables. Throws on startup if any required variable is absent.
 *
 * CONNECTOR_API_KEY is the runtime bearer token for orqentra-ingest — inject it
 * from your secrets manager at deploy time (not a Vault path).
 * ODOO_VAULT_REF is a Vault reference; Odoo credentials are resolved at poll time.
 */

export interface OdooConnectorConfig {
  ingestUrl: string;
  organizationId: string;
  connectorId: string;
  apiKey: string;
  vaultRef: string;
  pollingIntervalMs: number;
}

export function loadConfig(): OdooConnectorConfig {
  const ingestUrl = process.env['ORQENTRA_INGEST_URL'];
  const organizationId = process.env['CONNECTOR_ORG_ID'];
  const connectorId = process.env['CONNECTOR_ID'];
  const apiKey = process.env['CONNECTOR_API_KEY'];
  const vaultRef = process.env['ODOO_VAULT_REF'];
  const intervalRaw = process.env['ODOO_POLLING_INTERVAL_MS'];

  if (!ingestUrl) throw new Error('ORQENTRA_INGEST_URL is required');
  if (!organizationId) throw new Error('CONNECTOR_ORG_ID is required');
  if (!connectorId) throw new Error('CONNECTOR_ID is required');
  if (!apiKey) throw new Error('CONNECTOR_API_KEY is required');
  if (!vaultRef) throw new Error('ODOO_VAULT_REF is required');

  const pollingIntervalMs = intervalRaw ? parseInt(intervalRaw, 10) : 300_000;
  if (isNaN(pollingIntervalMs) || pollingIntervalMs < 1000) {
    throw new Error('ODOO_POLLING_INTERVAL_MS must be a number >= 1000');
  }

  return { ingestUrl, organizationId, connectorId, apiKey, vaultRef, pollingIntervalMs };
}
