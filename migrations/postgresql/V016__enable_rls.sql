-- V016: Enable Row-Level Security on all tenant-owned tables.
--
-- Pattern: every policy reads app.current_organization_id from the session.
-- The application sets this at the start of every transaction:
--   SET LOCAL app.current_organization_id = '<org-uuid>';
--
-- NULLIF(..., '') converts an unset variable (empty string) to NULL before the UUID cast.
-- If the session variable is not set, NULL::UUID evaluates to NULL, which fails the
-- USING check and returns zero rows — fail-closed by design.
--
-- FORCE ROW LEVEL SECURITY applies the policy even when the connection role
-- owns the table, preventing accidental cross-tenant leaks during development.
--
-- Tables excluded from RLS:
--   tenant_plans  — shared reference data; no organization_id column
--   organizations — platform-level table; IAM and provision services query across all orgs

-- ─── org_quotas ───────────────────────────────────────────────────────────────
ALTER TABLE org_quotas ENABLE ROW LEVEL SECURITY;
ALTER TABLE org_quotas FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON org_quotas
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── users ────────────────────────────────────────────────────────────────────
ALTER TABLE users ENABLE ROW LEVEL SECURITY;
ALTER TABLE users FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON users
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── user_sessions ────────────────────────────────────────────────────────────
ALTER TABLE user_sessions ENABLE ROW LEVEL SECURITY;
ALTER TABLE user_sessions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON user_sessions
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── connectors ───────────────────────────────────────────────────────────────
ALTER TABLE connectors ENABLE ROW LEVEL SECURITY;
ALTER TABLE connectors FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON connectors
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── entity_canonical ─────────────────────────────────────────────────────────
ALTER TABLE entity_canonical ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_canonical FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON entity_canonical
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── entity_aliases ───────────────────────────────────────────────────────────
ALTER TABLE entity_aliases ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_aliases FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON entity_aliases
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── entity_merge_proposals ───────────────────────────────────────────────────
ALTER TABLE entity_merge_proposals ENABLE ROW LEVEL SECURITY;
ALTER TABLE entity_merge_proposals FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON entity_merge_proposals
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── alert_rules ──────────────────────────────────────────────────────────────
ALTER TABLE alert_rules ENABLE ROW LEVEL SECURITY;
ALTER TABLE alert_rules FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON alert_rules
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── forecast_models ──────────────────────────────────────────────────────────
ALTER TABLE forecast_models ENABLE ROW LEVEL SECURITY;
ALTER TABLE forecast_models FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON forecast_models
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── incident_reports ─────────────────────────────────────────────────────────
ALTER TABLE incident_reports ENABLE ROW LEVEL SECURITY;
ALTER TABLE incident_reports FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON incident_reports
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);

-- ─── audit_log ────────────────────────────────────────────────────────────────
-- organization_id has no FK (intentional — log survives org soft-delete),
-- but RLS still enforces read isolation per tenant.
ALTER TABLE audit_log ENABLE ROW LEVEL SECURITY;
ALTER TABLE audit_log FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON audit_log
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);
