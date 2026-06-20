-- V028: Organization membership join table.
-- Decouples user identity (platform-global) from org membership (org-scoped).
-- Each row represents one user's membership in one organization.
-- role is per-membership — a user may hold different roles in different orgs.
-- users.organization_id and users.role remain untouched until a future V030+.
-- deactivated_at mirrors users.deactivated_at semantics — soft remove only.

CREATE TABLE organization_memberships (
  id               UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  user_id          UUID        NOT NULL REFERENCES users(id),
  organization_id  UUID        NOT NULL REFERENCES organizations(id),
  role             TEXT        NOT NULL CHECK (role IN (
                                 'admin', 'executive', 'manager', 'analyst', 'employee'
                               )),
  joined_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  created_at       TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at       TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  deactivated_at   TIMESTAMPTZ NULL,
  UNIQUE (user_id, organization_id)
);

-- Tenant-scoped lookup: list active members of an org, filter deactivated.
CREATE INDEX idx_memberships_org_deactivated
  ON organization_memberships (organization_id, deactivated_at);

-- Identity-scoped lookup: find all orgs a user belongs to.
CREATE INDEX idx_memberships_user_deactivated
  ON organization_memberships (user_id, deactivated_at);

-- RBAC queries: find all members with a given role inside an org.
CREATE INDEX idx_memberships_org_role
  ON organization_memberships (organization_id, role);

-- Auto-stamp updated_at on every mutation.
CREATE TRIGGER set_updated_at
  BEFORE UPDATE ON organization_memberships
  FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();

-- RLS is enabled in V030, after the V029 backfill completes.
-- Enabling RLS here would block the cross-tenant backfill for non-superuser Flyway roles.
