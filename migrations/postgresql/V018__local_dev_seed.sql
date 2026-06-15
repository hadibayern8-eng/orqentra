-- V018: Local development seed — NOT for production use.
-- Creates a fixed-UUID development organization and a sample Odoo ERP connector
-- so the Connectors page renders populated data in local dev without needing
-- a live Odoo instance or real credentials.
--
-- Design notes:
--   • ON CONFLICT DO NOTHING makes this idempotent and safe to re-apply.
--   • credential_ref is intentionally empty — this drives credentials_configured = false
--     in ConnectorResponse.From(), which is the correct state for an unconfigured connector.
--   • health_status = 'disabled' because no polling agent is wired up yet.
--   • The org UUID (00000000-0000-0000-0000-000000000001) and connector UUID
--     (a1b2c3d4-e5f6-7890-abcd-ef1234567890) are fixed and stable across dev resets.
--   • VITE_ORQENTRA_ORGANIZATION_ID in apps/web-dashboard/.env.development must be set
--     to the org UUID below, not to the slug.

-- ── Dev organization ─────────────────────────────────────────────────────────

INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
SELECT
  '00000000-0000-0000-0000-000000000001'::uuid,
  'Integration Test Org',
  'org-integration-test-001',
  'UTC',
  'eu-west',
  id
FROM tenant_plans
WHERE plan_code = 'enterprise'
ON CONFLICT (id) DO NOTHING;

-- ── Odoo ERP connector ────────────────────────────────────────────────────────

INSERT INTO connectors (
  id,
  organization_id,
  connector_type,
  source_system,
  credential_ref,
  auth_method,
  transport_mode,
  polling_interval_sec,
  event_type_definitions,
  ues_mapping,
  retry_policy,
  rate_limit_policy,
  version,
  enabled,
  backfill_supported,
  incremental_sync_supported,
  data_retention_policy,
  sync_log_retention_days,
  health_status,
  events_ingested_today,
  consecutive_failures
) VALUES (
  'a1b2c3d4-e5f6-7890-abcd-ef1234567890'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'erp',
  'odoo',
  '',           -- empty = credentials_configured: false (no Vault ref yet)
  'api_key',
  'polling',
  300,          -- poll every 5 minutes once credentials are configured
  '[]'::jsonb,
  '{}'::jsonb,
  '{}'::jsonb,
  '{}'::jsonb,
  '17.0',
  true,
  true,
  true,
  '30d',
  30,
  'disabled',   -- disabled until credentials are added
  0,
  0
)
ON CONFLICT (id) DO NOTHING;
