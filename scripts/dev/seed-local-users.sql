-- =============================================================================
-- DEV-ONLY local user seed — NOT for production.
--
-- Seeds representative users for both dev organizations so the Users & Roles
-- admin page renders populated data in local development. password_hash is a
-- placeholder text — no real authentication is wired yet (Step 6F).
--
-- Design notes:
--   • ON CONFLICT (email) DO NOTHING — idempotent, safe to re-apply.
--   • Users reference the dev orgs from V018 (org A) and seed-second-org.sql (org B).
--   • password_hash NOT NULL per schema — storing a fixed placeholder so the
--     column constraint is satisfied without hardcoding a real secret.
--   • mfa_secret is NULL (no MFA configured in dev).
--   • org B user is optional but useful for verifying tenant isolation on the page.
--
-- Apply locally (Docker):
--   docker exec -i orqentra-postgres \
--     psql -U orqentra_dev -d orqentra < scripts/dev/seed-local-users.sql
--
-- Apply locally (host psql):
--   psql "postgresql://orqentra_dev:$POSTGRES_PASSWORD@localhost:5432/orqentra" \
--     -f scripts/dev/seed-local-users.sql
-- =============================================================================

-- Org A — admin user
INSERT INTO users (id, organization_id, email, password_hash, role, mfa_enabled)
SELECT
  '10000000-0000-0000-0000-000000000001'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'admin@integration-test.local',
  'DEV_PLACEHOLDER_NOT_A_REAL_HASH',
  'admin',
  false
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000001'::uuid
)
ON CONFLICT (email) DO NOTHING;

-- Org A — analyst user
INSERT INTO users (id, organization_id, email, password_hash, role, mfa_enabled)
SELECT
  '10000000-0000-0000-0000-000000000002'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'analyst@integration-test.local',
  'DEV_PLACEHOLDER_NOT_A_REAL_HASH',
  'analyst',
  false
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000001'::uuid
)
ON CONFLICT (email) DO NOTHING;

-- Org A — manager user with MFA enabled
INSERT INTO users (id, organization_id, email, password_hash, role, mfa_enabled)
SELECT
  '10000000-0000-0000-0000-000000000003'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'manager@integration-test.local',
  'DEV_PLACEHOLDER_NOT_A_REAL_HASH',
  'manager',
  true
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000001'::uuid
)
ON CONFLICT (email) DO NOTHING;

-- Org B — admin user (only inserted if org B exists from seed-second-org.sql)
INSERT INTO users (id, organization_id, email, password_hash, role, mfa_enabled)
SELECT
  '20000000-0000-0000-0000-000000000001'::uuid,
  '00000000-0000-0000-0000-000000000002'::uuid,
  'admin@isolation-test.local',
  'DEV_PLACEHOLDER_NOT_A_REAL_HASH',
  'admin',
  false
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000002'::uuid
)
ON CONFLICT (email) DO NOTHING;
