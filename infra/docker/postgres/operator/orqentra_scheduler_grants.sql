-- =============================================================================
-- OPERATOR SCRIPT — least-privilege grants for the orqentra_scheduler role
-- (Connector Scheduler Identity, SI-1)
-- =============================================================================
--
-- THIS IS NOT A FLYWAY MIGRATION AND IT NEVER RUNS AUTOMATICALLY. Role-scoped privileges are applied out-of-band by
-- a privileged operator, never by Flyway (migrations/postgresql/README.md).
--
-- Run it AFTER the bootstrap and AFTER V043:
--
--     psql -U <owner> -d <database> -v ON_ERROR_STOP=1 -f orqentra_scheduler_grants.sql
--
-- THE APPROVED MATRIX — and nothing else:
--
--     CONNECT on the target database
--     USAGE (not CREATE) on schema public
--     SELECT on public.connectors (id, organization_id, source_system, enabled)     column grant only
--
-- Every other connector column (configuration, credential_ref, the event-type declaration and its fence generation,
-- health, verification, pending-mutation and timestamp columns), table-level SELECT, every write, every sequence and
-- every other relation stay DENIED. The role's fleet ROW visibility comes from V043's role-scoped SELECT policy; this
-- script decides its COLUMNS.
--
-- PRECONDITIONS (all refused, nothing changed): the role exists with the exact posture (LOGIN NOSUPERUSER
-- NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT), has no membership in either direction and owns
-- nothing; public.connectors ENABLEs and FORCEs row level security; it carries exactly the V016 tenant_isolation
-- policy and V043's orqentra_scheduler_fleet_select policy in their exact shapes. This script never creates or
-- alters a role, a policy or a table.
--
-- IDEMPOTENT AND NORMALIZING: it revokes the role's table, column and sequence privileges in public first, then grants
-- back exactly the matrix, so re-running it also removes privilege drift. It never touches another role's grants and
-- never sets, reads or prints a password. One transaction: a refusal changes nothing.
-- =============================================================================

\set ON_ERROR_STOP on

BEGIN;

-- ── 1. The role ──────────────────────────────────────────────────────────────
DO $$
DECLARE
    r pg_roles%ROWTYPE;
BEGIN
    SELECT * INTO r FROM pg_roles WHERE rolname = 'orqentra_scheduler';
    IF NOT FOUND THEN
        RAISE EXCEPTION
            'Role orqentra_scheduler does not exist. Run infra/docker/postgres/operator/orqentra_scheduler_bootstrap.sql '
            'first. This script never creates roles.';
    END IF;
    IF NOT r.rolcanlogin THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_scheduler violates LOGIN.';
    END IF;
    IF r.rolsuper THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_scheduler violates NOSUPERUSER.';
    END IF;
    IF r.rolbypassrls THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_scheduler violates NOBYPASSRLS.';
    END IF;
    IF r.rolreplication THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_scheduler violates NOREPLICATION.';
    END IF;
    IF r.rolcreatedb THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_scheduler violates NOCREATEDB.';
    END IF;
    IF r.rolcreaterole THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_scheduler violates NOCREATEROLE.';
    END IF;
    IF r.rolinherit THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_scheduler violates NOINHERIT.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
        RAISE EXCEPTION
            'Refusing to grant: orqentra_scheduler has a role membership (as member or as granted role). '
            'Membership can preserve or lend effective privileges across REVOKE ALL.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_database WHERE datdba = r.oid)
       OR EXISTS (SELECT 1 FROM pg_namespace WHERE nspowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_class WHERE relowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_type WHERE typowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_proc WHERE proowner = r.oid) THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_scheduler owns an object in the target database.';
    END IF;
END
$$;

-- ── 2. The row-level-security topology V043 established ──────────────────────
DO $$
DECLARE
    c regclass := to_regclass('public.connectors');
