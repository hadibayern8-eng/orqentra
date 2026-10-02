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
-- WHAT THIS ROLE IS FOR (runtime event-type enforcement; F5 posture since
-- H1c-F5). orqentra_validate is the connector-contract READ identity of
-- orqentra-validate: given a verified organization, a connector id and the
-- raw event's fencing generation, it reads that connector's source_system and
-- the IMMUTABLE declaration recorded for exactly that generation, under
-- Row-Level Security on both tables. That is the whole job, so the grant is
-- COLUMN-LEVEL and read only:
--
--   connectors                                      id, organization_id, source_system
--   connector_event_type_declaration_generations    organization_id, connector_id,
--                                                   fence_generation, event_type_definitions
--
-- The E1 grant of connectors.event_type_definitions (the CURRENT declaration)
-- is gone: validate no longer reads it, and re-running this script revokes it.
-- connectors.event_type_fence_generation (the CURRENT generation) is never
-- granted: validate deliberately accepts superseded generations and never
-- compares an event's generation with the current one.
--
-- It is deliberately narrower than orqentra_ingest (table-level SELECT on
-- connectors): credential_ref, configuration, ues_mapping, every other
-- connector column, and the history's hash and timestamps stay unreadable, and
-- a column added to either table later arrives unreadable.
--
-- PREREQUISITE: V042 (the declaration history). Against a database without it
-- (V041 or earlier) this script REFUSES before any privilege changes, so it can
-- never leave a partial authority behind.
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

-- ── PRE-GRANT SCHEMA GUARD: the F5 authority needs V042 ──────────────────────
--
-- The generation-bound read has no meaning without the immutable declaration
-- history. Refused BEFORE any privilege changes, so running this script against
-- V041 cannot strip the old grant and leave validate with nothing - or with
-- half of the new authority.
DO $$
DECLARE
    h regclass := to_regclass('public.connector_event_type_declaration_generations');
    missing text;
BEGIN
    IF h IS NULL THEN
        RAISE EXCEPTION 'Refusing to grant: public.connector_event_type_declaration_generations does not exist. '
                        'Apply V042 (event-type fence persistence) first; this script never creates schema.';
    END IF;

    SELECT string_agg(col, ', ' ORDER BY col) INTO missing
    FROM unnest(ARRAY['organization_id', 'connector_id', 'fence_generation', 'event_type_definitions']) AS col
    WHERE NOT EXISTS (SELECT 1 FROM pg_attribute a
                      WHERE a.attrelid = h AND a.attname = col AND a.attnum > 0 AND NOT a.attisdropped);
    IF missing IS NOT NULL THEN
        RAISE EXCEPTION 'Refusing to grant: the declaration history lacks column(s): %', missing;
    END IF;

    IF NOT EXISTS (SELECT 1 FROM pg_attribute a
                   WHERE a.attrelid = 'public.connectors'::regclass AND a.attname = 'event_type_fence_generation'
                     AND a.attnum > 0 AND NOT a.attisdropped) THEN
        RAISE EXCEPTION 'Refusing to grant: connectors.event_type_fence_generation does not exist. Apply V042 first.';
    END IF;

    IF NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = h) THEN
        RAISE EXCEPTION 'Refusing to grant: the declaration history does not ENABLE and FORCE row level security.';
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

-- ── Approved privilege matrix — SEVEN COLUMNS OF TWO TABLES, READ ONLY ───────
--
-- connectors: the key (id, organization_id) and the authoritative
-- source_system. organization_id is also the column the tenant_isolation policy
-- reads.
GRANT SELECT (id, organization_id, source_system)
    ON TABLE public.connectors TO orqentra_validate;

-- The declaration history: the key of one generation (organization_id,
-- connector_id, fence_generation) and that generation's declaration. Both
-- tables carry ENABLE + FORCE ROW LEVEL SECURITY: these grants decide which
-- COLUMNS the role may read, the tenant policies decide which ROWS.
GRANT SELECT (organization_id, connector_id, fence_generation, event_type_definitions)
    ON TABLE public.connector_event_type_declaration_generations TO orqentra_validate;

