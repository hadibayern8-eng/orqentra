-- =============================================================================
-- OPERATOR SCRIPT — least-privilege grants for the orqentra_ingest runtime role
-- =============================================================================
--
-- THIS IS NOT A FLYWAY MIGRATION AND IT NEVER RUNS AUTOMATICALLY.
--
-- It does not live in migrations/postgresql/ and it is not in the sibling
-- init/ directory (which the Postgres container auto-executes on first
-- creation). Grants depend on the schema already existing, and per
-- migrations/postgresql/README.md role bootstrap and role-scoped privileges
-- are applied out-of-band by a privileged operator, never by Flyway.
--
-- Run it by hand against a database that is already migrated:
--
--     psql -U <owner> -d <database> -f orqentra_ingest_grants.sql
--
-- Apply it to the disposable proof database and to each real database
-- separately. It is idempotent and declarative: it revokes the role's table
-- privileges in public first, then grants back exactly the approved matrix, so
-- re-running it also removes privilege drift.
--
-- CONTAINS NO PASSWORD AND NO SECRET. It never creates a role, never alters a
-- role, never changes ownership, never grants ALL, and never grants BYPASSRLS
-- or SUPERUSER.
--
-- WHAT THIS ROLE IS FOR. orqentra_ingest is the future connector-binding read
-- identity: given an authenticated organization, it answers whether a connector
-- id exists, is enabled, and has the claimed source_system. That is the whole
-- job. It is deliberately NARROWER than orqentra_api — one table, read only —
-- because a boundary service that only needs to look something up should not be
-- able to change anything.
-- =============================================================================

\set ON_ERROR_STOP on

-- ── PRE-GRANT FAIL-CLOSED GUARD ──────────────────────────────────────────────
--
-- Every check below runs BEFORE a single privilege changes. Verifying posture
-- after granting would mean the grants had already landed on an identity we
-- had just decided was unacceptable.
--
-- The refusal names only the violated ATTRIBUTE. It never echoes a password, a
-- connection string or any other credential material — this script is expected
-- to run under verbose operator logs.
DO $$
DECLARE
    r pg_roles%ROWTYPE;
BEGIN
    SELECT * INTO r FROM pg_roles WHERE rolname = 'orqentra_ingest';

    IF NOT FOUND THEN
        RAISE EXCEPTION
            'Role orqentra_ingest does not exist. Create it out-of-band first: '
            'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT. '
            'This script never creates roles.';
    END IF;

    -- A role that cannot log in cannot be the ingest runtime identity. Granting
    -- it privileges would be silently useless rather than loudly wrong.
    IF NOT r.rolcanlogin THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest violates LOGIN.';
    END IF;

    -- SUPERUSER ignores Row-Level Security entirely.
    IF r.rolsuper THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest violates NOSUPERUSER.';
    END IF;

    -- BYPASSRLS is the same bypass by a narrower name.
    IF r.rolbypassrls THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest violates NOBYPASSRLS.';
    END IF;

    -- REPLICATION is the bypass most easily overlooked: a replication role can
    -- stream the cluster and read every tenant's rows without ever issuing a
    -- SELECT, so no table-level grant matrix constrains it.
    IF r.rolreplication THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest violates NOREPLICATION.';
    END IF;

    IF r.rolcreatedb THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest violates NOCREATEDB.';
    END IF;

    -- CREATEROLE is narrowed in PostgreSQL 16 to roles the grantee created, but
    -- it remains a role-management capability a read-only boundary identity has
    -- no reason to hold.
    IF r.rolcreaterole THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest violates NOCREATEROLE.';
    END IF;

    -- NOINHERIT is defence in depth. With zero memberships it changes nothing;
    -- it matters precisely in the case the next check is meant to prevent.
    IF r.rolinherit THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest violates NOINHERIT.';
    END IF;

    -- MEMBERSHIP. This is why the check exists at all: REVOKE ALL ... FROM a
    -- role removes only what that role holds DIRECTLY. Anything reachable
    -- through a parent role survives the revoke and never appears in this
    -- role's own ACL entry, so the grant matrix below would be a description of
    -- part of its privileges rather than all of them.
    --
    -- The rule is zero memberships in ANY role, not "no membership in a known
    -- dangerous role": a whitelist would need maintaining forever and would
    -- miss whatever is added next.
    IF EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid) THEN
        RAISE EXCEPTION
            'Refusing to grant: orqentra_ingest is a member of another role. '
            'Membership can preserve effective privileges across REVOKE ALL.';
    END IF;

    -- OWNERSHIP, in THIS database. An owner holds implicit rights over its
    -- object regardless of the grant matrix, and without FORCE would bypass
    -- that object's own RLS policies.
    --
    -- NOTE THE SCOPE HONESTLY: pg_class is per-database, so this proves the
    -- role owns nothing relevant HERE. It says nothing about other databases on
    -- the cluster. Apply this script to each database it should hold privileges
    -- in, and it makes the same statement about each.
    IF (SELECT datdba FROM pg_database WHERE datname = current_database()) = r.oid THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest owns the target database.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_namespace WHERE nspname = 'public' AND nspowner = r.oid) THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_ingest owns schema public.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_class c
               JOIN pg_namespace n ON n.oid = c.relnamespace
               WHERE c.relowner = r.oid
                 AND c.relkind IN ('r', 'p', 'v', 'm', 'S')) THEN
        RAISE EXCEPTION
            'Refusing to grant: orqentra_ingest owns one or more tables, views or '
            'sequences in the target database.';
    END IF;
