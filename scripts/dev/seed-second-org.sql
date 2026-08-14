-- =============================================================================
-- DEV-ONLY second organization seed — tenant-isolation testing.
--
-- This is NOT a Flyway migration. It deliberately lives outside
-- migrations/postgresql/ so it never runs in production and never enters the
-- immutable Flyway chain. Apply it manually against a local dev database only.
--
-- It creates ONLY a second organization (no connector, no users, no events) so
-- you can verify end-to-end that org A's data never appears under org B.
--
-- Design notes:
--   • Idempotent: ON CONFLICT (id) DO NOTHING — safe to re-apply / re-run.
--   • References the existing 'enterprise' tenant plan seeded by V015.
--   • Fixed UUID (…0002) so local dev resets are repeatable and recognizable.
--   • Distinct region/timezone from org A (eu-west/UTC) makes any cross-tenant
--     leak immediately obvious.
--
-- Apply locally (Docker — recommended; uses the in-container port):
--   docker exec -i orqentra-postgres \
--     psql -U orqentra_dev -d orqentra < scripts/dev/seed-second-org.sql
--
-- Apply locally (psql from host — use your mapped POSTGRES_PORT, which is 5433;
-- host port 5432 belongs to the native Windows PostgreSQL service and does not
-- hold the orqentra database):
--   psql "postgresql://orqentra_dev:$POSTGRES_PASSWORD@localhost:5433/orqentra" \
--     -f scripts/dev/seed-second-org.sql
--
-- User/db/password/port come from infra/docker/.env (POSTGRES_USER defaults to
-- orqentra_dev, POSTGRES_DB to orqentra, POSTGRES_PASSWORD is required).
-- =============================================================================

INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
SELECT
  '00000000-0000-0000-0000-000000000002'::uuid,
  'Isolation Test Org',
  'org-isolation-test-002',
  'America/New_York',
  'us-east',
  id
FROM tenant_plans
WHERE plan_code = 'enterprise'
ON CONFLICT (id) DO NOTHING;
