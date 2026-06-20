-- V027: Enable Row-Level Security on the invitations table.
-- Uses the same app.current_organization_id pattern established in V016.
-- Fail-closed: if the session variable is not set, no rows are visible.

ALTER TABLE invitations ENABLE ROW LEVEL SECURITY;
ALTER TABLE invitations FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON invitations
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);
