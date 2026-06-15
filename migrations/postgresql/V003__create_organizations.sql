-- V003: Organization registry — top of all FK chains.
-- deleted_at is used for GDPR soft-delete; hard-delete is never performed.
-- Every tenant-facing table references this table via organization_id.

CREATE TABLE organizations (
  id           UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  name         TEXT        NOT NULL,
  slug         TEXT        NOT NULL UNIQUE,
  timezone     TEXT        NOT NULL DEFAULT 'UTC',
  region       TEXT        NOT NULL CHECK (region IN ('me-south', 'eu-west', 'us-east', 'ap-southeast')),
  plan_id      UUID        NOT NULL REFERENCES tenant_plans(id),
  created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  deleted_at   TIMESTAMPTZ NULL
);

CREATE INDEX idx_organizations_plan_id  ON organizations (plan_id);
CREATE INDEX idx_organizations_slug     ON organizations (slug);
-- Partial index: exclude soft-deleted orgs from active-org lookups.
CREATE INDEX idx_organizations_active   ON organizations (id) WHERE deleted_at IS NULL;
