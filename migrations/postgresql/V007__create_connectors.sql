-- V007: Data source connector registrations.
-- credential_ref stores a Vault path only — credentials are NEVER written to PostgreSQL.
-- event_type_definitions: declared event types and their default field mappings.
-- ues_mapping: source field → Universal Event Schema field mapping.

CREATE TABLE connectors (
  id                      UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id         UUID        NOT NULL REFERENCES organizations(id),
  connector_type          TEXT        NOT NULL CHECK (connector_type IN (
                                        'erp', 'collaboration', 'it_infrastructure', 'industrial'
                                      )),
  source_system           TEXT        NOT NULL,
  credential_ref          TEXT        NOT NULL,
  transport_mode          TEXT        NOT NULL CHECK (transport_mode IN (
                                        'polling', 'webhook', 'grpc_stream'
                                      )),
  event_type_definitions  JSONB       NOT NULL DEFAULT '{}',
  ues_mapping             JSONB       NOT NULL DEFAULT '{}',
  enabled                 BOOLEAN     NOT NULL DEFAULT TRUE,
  health_status           TEXT        NOT NULL DEFAULT 'healthy' CHECK (health_status IN (
                                        'healthy', 'degraded', 'failed', 'disabled'
                                      )),
  last_successful_sync_at TIMESTAMPTZ NULL,
  last_error              TEXT        NULL,
  created_at              TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at              TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_connectors_organization_id  ON connectors (organization_id);
CREATE INDEX idx_connectors_source_system    ON connectors (organization_id, source_system);
CREATE INDEX idx_connectors_health_status    ON connectors (organization_id, health_status);

CREATE TRIGGER set_updated_at
  BEFORE UPDATE ON connectors
  FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();
