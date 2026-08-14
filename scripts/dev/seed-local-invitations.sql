-- =============================================================================
-- DEV-ONLY local invitation seed — NOT for production.
--
-- Seeds representative invitations for both dev organizations so the invitations
-- API endpoint returns populated data in local development.
--
-- Design notes:
--   • token_hash values are fake deterministic SHA-256-shaped strings — they are
--     NOT hashes of any real token. Raw tokens are never seeded here.
--   • ON CONFLICT (token_hash) DO NOTHING — idempotent, safe to re-apply.
--   • invited_by_user_id is NULL (no real users logged in during dev; seed-local-users.sql
--     adds users but seeding order matters — use NULL to avoid FK order dependency).
--   • Covers all four statuses so filtering can be verified manually.
--   • Org B invitations are only inserted if org B exists from seed-second-org.sql.
--   • Fixed UUIDs for all rows so re-applying does not create duplicate rows.
--   • set_config calls are required because V027 enables and forces RLS on invitations;
--     each INSERT must run under the correct organization context.
--
-- Apply locally (Docker):
--   docker exec -i orqentra-postgres \
--     psql -U orqentra_dev -d orqentra < scripts/dev/seed-local-invitations.sql
--
-- Apply locally (host psql). Use 5433: host port 5432 belongs to the native
-- Windows PostgreSQL service, which does not hold the orqentra database.
--   psql "postgresql://orqentra_dev:$POSTGRES_PASSWORD@localhost:5433/orqentra" \
--     -f scripts/dev/seed-local-invitations.sql
-- =============================================================================

BEGIN;

-- ── Org A context ─────────────────────────────────────────────────────────────
SELECT set_config(
  'app.current_organization_id',
  '00000000-0000-0000-0000-000000000001',
  true
);

-- ── Org A — pending invitation ────────────────────────────────────────────────
INSERT INTO invitations (id, organization_id, email, role, token_hash,
                         invited_by_user_id, status, expires_at, created_at)
SELECT
  '30000000-0000-0000-0000-000000000001'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'pending-invite@integration-test.local',
  'analyst',
  'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa0001',
  NULL,
  'pending',
  NOW() + INTERVAL '72 hours',
  NOW() - INTERVAL '1 hour'
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000001'::uuid
)
ON CONFLICT (token_hash) DO NOTHING;

-- ── Org A — accepted invitation ───────────────────────────────────────────────
INSERT INTO invitations (id, organization_id, email, role, token_hash,
                         invited_by_user_id, status, expires_at, accepted_at, created_at)
SELECT
  '30000000-0000-0000-0000-000000000002'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'accepted-invite@integration-test.local',
  'manager',
  'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa0002',
  NULL,
  'accepted',
  NOW() + INTERVAL '48 hours',
  NOW() - INTERVAL '30 minutes',
  NOW() - INTERVAL '6 hours'
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000001'::uuid
)
ON CONFLICT (token_hash) DO NOTHING;

-- ── Org A — expired invitation ────────────────────────────────────────────────
INSERT INTO invitations (id, organization_id, email, role, token_hash,
                         invited_by_user_id, status, expires_at, created_at)
SELECT
  '30000000-0000-0000-0000-000000000003'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'expired-invite@integration-test.local',
  'executive',
  'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa0003',
  NULL,
  'expired',
  NOW() - INTERVAL '24 hours',
  NOW() - INTERVAL '4 days'
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000001'::uuid
)
ON CONFLICT (token_hash) DO NOTHING;

-- ── Org A — revoked invitation ────────────────────────────────────────────────
INSERT INTO invitations (id, organization_id, email, role, token_hash,
                         invited_by_user_id, status, expires_at, revoked_at, created_at)
SELECT
  '30000000-0000-0000-0000-000000000004'::uuid,
  '00000000-0000-0000-0000-000000000001'::uuid,
  'revoked-invite@integration-test.local',
  'admin',
  'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa0004',
  NULL,
  'revoked',
  NOW() + INTERVAL '72 hours',
  NOW() - INTERVAL '2 hours',
  NOW() - INTERVAL '8 hours'
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000001'::uuid
)
ON CONFLICT (token_hash) DO NOTHING;

-- ── Org B context ─────────────────────────────────────────────────────────────
SELECT set_config(
  'app.current_organization_id',
  '00000000-0000-0000-0000-000000000002',
  true
);

-- ── Org B — pending invitation (only if org B exists from seed-second-org.sql) ─
INSERT INTO invitations (id, organization_id, email, role, token_hash,
                         invited_by_user_id, status, expires_at, created_at)
SELECT
  '30000000-0000-0000-0000-000000000005'::uuid,
  '00000000-0000-0000-0000-000000000002'::uuid,
  'pending-invite@isolation-test.local',
  'analyst',
  'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb0001',
  NULL,
  'pending',
  NOW() + INTERVAL '72 hours',
  NOW() - INTERVAL '30 minutes'
WHERE EXISTS (
  SELECT 1 FROM organizations WHERE id = '00000000-0000-0000-0000-000000000002'::uuid
)
ON CONFLICT (token_hash) DO NOTHING;

COMMIT;
