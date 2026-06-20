-- V029: Safe backfill — organization_memberships from existing users.
--
-- Two operations in one migration:
--
-- 1. Add users.platform_role (TEXT NULL, constrained to 'super_admin' only).
--    Copies existing 'super_admin' users.role into platform_role so the
--    distinction between platform identity and org membership is explicit.
--    users.role is NOT dropped here — that is deferred to a future V030+
--    once all application code has migrated to organization_memberships.
--
-- 2. Backfill organization_memberships from users where role is an org role
--    (admin, executive, manager, analyst, employee). super_admin users are
--    intentionally excluded — they have no tenant membership.
--
-- Safety:
--   • ON CONFLICT (user_id, organization_id) DO NOTHING — idempotent.
--   • No DROP, no ALTER COLUMN NOT NULL, no destructive change.
--   • All existing API behavior (users.organization_id, users.role) unchanged.

-- ── 1. Platform role column ───────────────────────────────────────────────────
ALTER TABLE users
  ADD COLUMN IF NOT EXISTS platform_role TEXT NULL
    CHECK (platform_role IN ('super_admin'));

-- Copy existing super_admin role into the new platform column.
UPDATE users
SET platform_role = 'super_admin'
WHERE role = 'super_admin'
  AND platform_role IS NULL;

-- ── 2. Backfill memberships ───────────────────────────────────────────────────
-- Membership rows inherit the user's org, role, and timestamps.
-- super_admin is excluded — no tenant membership is created for it.
INSERT INTO organization_memberships
  (user_id, organization_id, role, joined_at, created_at, deactivated_at)
SELECT
  id,
  organization_id,
  role,
  created_at,
  created_at,
  deactivated_at
FROM users
WHERE role IN ('admin', 'executive', 'manager', 'analyst', 'employee')
ON CONFLICT (user_id, organization_id) DO NOTHING;
