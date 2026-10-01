-- =====================================================================================================
-- OPERATOR SCRIPT — bootstrap of the orqentra_event_type_fence OWNER role (Runtime Event-Type H1c-F2a)
-- =====================================================================================================
--
-- Run as the database owner / migration identity, BEFORE V042:
--     psql -U <owner> -d <database> -v ON_ERROR_STOP=1 -f orqentra_event_type_fence_grants.sql
--
-- WHAT THIS ROLE IS FOR. V042 (H1c-F2, not yet created) will add the event-type fencing generation and the
-- per-generation declaration history, maintained by SECURITY DEFINER triggers on `connectors`. Those functions must
-- NOT run as the migration identity (SUPERUSER and BYPASSRLS in development): a SECURITY DEFINER function owned by a
-- privileged role is an escalation path and would write the RLS-forced history while bypassing RLS. They will be
-- owned by THIS role — NOLOGIN, non-superuser, non-BYPASSRLS, owning nothing else — and V042 will transfer that
-- ownership INSIDE the migration (ordering decision (b): prerequisite first). V042 refuses to run unless this role
-- already exists with the exact posture asserted at the end of this script.
--
-- WHAT THIS SCRIPT DOES — AND ONLY THIS (before V042):
--   1. creates the role when it is absent, with exactly
--        NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT   (no password)
--   2. when it already exists, REFUSES any dangerous drift (it never repairs it):
--        LOGIN, SUPERUSER, BYPASSRLS, CREATEDB, CREATEROLE, REPLICATION, a password, any membership in either
--        direction, ownership of anything other than the future fence functions, or any explicit privilege other
--        than the future fence-history grants;
--      the ONE normalized drift is INHERIT -> NOINHERIT, which only removes privilege (the role has no memberships);
--   3. asserts the posture contract (the delimited block below), which V042 embeds byte-for-byte.
--
-- WHAT IT DELIBERATELY DOES NOT DO: grant anything (V042's objects do not exist yet, and nothing is granted
-- "in advance"), create a table, function or trigger, transfer ownership, set or read a password for this role, or
-- touch any other role. Every statement runs in ONE transaction: a refusal changes nothing.
--
-- It is idempotent: a second run against a correct role changes nothing.
-- It reads pg_authid (the password check), so it must run as a superuser / the migration identity; anything else
-- fails closed.
-- =====================================================================================================

\set ON_ERROR_STOP on

BEGIN;

-- ── 1. Create when absent; refuse dangerous drift when present ──────────────────────────────────────
DO $$
DECLARE
    r pg_roles%ROWTYPE;
    fence_oid oid;
BEGIN
    SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = 'orqentra_event_type_fence';

    IF NOT FOUND THEN
        CREATE ROLE orqentra_event_type_fence
            NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT;
        RETURN;
    END IF;

    fence_oid := r.oid;

    IF r.rolcanlogin    THEN RAISE EXCEPTION 'orqentra_event_type_fence has LOGIN: refusing. It is an owner role, never a login; remove the role or the attribute deliberately.'; END IF;
    IF r.rolsuper       THEN RAISE EXCEPTION 'orqentra_event_type_fence is SUPERUSER: refusing. A SECURITY DEFINER owner must not be privileged.'; END IF;
    IF r.rolbypassrls   THEN RAISE EXCEPTION 'orqentra_event_type_fence has BYPASSRLS: refusing. The fence history is RLS-forced and must stay so for its owner.'; END IF;
    IF r.rolcreatedb    THEN RAISE EXCEPTION 'orqentra_event_type_fence has CREATEDB: refusing.'; END IF;
    IF r.rolcreaterole  THEN RAISE EXCEPTION 'orqentra_event_type_fence has CREATEROLE: refusing.'; END IF;
    IF r.rolreplication THEN RAISE EXCEPTION 'orqentra_event_type_fence has REPLICATION: refusing.'; END IF;

    IF EXISTS (SELECT 1 FROM pg_catalog.pg_authid WHERE oid = fence_oid AND rolpassword IS NOT NULL) THEN
        RAISE EXCEPTION 'orqentra_event_type_fence has a password: refusing. The role never logs in and must hold no secret.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member = fence_oid OR roleid = fence_oid) THEN
        RAISE EXCEPTION 'orqentra_event_type_fence has a role membership (as member or as granted role): refusing. '
                        'Membership could lend or borrow privileges; no role may be a member of the fence owner.';
    END IF;

    -- Ownership: nothing but the future V042 fence functions (public.event_type_fence_*).
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class     WHERE relowner = fence_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspowner = fence_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_database  WHERE datdba   = fence_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_type t
                   WHERE t.typowner = fence_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                   WHERE p.proowner = fence_oid
                     AND NOT (n.nspname = 'public' AND p.proname LIKE 'event\_type\_fence\_%')) THEN
        RAISE EXCEPTION 'orqentra_event_type_fence owns an object other than the event-type fence functions: refusing.';
    END IF;

    -- Explicit privileges: none, except V042's exact fence-history grants once that table exists.
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
                WHERE a.grantee = fence_oid
                  AND NOT (c.relname = 'connector_event_type_declaration_generations'
                           AND c.relnamespace = 'public'::regnamespace
                           AND a.privilege_type IN ('SELECT', 'INSERT', 'UPDATE')))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_attribute att, LATERAL pg_catalog.aclexplode(att.attacl) a
                   WHERE a.grantee = fence_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace n, LATERAL pg_catalog.aclexplode(n.nspacl) a
                   WHERE a.grantee = fence_oid AND NOT (n.nspname = 'public' AND a.privilege_type = 'USAGE'))
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_database d, LATERAL pg_catalog.aclexplode(d.datacl) a
                   WHERE a.grantee = fence_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_default_acl WHERE defaclrole = fence_oid)
       OR EXISTS (SELECT 1 FROM pg_catalog.pg_default_acl da, LATERAL pg_catalog.aclexplode(da.defaclacl) a
                   WHERE a.grantee = fence_oid) THEN
        RAISE EXCEPTION 'orqentra_event_type_fence holds an explicit privilege outside the approved fence surface: refusing.';
    END IF;

    -- The one normalized drift: INHERIT only ever adds privilege through memberships, and there are none.
    IF r.rolinherit THEN
        ALTER ROLE orqentra_event_type_fence NOINHERIT;
    END IF;
END
$$;

-- ── 2. THE POSTURE CONTRACT ─────────────────────────────────────────────────────────────────────────
-- BEGIN EVENT-TYPE FENCE ROLE POSTURE CONTRACT
-- V042 (H1c-F2) embeds this block byte-for-byte and refuses to run unless it passes. A permanent test compares the
-- two copies.
DO $$
DECLARE
    r pg_roles%ROWTYPE;
BEGIN
    SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = 'orqentra_event_type_fence';
    IF NOT FOUND THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_event_type_fence does not exist. Run infra/docker/postgres/operator/orqentra_event_type_fence_grants.sql first.';
    END IF;
    IF r.rolcanlogin OR r.rolsuper OR r.rolbypassrls OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolinherit THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_event_type_fence does not have the exact posture '
                        'NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
        RAISE EXCEPTION 'Prerequisite role orqentra_event_type_fence has a role membership.';
    END IF;
END
$$;
-- END EVENT-TYPE FENCE ROLE POSTURE CONTRACT

COMMIT;
