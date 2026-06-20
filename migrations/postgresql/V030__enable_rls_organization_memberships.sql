-- V030: Enable Row-Level Security on organization_memberships.
-- Deferred from V028 so that the V029 cross-tenant backfill can run without
-- requiring a superuser Flyway role. RLS is now safe to enforce because all
-- existing rows carry the correct organization_id from the backfill.
-- DROP POLICY IF EXISTS is safe on both a fresh database (policy never existed)
-- and on a local dev database where V028 previously created the policy before
-- this migration order was corrected.

ALTER TABLE organization_memberships ENABLE ROW LEVEL SECURITY;
ALTER TABLE organization_memberships FORCE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS tenant_isolation ON organization_memberships;

CREATE POLICY tenant_isolation ON organization_memberships
  AS PERMISSIVE FOR ALL
  USING (
    organization_id =
      NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
  )
  WITH CHECK (
    organization_id =
      NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
  );
