-- =============================================================================
-- OPERATOR SCRIPT — least-privilege grants for the orqentra_validate runtime role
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
--     psql -U <owner> -d <database> -f orqentra_validate_grants.sql
--
-- It is idempotent and declarative: it revokes the role's table and sequence
-- privileges in public first (which also removes any column-level grant), then
-- grants back exactly the approved matrix, so re-running it also removes
-- privilege drift. Every change and every check runs in ONE transaction: a
-- failed post-grant assertion rolls the whole run back.
--
-- CONTAINS NO PASSWORD AND NO SECRET. It never creates a role, never alters a
-- role, never changes ownership, never grants ALL, never touches PUBLIC, and
-- never grants BYPASSRLS or SUPERUSER.
--
-- WHAT THIS ROLE IS FOR (runtime event-type enforcement, E1). orqentra_validate
-- is the future connector-contract READ identity of orqentra-validate: given a
-- verified organization, it reads one connector's source_system and its
-- event_type_definitions, under Row-Level Security. That is the whole job, so
-- the grant is COLUMN-LEVEL: four columns of one table, read only. It is
-- deliberately narrower than orqentra_ingest (table-level SELECT on connectors):
-- credential_ref, configuration, ues_mapping and every other connector column
-- stay unreadable, and a column added to connectors later arrives unreadable.
--
-- Creating the role, and its credential, is a separate out-of-band operator
-- step. This script refuses a role that does not already exist.
-- =============================================================================

\set ON_ERROR_STOP on

BEGIN;

-- ── PRE-GRANT FAIL-CLOSED GUARD ──────────────────────────────────────────────
--
-- Every check below runs BEFORE a single privilege changes. Verifying posture
-- after granting would mean the grants had already landed on an identity we
-- had just decided was unacceptable.
--
-- The refusal names only the violated ATTRIBUTE. It never echoes a password, a
-- connection string or any other credential material.
DO $$
DECLARE
    r pg_roles%ROWTYPE;
BEGIN
    SELECT * INTO r FROM pg_roles WHERE rolname = 'orqentra_validate';
    IF NOT FOUND THEN
        RAISE EXCEPTION
            'Role orqentra_validate does not exist. Create it out-of-band first: '
            'LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT. '
            'This script never creates roles.';
    END IF;

    -- A role that cannot log in cannot be the validate runtime identity.
    IF NOT r.rolcanlogin THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate violates LOGIN.';
    END IF;

    -- SUPERUSER ignores Row-Level Security and every privilege check.
    IF r.rolsuper THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate violates NOSUPERUSER.';
    END IF;

    -- BYPASSRLS is the same tenant bypass by a narrower name.
    IF r.rolbypassrls THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate violates NOBYPASSRLS.';
    END IF;

    -- A replication role can stream every tenant's rows without issuing a SELECT,
    -- so no grant matrix constrains it.
    IF r.rolreplication THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate violates NOREPLICATION.';
    END IF;

    IF r.rolcreatedb THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate violates NOCREATEDB.';
    END IF;

    IF r.rolcreaterole THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate violates NOCREATEROLE.';
    END IF;

    -- NOINHERIT is defence in depth: with zero memberships it changes nothing; it
    -- matters precisely in the case the next check prevents.
    IF r.rolinherit THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate violates NOINHERIT.';
    END IF;

    -- MEMBERSHIP. REVOKE ALL ... FROM a role removes only what that role holds
    -- DIRECTLY. Anything reachable through a parent role survives the revoke and
    -- never appears in this role's ACL entries, so the matrix below would describe
    -- only part of its privileges. The rule is zero memberships in ANY role.
    IF EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid) THEN
        RAISE EXCEPTION
            'Refusing to grant: orqentra_validate is a member of another role. '
            'Membership can preserve effective privileges across REVOKE ALL.';
    END IF;

    -- OWNERSHIP, in THIS database. An owner holds implicit rights over its object
    -- regardless of the grant matrix. pg_class is per-database, so this speaks for
    -- the target database only; apply the script to each database separately.
    IF (SELECT datdba FROM pg_database WHERE datname = current_database()) = r.oid THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate owns the target database.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_namespace WHERE nspowner = r.oid) THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate owns a schema in the target database.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_class c
               WHERE c.relowner = r.oid
                 AND c.relkind IN ('r', 'p', 'v', 'm', 'f', 'S')) THEN
        RAISE EXCEPTION
            'Refusing to grant: orqentra_validate owns one or more tables, views or '
            'sequences in the target database.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_proc p WHERE p.proowner = r.oid) THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_validate owns a function in the target database.';
    END IF;