END
$$;

-- ── Connect + schema ─────────────────────────────────────────────────────────
-- current_database() rather than a literal: the same file is applied to the
-- real database and to the disposable proof database, and neither name belongs
-- hard-coded in an operator script.
--
-- PUBLIC currently holds CONNECT on the application database and USAGE on
-- schema public, so both grants below are declarative rather than
-- privilege-conferring today. They are written anyway so the role's access
-- survives a future REVOKE ... FROM PUBLIC, and so this file states the whole
-- intended posture rather than the part that happens not to be inherited.
DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO orqentra_ingest', current_database());
END
$$;

GRANT USAGE  ON SCHEMA public TO orqentra_ingest;
REVOKE CREATE ON SCHEMA public FROM orqentra_ingest;

-- ── Reset table/sequence privileges so the matrix below is authoritative ─────
REVOKE ALL PRIVILEGES ON ALL TABLES    IN SCHEMA public FROM orqentra_ingest;
REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM orqentra_ingest;

-- ── Approved privilege matrix — ONE TABLE, READ ONLY ─────────────────────────
--
-- The S3 connector binding needs connector id, enabled and source_system, with
-- the organization scope supplied by RLS rather than by an application
-- predicate. Table-level SELECT, not column-level: the RLS policy itself reads
-- organization_id, so a column grant would have to include it anyway, and
-- pinning a column list would turn every future column addition into a
-- privilege question. Table SELECT does not weaken tenant isolation here
-- because connectors carries FORCE ROW LEVEL SECURITY — the grant decides
-- access to the TABLE, the policy decides which ROWS.
GRANT SELECT ON TABLE public.connectors TO orqentra_ingest;

-- ── Deliberately NOT granted ─────────────────────────────────────────────────
--   connectors write access   no INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES
--                             or TRIGGER. The binding read answers a question;
--                             it never records one. TRUNCATE in particular is
--                             not filtered by RLS and would erase every
--                             tenant's rows at once.
--   every other table         organizations, users, organization_memberships,
--                             invitations, user_sessions,
--                             session_refresh_tokens, audit_log, the odoo_*
--                             and connector_* persistence tables, and the rest
--                             of public. The REVOKE ALL above is what keeps
--                             them absent; they are named here so the omission
--                             reads as deliberate.
--   audit_log                 not even INSERT. orqentra-ingest does not write
--                             audit rows today; when it needs to, that is a
--                             reviewed grant with a code path behind it.
--   sequences                 none. A SELECT-only role advances nothing.
--   functions                 none.
--   DEFAULT PRIVILEGES        untouched, so a future table cannot arrive
--                             pre-granted.
--
-- Adding anything here requires a corresponding, reviewed code path. Do not
-- pre-grant for anticipated work.

-- ── Verification ─────────────────────────────────────────────────────────────
--
-- Assertions, not just output: an operator reading a wall of \echo can miss a
-- wrong line, and a harness parsing it can miss it too. Each check below raises
-- if the final state is not the approved one.
DO $$
DECLARE
    r           pg_roles%ROWTYPE;
    unexpected  text;
