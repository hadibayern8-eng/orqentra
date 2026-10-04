import type { ConnectorTypeEventDefinition, ConnectorTypeRegistrationDefaults } from '@/types/connectorType';

/**
 * AF-2 — the body of `POST /v1/connectors`, exactly the subset of the backend `RegisterConnectorRequest` the Add
 * Connector workflow sends. Pinned field-for-field against the backend DTO by `ConnectorRegistrationFrontendContractTests`.
 *
 * DELIBERATELY ABSENT — the server owns them and the dashboard can never supply them:
 *   credential_ref    derived by the server from environment + organization + the connector id it mints
 *   organization_id   the authenticated token's tenant; not even a field of the request
 *   connector_id, enabled, health, timestamps — created by the server
 *
 * Every value below is copied from ONE selected `GET /v1/connector-types` entry, plus the user's choice among the values
 * that entry offers. None is a frontend constant.
 */
export interface RegisterConnectorRequest {
  connector_type: string;
  source_system: string;
  auth_method: string;
  transport_mode: string;
  /** Present only when the chosen transport is `polling` (the server requires it then); the catalog's default. */
  polling_interval_sec?: number;
  event_type_definitions: ConnectorTypeEventDefinition[];
  ues_mapping: ConnectorTypeRegistrationDefaults['ues_mapping'];
  retry_policy: ConnectorTypeRegistrationDefaults['retry_policy'];
  rate_limit_policy: ConnectorTypeRegistrationDefaults['rate_limit_policy'];
  version: string;
  backfill_supported: boolean;
  incremental_sync_supported: boolean;
}
