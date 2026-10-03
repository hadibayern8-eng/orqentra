-- =====================================================================================================
-- OPERATOR SCRIPT — bootstrap of the orqentra_scheduler role (Connector Scheduler Identity, SI-1)
-- =====================================================================================================
--
-- Run as the database owner / migration identity, BEFORE V043:
--     psql -U <owner> -d <database> -v ON_ERROR_STOP=1 -f orqentra_scheduler_bootstrap.sql
--
-- WHAT THIS ROLE IS FOR. The future connector scheduler (SI-3) needs ONE cross-tenant read: which connectors exist
-- (organization_id, id, source_system, enabled), so it can hand each candidate to the ordinary tenant-scoped sync
-- funnel. That read must never be acquired by orqentra_api. It belongs to this dedicated role — LOGIN (SI-2 gives it
-- a password; SI-3 connects with it), NOSUPERUSER, NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT,
-- no membership, owning nothing. Its fleet ROW visibility comes only from V043's role-scoped SELECT policy on
-- connectors; its COLUMN visibility comes only from orqentra_scheduler_grants.sql (four columns, SELECT only).
--
-- ORDER (prerequisite-first, as for the event-type fence owner):
--     1. this script            creates / asserts the role
--     2. Flyway V043            asserts the role's posture (the delimited contract below, embedded byte-for-byte)
--                               and creates the role-scoped policy
--     3. orqentra_scheduler_grants.sql   normalizes the exact four-column grant
--
-- WHAT THIS SCRIPT DOES — AND ONLY THIS:
--   1. creates the role when it is absent, with exactly
--        LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT   (no password)
--   2. when it already exists, REFUSES every dangerous or privilege-adding drift (it never repairs it):
--        NOLOGIN, SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION, any membership in either direction,
--        ownership of any object, or any explicit privilege outside the approved scheduler surface
--        (CONNECT on this database, USAGE on schema public, SELECT on connectors' four approved columns);
--      the ONE normalized drift is INHERIT -> NOINHERIT, which only removes privilege (there are no memberships);
--   3. asserts the posture contract (the delimited block below), which V043 embeds byte-for-byte.
--
-- A PASSWORD IS TOLERATED, NEVER READ. SI-1 sets none. SI-2 provisions the role's password through its own tool and
-- DPAPI store; re-running this bootstrap afterwards must not fail because of it. This script never sets, reads,
-- compares or prints a password.
--
-- WHAT IT DELIBERATELY DOES NOT DO: grant anything, create a table, function, trigger or policy, transfer ownership,
-- or touch any other role. Every statement runs in ONE transaction: a refusal changes nothing.
--
-- It is idempotent: a second run against a correct role changes nothing.
-- It creates a role, so it must run as a superuser / the migration identity; anything else fails closed.
-- =====================================================================================================

\set ON_ERROR_STOP on

BEGIN;

-- ── 1. Create when absent; refuse dangerous drift when present ──────────────────────────────────────
DO $$
DECLARE
    r pg_roles%ROWTYPE;
    scheduler_oid oid;
BEGIN
    SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = 'orqentra_scheduler';

    IF NOT FOUND THEN
        CREATE ROLE orqentra_scheduler
            LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;
        RETURN;
    END IF;

    scheduler_oid := r.oid;

    IF NOT r.rolcanlogin THEN RAISE EXCEPTION 'orqentra_scheduler lacks LOGIN: refusing. The approved scheduler identity is a LOGIN role; granting LOGIN to an existing role is a deliberate manual decision, never a silent repair.'; END IF;
    IF r.rolsuper       THEN RAISE EXCEPTION 'orqentra_scheduler is SUPERUSER: refusing. The scheduler identity must never be privileged.'; END IF;
    IF r.rolbypassrls   THEN RAISE EXCEPTION 'orqentra_scheduler has BYPASSRLS: refusing. Its fleet read comes only from the role-scoped V043 policy.'; END IF;
    IF r.rolcreatedb    THEN RAISE EXCEPTION 'orqentra_scheduler has CREATEDB: refusing.'; END IF;
    IF r.rolcreaterole  THEN RAISE EXCEPTION 'orqentra_scheduler has CREATEROLE: refusing.'; END IF;
    IF r.rolreplication THEN RAISE EXCEPTION 'orqentra_scheduler has REPLICATION: refusing.'; END IF;

    IF EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member = scheduler_oid OR roleid = scheduler_oid) THEN
        RAISE EXCEPTION 'orqentra_scheduler has a role membership (as member or as granted role): refusing. '
                        'Membership could lend or borrow privileges; the scheduler identity has none.';
    END IF;

    -- Ownership: none at all.
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class     WHERE relowner = scheduler_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspowner = scheduler_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_database  WHERE datdba   = scheduler_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_type      WHERE typowner = scheduler_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_proc      WHERE proowner = scheduler_oid) THEN
        RAISE EXCEPTION 'orqentra_scheduler owns an object: refusing. The scheduler identity owns nothing.';
    END IF;

    -- Explicit privileges: only the approved scheduler surface (what orqentra_scheduler_grants.sql grants).
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
                WHERE a.grantee = scheduler_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_attribute att, LATERAL pg_catalog.aclexplode(att.attacl) a
                   WHERE a.grantee = scheduler_oid
                     AND NOT (att.attrelid = coalesce(to_regclass('public.connectors'), 0::oid)
                              AND att.attname IN ('id', 'organization_id', 'source_system', 'enabled')
                              AND a.privilege_type = 'SELECT'))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace n, LATERAL pg_catalog.aclexplode(n.nspacl) a
                   WHERE a.grantee = scheduler_oid AND NOT (n.nspname = 'public' AND a.privilege_type = 'USAGE'))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_database d, LATERAL pg_catalog.aclexplode(d.datacl) a
                   WHERE a.grantee = scheduler_oid
                     AND NOT (d.datname = current_database() AND a.privilege_type = 'CONNECT'))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_proc p, LATERAL pg_catalog.aclexplode(p.proacl) a
                   WHERE a.grantee = scheduler_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_default_acl WHERE defaclrole = scheduler_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_default_acl da, LATERAL pg_catalog.aclexplode(da.defaclacl) a
                   WHERE a.grantee = scheduler_oid) THEN
        RAISE EXCEPTION 'orqentra_scheduler holds an explicit privilege outside the approved scheduler surface: refusing.';
    END IF;

    -- The one normalized drift: INHERIT only ever adds privilege through memberships, and there are none.
    IF r.rolinherit THEN
        ALTER ROLE orqentra_scheduler NOINHERIT;
    END IF;
END
$$;

-- ── 2. THE POSTURE CONTRACT ─────────────────────────────────────────────────────────────────────────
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

COMMIT;