BEGIN
    IF c IS NULL THEN
        RAISE EXCEPTION 'Refusing to grant: public.connectors does not exist. This script never creates schema.';
    END IF;
    IF NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = c) THEN
        RAISE EXCEPTION 'Refusing to grant: public.connectors does not ENABLE and FORCE row level security.';
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_policy p
         WHERE p.polrelid = c
           AND p.polname = 'orqentra_scheduler_fleet_select'
           AND p.polcmd = 'r'
           AND p.polpermissive
           AND p.polroles = ARRAY[(SELECT oid FROM pg_roles WHERE rolname = 'orqentra_scheduler')]
           AND pg_get_expr(p.polqual, p.polrelid) = 'true'
           AND p.polwithcheck IS NULL) THEN
        RAISE EXCEPTION 'Refusing to grant: the V043 policy orqentra_scheduler_fleet_select is absent or not in its exact '
                        'shape (PERMISSIVE, FOR SELECT, TO orqentra_scheduler only, USING (true)). Apply V043 first.';
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM pg_policy p
         WHERE p.polrelid = c
           AND p.polname = 'tenant_isolation'
           AND p.polcmd = '*'
           AND p.polpermissive
           AND p.polroles = ARRAY[0::oid]
           AND pg_get_expr(p.polqual, p.polrelid)
               = '(organization_id = (NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text))::uuid)'
           AND pg_get_expr(p.polwithcheck, p.polrelid)
               = '(organization_id = (NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text))::uuid)') THEN
        RAISE EXCEPTION 'Refusing to grant: the V016 tenant_isolation policy on public.connectors is absent or changed.';
    END IF;
    IF (SELECT count(*) FROM pg_policy WHERE polrelid = c) <> 2 THEN
        RAISE EXCEPTION 'Refusing to grant: public.connectors carries a policy other than tenant_isolation and '
                        'orqentra_scheduler_fleet_select.';
    END IF;
END
$$;

-- ── 3. Normalize, then grant exactly the matrix ──────────────────────────────
DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO orqentra_scheduler', current_database());
END
$$;

GRANT USAGE  ON SCHEMA public TO orqentra_scheduler;
REVOKE CREATE ON SCHEMA public FROM orqentra_scheduler;

-- Revoking a table privilege also revokes the matching column privileges on every column.
REVOKE ALL PRIVILEGES ON ALL TABLES    IN SCHEMA public FROM orqentra_scheduler;
REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM orqentra_scheduler;
REVOKE ALL PRIVILEGES ON ALL FUNCTIONS IN SCHEMA public FROM orqentra_scheduler;

GRANT SELECT (id, organization_id, source_system, enabled)
    ON TABLE public.connectors TO orqentra_scheduler;

-- ── 4. Post-grant verification ───────────────────────────────────────────────
DO $$
DECLARE
    r           pg_roles%ROWTYPE;
    approved    CONSTANT text[] := ARRAY['enabled', 'id', 'organization_id', 'source_system'];
    unexpected  text;