BEGIN
    SELECT * INTO r FROM pg_roles WHERE rolname = 'orqentra_ingest';

    IF NOT (r.rolcanlogin
            AND NOT r.rolsuper AND NOT r.rolbypassrls AND NOT r.rolreplication
            AND NOT r.rolcreatedb AND NOT r.rolcreaterole AND NOT r.rolinherit) THEN
        RAISE EXCEPTION 'Post-grant posture check failed for orqentra_ingest.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid) THEN
        RAISE EXCEPTION 'orqentra_ingest must not be a member of another role.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_class c
               WHERE c.relowner = r.oid AND c.relkind IN ('r', 'p', 'v', 'm', 'S')) THEN
        RAISE EXCEPTION 'orqentra_ingest must not own objects in the target database.';
    END IF;

    IF NOT has_database_privilege('orqentra_ingest', current_database(), 'CONNECT') THEN
        RAISE EXCEPTION 'orqentra_ingest must hold CONNECT on the target database.';
    END IF;

    IF NOT has_schema_privilege('orqentra_ingest', 'public', 'USAGE') THEN
        RAISE EXCEPTION 'orqentra_ingest must hold USAGE on schema public.';
    END IF;

    IF has_schema_privilege('orqentra_ingest', 'public', 'CREATE') THEN
        RAISE EXCEPTION 'orqentra_ingest must not hold CREATE on schema public.';
    END IF;

    IF NOT has_table_privilege('orqentra_ingest', 'public.connectors', 'SELECT') THEN
        RAISE EXCEPTION 'orqentra_ingest must hold SELECT on public.connectors.';
    END IF;

    -- Every write verb on the one table it can read.
    IF has_table_privilege('orqentra_ingest', 'public.connectors', 'INSERT')
       OR has_table_privilege('orqentra_ingest', 'public.connectors', 'UPDATE')
       OR has_table_privilege('orqentra_ingest', 'public.connectors', 'DELETE')
       OR has_table_privilege('orqentra_ingest', 'public.connectors', 'TRUNCATE')
       OR has_table_privilege('orqentra_ingest', 'public.connectors', 'REFERENCES')
       OR has_table_privilege('orqentra_ingest', 'public.connectors', 'TRIGGER') THEN
        RAISE EXCEPTION 'orqentra_ingest must hold SELECT only on public.connectors.';
    END IF;

    -- Effective privilege on every other table in public, whatever its source:
    -- direct grant, PUBLIC, or membership. Reading relacl alone would miss the
    -- last two.
    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public'
      AND c.relkind IN ('r', 'p')
      AND c.relname <> 'connectors'
      AND (has_table_privilege('orqentra_ingest', c.oid, 'SELECT')
           OR has_table_privilege('orqentra_ingest', c.oid, 'INSERT')
           OR has_table_privilege('orqentra_ingest', c.oid, 'UPDATE')
           OR has_table_privilege('orqentra_ingest', c.oid, 'DELETE')
           OR has_table_privilege('orqentra_ingest', c.oid, 'TRUNCATE'));

    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_ingest holds unexpected table privileges: %', unexpected;
    END IF;

    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public'
      AND c.relkind = 'S'
      AND (has_sequence_privilege('orqentra_ingest', c.oid, 'USAGE')
           OR has_sequence_privilege('orqentra_ingest', c.oid, 'SELECT')
           OR has_sequence_privilege('orqentra_ingest', c.oid, 'UPDATE'));

    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_ingest holds unexpected sequence privileges: %', unexpected;
    END IF;
END
$$;

\echo ''
\echo '=== orqentra_ingest posture (login must be t, everything else f) ==='
SELECT rolcanlogin, rolsuper, rolbypassrls, rolreplication,
       rolcreatedb, rolcreaterole, rolinherit
FROM pg_roles WHERE rolname = 'orqentra_ingest';

\echo ''
\echo '=== effective table privileges (must be connectors/SELECT only) ==='
SELECT table_name,
       string_agg(DISTINCT privilege_type, ',' ORDER BY privilege_type) AS privileges
FROM information_schema.role_table_grants
WHERE grantee = 'orqentra_ingest' AND table_schema = 'public'
GROUP BY table_name
ORDER BY table_name;

\echo ''
\echo '=== schema privileges (usage must be t, create must be f) ==='
SELECT has_schema_privilege('orqentra_ingest', 'public', 'USAGE')  AS schema_usage,
       has_schema_privilege('orqentra_ingest', 'public', 'CREATE') AS schema_create;

\echo ''
\echo '=== role memberships (must be empty) ==='
SELECT r.rolname AS member_of
FROM pg_auth_members m
JOIN pg_roles r ON r.oid = m.roleid
WHERE m.member = (SELECT oid FROM pg_roles WHERE rolname = 'orqentra_ingest');
