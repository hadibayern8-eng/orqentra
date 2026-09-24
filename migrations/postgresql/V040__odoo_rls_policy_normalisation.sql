-- V040 — Odoo RLS policy normalisation (Item 11, O5)
--
-- Three Odoo tenant tables were created with a policy shape that differs from every other tenant table
-- in this schema. odoo_discovery_snapshots (V023), odoo_model_sync_state (V025) and
-- odoo_sync_run_models (V024) compare against current_setting(...)::UUID WITHOUT NULLIF, carry no
-- explicit WITH CHECK, and were never given FORCE ROW LEVEL SECURITY. odoo_sync_runs and
-- odoo_synced_records (V019) have all three, as do connectors, audit_log and the V038 generic tables.
--
-- WHAT THE DIVERGENCE COSTS TODAY: nothing to the runtime role.
--   * FORCE ROW LEVEL SECURITY only ever affects the TABLE OWNER. orqentra_api is not the owner, is
--     NOSUPERUSER and is NOBYPASSRLS, so ENABLE alone already governs every runtime statement.
--   * An UNSET context yields NULL on all five tables and denies cleanly.
--   * Only an EMPTY-STRING context differs: the V019 pair returns zero rows, while these three reach
--     ''::UUID and raise SQLSTATE 22P02. That is still fail-closed — no row is ever exposed — but it
--     surfaces as a database error instead of a clean empty result.
--
-- WHY IT IS WORTH NORMALISING ANYWAY. The behaviour above depends on facts about the runtime ROLE, not
-- on the policies themselves. A future change of table ownership, or a role granted BYPASSRLS by
-- mistake, would be caught by FORCE on two of these tables and missed on the other three. One shape
-- across all five removes that asymmetry and makes the catalog assertable by a permanent test.
--
-- THIS MIGRATION WAS APPROVED AND DEFERRED BEFORE IT WAS WRITTEN. The runtime-role cutover recorded it
-- as hardening debt rather than a blocker, in the documentation of
-- RealRlsHarnessCoverageTests.EmptyStringContext_NonNullifOdooPolicies_FailClosedWith22P02, which names
-- this exact fix — NULLIF plus FORCE — and states that the test must be updated to expect zero rows
-- when it lands. O5 lands it; that test is updated in the same slice.
--
-- CATALOG-ONLY. ALTER POLICY rewrites the policy expressions in place, keeping the policy's name, OID
-- and dependencies; ALTER TABLE ... FORCE ROW LEVEL SECURITY sets a pg_class flag. Neither rewrites
-- heap data, so no relfilenode changes and no row is read, written or locked for longer than the brief
-- ACCESS EXCLUSIVE lock each statement takes.
--
-- ADDING AN EXPLICIT WITH CHECK IS NOT A BEHAVIOUR CHANGE. A FOR ALL policy with no WITH CHECK already
-- reuses USING as the write check. Making it explicit leaves behaviour identical and makes
-- pg_policies.with_check non-null, which is what lets a test assert the shape instead of inferring it.
--
-- DELIBERATELY ABSENT:
--   * No policy rename, and no DROP/CREATE POLICY. ALTER POLICY keeps the name and the OID.
--   * No table, column, key, index or constraint change.
--   * No GRANT or REVOKE. Runtime privileges live only in
--     infra/docker/postgres/operator/orqentra_api_grants.sql, which needs no companion change: this
--     migration alters no privilege the runtime role holds.
--   * No ownership change.
--   * No data change of any kind — no INSERT, UPDATE, DELETE, MERGE or TRUNCATE.
--   * No touch of V023, V024 or V025, and none of V038 or V039. Applied migrations are FROZEN.
--
-- Flyway runs each migration in its own transaction; per V033 no explicit BEGIN appears here.
--
-- A VERSIONED MIGRATION THAT FAILS LOUDLY. V040 runs exactly once, against the V039 schema. Each policy
-- must already exist under the name below, so no statement carries IF EXISTS: a renamed or missing
-- policy is schema drift and this migration stops on it rather than silently creating something new.

-- ── odoo_discovery_snapshots ───────────────────────────────────────────────────

ALTER POLICY odoo_discovery_snapshots_tenant_isolation
ON odoo_discovery_snapshots
USING (
  organization_id =
  NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
)
WITH CHECK (
  organization_id =
  NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
);

ALTER TABLE odoo_discovery_snapshots
FORCE ROW LEVEL SECURITY;

-- ── odoo_model_sync_state ──────────────────────────────────────────────────────

ALTER POLICY odoo_model_sync_state_org_isolation
ON odoo_model_sync_state
USING (
  organization_id =
  NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
)
WITH CHECK (
  organization_id =
  NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
);

ALTER TABLE odoo_model_sync_state
FORCE ROW LEVEL SECURITY;

-- ── odoo_sync_run_models ───────────────────────────────────────────────────────

ALTER POLICY odoo_sync_run_models_org_isolation
ON odoo_sync_run_models
USING (
  organization_id =
  NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
)
WITH CHECK (
  organization_id =
  NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID
);

ALTER TABLE odoo_sync_run_models
FORCE ROW LEVEL SECURITY;