END
$$;

-- ── Connect + schema ─────────────────────────────────────────────────────────
-- current_database() rather than a literal: the same file is applied to the
-- disposable proof database and to each real database.
DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO orqentra_validate', current_database());
END
$$;

GRANT USAGE  ON SCHEMA public TO orqentra_validate;
REVOKE CREATE ON SCHEMA public FROM orqentra_validate;

-- ── Reset table/sequence privileges so the matrix below is authoritative ─────
-- Revoking a table privilege also revokes the matching privilege on every
-- column of that table, so this removes column-level drift as well.
REVOKE ALL PRIVILEGES ON ALL TABLES    IN SCHEMA public FROM orqentra_validate;
REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM orqentra_validate;

-- ── Approved privilege matrix — FOUR COLUMNS OF ONE TABLE, READ ONLY ─────────
--
-- The contract read needs the key (id, organization_id) and the contract
-- (source_system, event_type_definitions). organization_id is also the column
-- the tenant_isolation policy reads. connectors carries ENABLE + FORCE ROW LEVEL
-- SECURITY: this grant decides which COLUMNS the role may read, the policy
-- decides which ROWS.
GRANT SELECT (id, organization_id, source_system, event_type_definitions)
    ON TABLE public.connectors TO orqentra_validate;

-- ── Deliberately NOT granted ─────────────────────────────────────────────────
--   table-level SELECT        would expose every current and future column.
--   other connectors columns  credential_ref, configuration, ues_mapping and the
--                             rest: the contract read never needs them.
--   write access              no INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES
--                             or TRIGGER. The enforcement record is the pipeline
--                             DLQ plus closed logs, never a database write.
--   every other table         the REVOKE ALL above keeps them absent.
--   sequences, functions      none.
--   PUBLIC                    untouched.
--   DEFAULT PRIVILEGES        untouched, so a future table cannot arrive
--                             pre-granted.
--
-- Adding anything here requires a corresponding, reviewed code path. Do not
-- pre-grant for anticipated work.

-- ── Verification ─────────────────────────────────────────────────────────────
--
-- Assertions, not output: each check raises if the final EFFECTIVE state —
-- whatever its source: direct grant, PUBLIC or membership — is not the approved
-- one, and the raise rolls back every change above.
DO $$
DECLARE
    r           pg_roles%ROWTYPE;
    approved    CONSTANT text[] := ARRAY['id', 'organization_id', 'source_system', 'event_type_definitions'];
    unexpected  text;
