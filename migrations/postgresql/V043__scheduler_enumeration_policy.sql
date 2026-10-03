-- V043 — Scheduler enumeration policy (Connector Scheduler Identity, SI-1)
--
-- WHAT THIS IS. The one persisted object the approved Connector Scheduler Identity design needs (docs/06 →
-- "Connector Scheduler Identity"): a role-scoped, SELECT-only row-level-security policy on connectors that lets the
-- dedicated orqentra_scheduler role see connector ROWS across organizations. Which COLUMNS it can see is decided
-- elsewhere — by infra/docker/postgres/operator/orqentra_scheduler_grants.sql, which grants SELECT on exactly
-- connectors(id, organization_id, source_system, enabled) and nothing else. Rows from this policy, columns from that
-- grant: neither alone exposes anything.
--
--   policy  orqentra_scheduler_fleet_select   ON public.connectors   AS PERMISSIVE   FOR SELECT
--           TO orqentra_scheduler   USING (true)
--
-- ADDITIVE AND ROLE-SCOPED. PostgreSQL ORs permissive policies per role, so this widens rows for orqentra_scheduler
-- ONLY. The existing tenant_isolation policy (V016) is untouched and still decides every other role's rows —
-- orqentra_api, orqentra_ingest and orqentra_validate see exactly what they saw before. ENABLE and FORCE row level
-- security stay on. There is no BYPASSRLS anywhere and no SECURITY DEFINER function: the design rejected both.
--
-- WHAT THIS MIGRATION DOES NOT DO. It creates no role (an operator prerequisite), grants no privilege (the operator
-- grant script does), creates no table, column, function, trigger or index, changes no data, and touches no event-
-- type fence object. Nothing reads through this policy yet: the scheduler's enumeration is SI-3, and until then
-- ListAllEnabledBySourceSystemAsync stays an unconditional refusal and Odoo:PollingEnabled stays false.
--
-- THE PREREQUISITE. orqentra_scheduler must already exist with the exact approved posture, created by
-- infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql. The delimited contract below is that script's
-- contract, byte-for-byte (a permanent test compares the two copies): an absent role, or one that is NOLOGIN,
-- SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION or INHERIT, a member of any role, a role anything is a member
-- of, or an owner of any object, is REFUSED before the policy exists. This migration never normalizes a role.
--
-- WHO MAY RUN THIS. CREATE POLICY requires owning connectors (or SUPERUSER). The migration identity (orqentra_dev,
-- docs/04) owns it; anything else is refused below, before any object is created.
--
-- FROZEN once committed. A correction is V044 or later, never an edit.

SET LOCAL lock_timeout = '5s';

-- ── 1. The migration identity may create a policy on connectors ─────────────────────────────────────
DO $$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = current_user AND rolsuper)
       AND (SELECT c.relowner FROM pg_catalog.pg_class c WHERE c.oid = 'public.connectors'::regclass)
           <> (SELECT r.oid FROM pg_catalog.pg_roles r WHERE r.rolname = current_user) THEN
        RAISE EXCEPTION 'V043 must run as the owner of public.connectors (the migration identity): refusing.';
    END IF;
END
$$;

-- ── 2. The prerequisite role (the bootstrap's contract, byte-for-byte) ──────────────────────────────
-- BEGIN SCHEDULER ROLE POSTURE CONTRACT
-- V043 (Connector Scheduler Identity SI-1) embeds this block byte-for-byte and refuses to run unless it passes. A
-- permanent test compares the two copies.
DO $$
DECLARE
    r pg_roles%ROWTYPE;
BEGIN
    SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = 'orqentra_scheduler';
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_scheduler does not exist. Run infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql first.';
    END IF;
    IF NOT r.rolcanlogin OR r.rolsuper OR r.rolbypassrls OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolinherit THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_scheduler does not have the exact posture '
                        'LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_scheduler has a role membership.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class     WHERE relowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_database  WHERE datdba   = r.oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_type      WHERE typowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_proc      WHERE proowner = r.oid) THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_scheduler owns an object.';
    END IF;
END
$$;
-- END SCHEDULER ROLE POSTURE CONTRACT

-- ── 3. The row-level-security topology this policy is added to ──────────────────────────────────────
DO $$
BEGIN
    IF NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_catalog.pg_class WHERE oid = 'public.connectors'::regclass) THEN
        RAISE EXCEPTION 'public.connectors must ENABLE and FORCE row level security before V043: refusing.';
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_catalog.pg_policy p
         WHERE p.polrelid = 'public.connectors'::regclass
           AND p.polname = 'tenant_isolation'
           AND p.polcmd = '*'
           AND p.polpermissive
           AND p.polroles = ARRAY[0::oid]
           AND pg_catalog.pg_get_expr(p.polqual, p.polrelid)
               = '(organization_id = (NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text))::uuid)'
           AND pg_catalog.pg_get_expr(p.polwithcheck, p.polrelid)
               = '(organization_id = (NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text))::uuid)') THEN
        RAISE EXCEPTION 'public.connectors does not carry the expected V016 tenant_isolation policy: refusing.';
    END IF;
    IF (SELECT count(*) FROM pg_catalog.pg_policy WHERE polrelid = 'public.connectors'::regclass) <> 1 THEN
        RAISE EXCEPTION 'public.connectors carries a policy other than tenant_isolation: refusing.';
    END IF;
END
$$;

-- ── 4. The policy ──────────────────────────────────────────────────────────────────────────────────
CREATE POLICY orqentra_scheduler_fleet_select ON public.connectors
    AS PERMISSIVE
    FOR SELECT
    TO orqentra_scheduler
    USING (true);

-- ── 5. Post-conditions ─────────────────────────────────────────────────────────────────────────────
DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_catalog.pg_policy p
         WHERE p.polrelid = 'public.connectors'::regclass
           AND p.polname = 'orqentra_scheduler_fleet_select'
           AND p.polcmd = 'r'
           AND p.polpermissive
           AND p.polroles = ARRAY[(SELECT oid FROM pg_catalog.pg_roles WHERE rolname = 'orqentra_scheduler')]
           AND pg_catalog.pg_get_expr(p.polqual, p.polrelid) = 'true'
           AND p.polwithcheck IS NULL) THEN
        RAISE EXCEPTION 'V043 post-condition failed: the scheduler policy does not have its exact shape.';
    END IF;
    IF (SELECT count(*) FROM pg_catalog.pg_policy WHERE polrelid = 'public.connectors'::regclass) <> 2 THEN
        RAISE EXCEPTION 'V043 post-condition failed: public.connectors must carry exactly tenant_isolation and the scheduler policy.';
    END IF;
    IF NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_catalog.pg_class WHERE oid = 'public.connectors'::regclass) THEN
        RAISE EXCEPTION 'V043 post-condition failed: public.connectors must still ENABLE and FORCE row level security.';
    END IF;
END
$$;