BEGIN
    SELECT * INTO r FROM pg_roles WHERE rolname = 'orqentra_scheduler';
    IF NOT (r.rolcanlogin
            AND NOT r.rolsuper AND NOT r.rolbypassrls AND NOT r.rolreplication
            AND NOT r.rolcreatedb AND NOT r.rolcreaterole AND NOT r.rolinherit) THEN
        RAISE EXCEPTION 'Post-grant posture check failed for orqentra_scheduler.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
        RAISE EXCEPTION 'orqentra_scheduler must have no role membership.';
    END IF;
    IF NOT has_database_privilege('orqentra_scheduler', current_database(), 'CONNECT') THEN
        RAISE EXCEPTION 'orqentra_scheduler must hold CONNECT on the target database.';
    END IF;
    IF NOT has_schema_privilege('orqentra_scheduler', 'public', 'USAGE') THEN
        RAISE EXCEPTION 'orqentra_scheduler must hold USAGE on schema public.';
    END IF;
    IF has_schema_privilege('orqentra_scheduler', 'public', 'CREATE') THEN
        RAISE EXCEPTION 'orqentra_scheduler must not hold CREATE on schema public.';
    END IF;

    IF has_table_privilege('orqentra_scheduler', 'public.connectors', 'SELECT')
       OR has_table_privilege('orqentra_scheduler', 'public.connectors', 'INSERT')
       OR has_table_privilege('orqentra_scheduler', 'public.connectors', 'UPDATE')
       OR has_table_privilege('orqentra_scheduler', 'public.connectors', 'DELETE')
       OR has_table_privilege('orqentra_scheduler', 'public.connectors', 'TRUNCATE')
       OR has_table_privilege('orqentra_scheduler', 'public.connectors', 'REFERENCES')
       OR has_table_privilege('orqentra_scheduler', 'public.connectors', 'TRIGGER') THEN
        RAISE EXCEPTION 'orqentra_scheduler must hold no table-level privilege on public.connectors.';
    END IF;

    SELECT string_agg(col, ', ' ORDER BY col) INTO unexpected
    FROM unnest(approved) AS col
    WHERE NOT EXISTS (SELECT 1 FROM pg_attribute a
                      WHERE a.attrelid = 'public.connectors'::regclass
                        AND a.attname = col AND a.attnum > 0 AND NOT a.attisdropped)
       OR NOT has_column_privilege('orqentra_scheduler', 'public.connectors', col, 'SELECT');
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_scheduler must hold SELECT on connectors columns: %', unexpected;
    END IF;

    SELECT string_agg(a.attname, ', ' ORDER BY a.attname) INTO unexpected
    FROM pg_attribute a
    WHERE a.attrelid = 'public.connectors'::regclass
      AND a.attnum > 0 AND NOT a.attisdropped
      AND ((a.attname <> ALL (approved)
            AND has_column_privilege('orqentra_scheduler', 'public.connectors', a.attname, 'SELECT'))
           OR has_column_privilege('orqentra_scheduler', 'public.connectors', a.attname, 'INSERT')
           OR has_column_privilege('orqentra_scheduler', 'public.connectors', a.attname, 'UPDATE')
           OR has_column_privilege('orqentra_scheduler', 'public.connectors', a.attname, 'REFERENCES'));
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_scheduler holds unexpected connectors column privileges: %', unexpected;
    END IF;

    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public'
      AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
      AND c.relname <> 'connectors'
      AND (has_any_column_privilege('orqentra_scheduler', c.oid, 'SELECT')
           OR has_any_column_privilege('orqentra_scheduler', c.oid, 'INSERT')
           OR has_any_column_privilege('orqentra_scheduler', c.oid, 'UPDATE')
           OR has_any_column_privilege('orqentra_scheduler', c.oid, 'REFERENCES')
           OR has_table_privilege('orqentra_scheduler', c.oid, 'DELETE')
           OR has_table_privilege('orqentra_scheduler', c.oid, 'TRUNCATE')
           OR has_table_privilege('orqentra_scheduler', c.oid, 'TRIGGER'));
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_scheduler holds unexpected table privileges: %', unexpected;
    END IF;

    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public'
      AND c.relkind = 'S'
      AND (has_sequence_privilege('orqentra_scheduler', c.oid, 'USAGE')
           OR has_sequence_privilege('orqentra_scheduler', c.oid, 'SELECT')
           OR has_sequence_privilege('orqentra_scheduler', c.oid, 'UPDATE'));
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_scheduler holds unexpected sequence privileges: %', unexpected;
    END IF;
END
$$;

COMMIT;

\echo ''
\echo '=== orqentra_scheduler posture (login must be t, everything else f) ==='
SELECT rolcanlogin, rolsuper, rolbypassrls, rolreplication,
       rolcreatedb, rolcreaterole, rolinherit
FROM pg_roles WHERE rolname = 'orqentra_scheduler';

\echo ''
\echo '=== column privileges (must be connectors: id, organization_id, source_system, enabled — SELECT only) ==='
SELECT table_name, column_name, privilege_type
FROM information_schema.column_privileges
WHERE grantee = 'orqentra_scheduler' AND table_schema = 'public'
ORDER BY table_name, column_name, privilege_type;

\echo ''
\echo '=== table privileges (must be empty) ==='
SELECT table_name, privilege_type
FROM information_schema.role_table_grants
WHERE grantee = 'orqentra_scheduler' AND table_schema = 'public'
ORDER BY table_name, privilege_type;