BEGIN
    SELECT * INTO r FROM pg_roles WHERE rolname = 'orqentra_validate';

    IF NOT (r.rolcanlogin
            AND NOT r.rolsuper AND NOT r.rolbypassrls AND NOT r.rolreplication
            AND NOT r.rolcreatedb AND NOT r.rolcreaterole AND NOT r.rolinherit) THEN
        RAISE EXCEPTION 'Post-grant posture check failed for orqentra_validate.';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid) THEN
        RAISE EXCEPTION 'orqentra_validate must not be a member of another role.';
    END IF;

    IF NOT has_database_privilege('orqentra_validate', current_database(), 'CONNECT') THEN
        RAISE EXCEPTION 'orqentra_validate must hold CONNECT on the target database.';
    END IF;

    IF NOT has_schema_privilege('orqentra_validate', 'public', 'USAGE') THEN
        RAISE EXCEPTION 'orqentra_validate must hold USAGE on schema public.';
    END IF;

    IF has_schema_privilege('orqentra_validate', 'public', 'CREATE') THEN
        RAISE EXCEPTION 'orqentra_validate must not hold CREATE on schema public.';
    END IF;

    -- No TABLE-level privilege of any kind on connectors.
    IF has_table_privilege('orqentra_validate', 'public.connectors', 'SELECT')
       OR has_table_privilege('orqentra_validate', 'public.connectors', 'INSERT')
       OR has_table_privilege('orqentra_validate', 'public.connectors', 'UPDATE')
       OR has_table_privilege('orqentra_validate', 'public.connectors', 'DELETE')
       OR has_table_privilege('orqentra_validate', 'public.connectors', 'TRUNCATE')
       OR has_table_privilege('orqentra_validate', 'public.connectors', 'REFERENCES')
       OR has_table_privilege('orqentra_validate', 'public.connectors', 'TRIGGER') THEN
        RAISE EXCEPTION 'orqentra_validate must hold no table-level privilege on public.connectors.';
    END IF;

    -- Every approved column exists and is readable.
    SELECT string_agg(col, ', ' ORDER BY col) INTO unexpected
    FROM unnest(approved) AS col
    WHERE NOT EXISTS (SELECT 1 FROM pg_attribute a
                      WHERE a.attrelid = 'public.connectors'::regclass
                        AND a.attname = col AND a.attnum > 0 AND NOT a.attisdropped)
       OR NOT has_column_privilege('orqentra_validate', 'public.connectors', col, 'SELECT');

    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_validate must hold SELECT on connectors columns: %', unexpected;
    END IF;

    -- EXACTLY those columns are readable, and no column is writable or referenceable.
    SELECT string_agg(a.attname, ', ' ORDER BY a.attname) INTO unexpected
    FROM pg_attribute a
    WHERE a.attrelid = 'public.connectors'::regclass
      AND a.attnum > 0 AND NOT a.attisdropped
      AND ((a.attname <> ALL (approved)
            AND has_column_privilege('orqentra_validate', 'public.connectors', a.attname, 'SELECT'))
           OR has_column_privilege('orqentra_validate', 'public.connectors', a.attname, 'INSERT')
           OR has_column_privilege('orqentra_validate', 'public.connectors', a.attname, 'UPDATE')
           OR has_column_privilege('orqentra_validate', 'public.connectors', a.attname, 'REFERENCES'));

    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_validate holds unexpected connectors column privileges: %', unexpected;
    END IF;

    -- Effective privilege on every other relation in public, at table OR column level.
    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public'
      AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
      AND c.relname <> 'connectors'
      AND (has_any_column_privilege('orqentra_validate', c.oid, 'SELECT')
           OR has_any_column_privilege('orqentra_validate', c.oid, 'INSERT')
           OR has_any_column_privilege('orqentra_validate', c.oid, 'UPDATE')
           OR has_any_column_privilege('orqentra_validate', c.oid, 'REFERENCES')
           OR has_table_privilege('orqentra_validate', c.oid, 'DELETE')
           OR has_table_privilege('orqentra_validate', c.oid, 'TRUNCATE')
           OR has_table_privilege('orqentra_validate', c.oid, 'TRIGGER'));

    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_validate holds unexpected table privileges: %', unexpected;
    END IF;

    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public'
      AND c.relkind = 'S'
      AND (has_sequence_privilege('orqentra_validate', c.oid, 'USAGE')
           OR has_sequence_privilege('orqentra_validate', c.oid, 'SELECT')
           OR has_sequence_privilege('orqentra_validate', c.oid, 'UPDATE'));

    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_validate holds unexpected sequence privileges: %', unexpected;
    END IF;
END
$$;

COMMIT;

\echo ''
\echo '=== orqentra_validate posture (login must be t, everything else f) ==='
SELECT rolcanlogin, rolsuper, rolbypassrls, rolreplication,
       rolcreatedb, rolcreaterole, rolinherit
FROM pg_roles WHERE rolname = 'orqentra_validate';

\echo ''
\echo '=== column privileges (must be connectors: 4 columns, SELECT only) ==='
SELECT table_name, column_name, privilege_type
FROM information_schema.column_privileges
WHERE grantee = 'orqentra_validate' AND table_schema = 'public'
ORDER BY table_name, column_name, privilege_type;

\echo ''
\echo '=== table privileges (must be empty) ==='
SELECT table_name, privilege_type
FROM information_schema.role_table_grants
WHERE grantee = 'orqentra_validate' AND table_schema = 'public'
ORDER BY table_name, privilege_type;

\echo ''
\echo '=== role memberships (must be empty) ==='
SELECT r.rolname AS member_of
FROM pg_auth_members m
JOIN pg_roles r ON r.oid = m.roleid
WHERE m.member = (SELECT oid FROM pg_roles WHERE rolname = 'orqentra_validate');
