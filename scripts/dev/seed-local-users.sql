-- =============================================================================
-- DEV-ONLY local user seed — NOT for production.
--
-- Seeds representative users for both dev organizations so the Users & Roles
-- admin page renders populated data in local development. password_hash is a
-- placeholder text — no real authentication is wired yet (Step 6F).
--
-- After V028/V029, each user INSERT is followed by a matching
-- organization_memberships INSERT so that both the legacy users.organization_id
-- path and the new membership path stay in sync during the transition period.
--
-- Design notes:
--   • ON CONFLICT (email) DO NOTHING — idempotent, safe to re-apply.
--   • ON CONFLICT (user_id, organization_id) DO NOTHING — same for memberships.
--   • set_config calls are required because organization_memberships has RLS
--     (V028 enables and forces RLS); each INSERT must run under the correct
--     organization context.
--   • Users reference the dev orgs from V018 (org A) and seed-second-org.sql (org B).
--   • password_hash NOT NULL per schema — storing a fixed placeholder so the
--     column constraint is satisfied without hardcoding a real secret.
--   • mfa_secret is NULL (no MFA configured in dev).
--
-- Apply locally (Docker):
--   docker exec -i orqentra-postgres \
--     psql -U orqentra_dev -d orqentra < scripts/dev/seed-local-users.sql
--
-- Apply locally (host psql). Use 5433: host port 5432 belongs to the native
-- Windows PostgreSQL service, which does not hold the orqentra database.
--   psql "postgresql://orqentra_dev:$POSTGRES_PASSWORD@localhost:5433/orqentra" \
--     -f scripts/dev/seed-local-users.sql
-- =============================================================================

BEGIN;

-- ── Org A users ───────────────────────────────────────────────────────────────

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

-- ── Org A memberships ─────────────────────────────────────────────────────────
SELECT set_config(
  'app.current_organization_id',
  '00000000-0000-0000-0000-000000000001',
  true
);

INSERT INTO organization_memberships (user_id, organization_id, role)
SELECT
  '10000000-0000-0000-0000-000000000001'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'admin'
WHERE EXISTS (
  SELECT 1 FROM users WHERE id = '10000000-0000-0000-0000-000000000001'::uuid
)
ON CONFLICT (user_id, organization_id) DO NOTHING;

INSERT INTO organization_memberships (user_id, organization_id, role)
SELECT
  '10000000-0000-0000-0000-000000000002'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'analyst'
WHERE EXISTS (
  SELECT 1 FROM users WHERE id = '10000000-0000-0000-0000-000000000002'::uuid
)
ON CONFLICT (user_id, organization_id) DO NOTHING;

INSERT INTO organization_memberships (user_id, organization_id, role)
SELECT
  '10000000-0000-0000-0000-000000000003'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'manager'
WHERE EXISTS (
  SELECT 1 FROM users WHERE id = '10000000-0000-0000-0000-000000000003'::uuid
)
ON CONFLICT (user_id, organization_id) DO NOTHING;

-- ── Org B user ────────────────────────────────────────────────────────────────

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

-- ── Org B memberships ─────────────────────────────────────────────────────────
SELECT set_config(
  'app.current_organization_id',
  '00000000-0000-0000-0000-000000000002',
  true
);

INSERT INTO organization_memberships (user_id, organization_id, role)
SELECT
  '20000000-0000-0000-0000-000000000001'::uuid,
  '00000000-0000-0000-0000-000000000002'::uuid,
  'admin'
WHERE EXISTS (
  SELECT 1 FROM users WHERE id = '20000000-0000-0000-0000-000000000001'::uuid
    AND EXISTS (SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000002'::uuid)
)
ON CONFLICT (user_id, organization_id) DO NOTHING;

COMMIT;