-- ── Deliberately NOT granted ─────────────────────────────────────────────────
--   table-level SELECT        would expose every current and future column.
--   connectors.event_type_definitions
--                             the CURRENT declaration (the E1 grant). F5 reads
--                             the generation's history row instead.
--   connectors.event_type_fence_generation
--                             the CURRENT generation. A superseded generation is
--                             valid for an already-accepted event; validate never
--                             compares the two.
--   other connectors columns  credential_ref, configuration, ues_mapping and the
--                             rest: the contract read never needs them.
--   history declaration_sha256, opened_at, superseded_at
--                             evidence and chronology; no decision reads them.
--   write access              no INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES
--                             or TRIGGER on either table. The enforcement record
--                             is the pipeline DLQ plus closed logs, never a
--                             database write; the history is written only by
--                             V042's triggers.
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
    -- relation -> its EXACT approved readable columns. Nothing else, anywhere in public.
    matrix      CONSTANT jsonb := jsonb_build_object(
                    'connectors', ARRAY['id', 'organization_id', 'source_system'],
                    'connector_event_type_declaration_generations',
                        ARRAY['organization_id', 'connector_id', 'fence_generation', 'event_type_definitions']);
    rel         text;
    approved    text[];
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

    FOR rel IN SELECT jsonb_object_keys(matrix) LOOP
        approved := ARRAY(SELECT jsonb_array_elements_text(matrix -> rel));

        -- No TABLE-level privilege of any kind.
        IF has_table_privilege('orqentra_validate', 'public.' || rel, 'SELECT')
           OR has_table_privilege('orqentra_validate', 'public.' || rel, 'INSERT')
           OR has_table_privilege('orqentra_validate', 'public.' || rel, 'UPDATE')
           OR has_table_privilege('orqentra_validate', 'public.' || rel, 'DELETE')
           OR has_table_privilege('orqentra_validate', 'public.' || rel, 'TRUNCATE')
           OR has_table_privilege('orqentra_validate', 'public.' || rel, 'REFERENCES')
           OR has_table_privilege('orqentra_validate', 'public.' || rel, 'TRIGGER') THEN
            RAISE EXCEPTION 'orqentra_validate must hold no table-level privilege on public.%.', rel;
        END IF;

        -- Every approved column exists and is readable.
        SELECT string_agg(col, ', ' ORDER BY col) INTO unexpected
        FROM unnest(approved) AS col
        WHERE NOT EXISTS (SELECT 1 FROM pg_attribute a
                          WHERE a.attrelid = ('public.' || rel)::regclass
                            AND a.attname = col AND a.attnum > 0 AND NOT a.attisdropped)
           OR NOT has_column_privilege('orqentra_validate', 'public.' || rel, col, 'SELECT');

        IF unexpected IS NOT NULL THEN
            RAISE EXCEPTION 'orqentra_validate must hold SELECT on % columns: %', rel, unexpected;
        END IF;

        -- EXACTLY those columns are readable, and no column is writable or referenceable.
        SELECT string_agg(a.attname, ', ' ORDER BY a.attname) INTO unexpected
        FROM pg_attribute a
        WHERE a.attrelid = ('public.' || rel)::regclass
          AND a.attnum > 0 AND NOT a.attisdropped
          AND ((a.attname <> ALL (approved)
                AND has_column_privilege('orqentra_validate', 'public.' || rel, a.attname, 'SELECT'))
               OR has_column_privilege('orqentra_validate', 'public.' || rel, a.attname, 'INSERT')
               OR has_column_privilege('orqentra_validate', 'public.' || rel, a.attname, 'UPDATE')
               OR has_column_privilege('orqentra_validate', 'public.' || rel, a.attname, 'REFERENCES'));

        IF unexpected IS NOT NULL THEN
            RAISE EXCEPTION 'orqentra_validate holds unexpected % column privileges: %', rel, unexpected;
        END IF;

        -- The ROW boundary the column grant relies on.
        IF NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = ('public.' || rel)::regclass) THEN
            RAISE EXCEPTION 'public.% must ENABLE and FORCE row level security.', rel;
        END IF;
    END LOOP;

    -- Effective privilege on every other relation in public, at table OR column level.
    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public'
      AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
      AND NOT (matrix ? c.relname::text)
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
\echo '=== column privileges (must be connectors: 3 columns + declaration history: 4 columns, SELECT only) ==='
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
