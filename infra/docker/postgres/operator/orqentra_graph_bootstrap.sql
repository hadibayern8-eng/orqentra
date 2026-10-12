-- =====================================================================================================
-- OPERATOR SCRIPT — bootstrap of the AGE graph runtime roles (Build Order Step 12, S12-G2)
-- =====================================================================================================
--
-- Run as the bootstrap / migration identity (a superuser), AFTER `CREATE EXTENSION age`:
--     psql -U <owner> -d <database> -v ON_ERROR_STOP=1 -f orqentra_graph_bootstrap.sql
--
-- ROLES (fixed literal names; roles are cluster-wide):
--     orqentra_graph_writer      LOGIN   the future orqentra-graph writer runtime
--     orqentra_graph_reader      LOGIN   the future enrich / correlate traversal runtime
--     orqentra_graph_write_exec  NOLOGIN owns the SECURITY DEFINER writer wrappers in orq_graph
--     orqentra_graph_read_exec   NOLOGIN owns the SECURITY DEFINER reader wrappers in orq_graph
-- Every role: NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership in either
-- direction. The two runtime roles own nothing; the two executor roles own ONLY functions in schema orq_graph (never a
-- table, schema, type, database or graph backing table). No password is set or read here (scripts/graph-db-credential.ps1
-- owns the runtime credentials).
--
-- ORDER:
--     1. CREATE EXTENSION age                       (bootstrap / migration authority)
--     2. this script                                creates / asserts the four roles
--     3. infra/docker/postgres/graph/orqentra_graph_runtime.sql   the orq_graph wrapper schema
--     4. orqentra_graph_grants.sql                  the exact privilege surface + verification
--     5. per organization: the namespace provisioner (packages/shared-graph AgeNamespaceProvisioner)
--
-- Drift is REFUSED, never repaired (the one normalized drift is INHERIT -> NOINHERIT, which only removes privilege).
-- Idempotent; one transaction; a refusal changes nothing.
-- =====================================================================================================

BEGIN;

DO $$
DECLARE
    spec record;
    r pg_roles%ROWTYPE;
BEGIN
    FOR spec IN SELECT * FROM (VALUES
        ('orqentra_graph_writer', true),
        ('orqentra_graph_reader', true),
        ('orqentra_graph_write_exec', false),
        ('orqentra_graph_read_exec', false)) AS s(name, login)
    LOOP
        SELECT * INTO r FROM pg_catalog.pg_roles WHERE rolname = spec.name;
        IF NOT FOUND THEN
            IF spec.login THEN
                EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT', spec.name);
            ELSE
                EXECUTE format('CREATE ROLE %I NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT', spec.name);
            END IF;
            CONTINUE;
        END IF;
        IF r.rolcanlogin <> spec.login THEN RAISE EXCEPTION '% has the wrong LOGIN attribute: refusing.', spec.name; END IF;
        IF r.rolsuper       THEN RAISE EXCEPTION '% is SUPERUSER: refusing.', spec.name; END IF;
        IF r.rolbypassrls   THEN RAISE EXCEPTION '% has BYPASSRLS: refusing.', spec.name; END IF;
        IF r.rolcreatedb    THEN RAISE EXCEPTION '% has CREATEDB: refusing.', spec.name; END IF;
        IF r.rolcreaterole  THEN RAISE EXCEPTION '% has CREATEROLE: refusing.', spec.name; END IF;
        IF r.rolreplication THEN RAISE EXCEPTION '% has REPLICATION: refusing.', spec.name; END IF;
        IF EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
            RAISE EXCEPTION '% has a role membership: refusing.', spec.name;
        END IF;
        IF EXISTS (SELECT 1 FROM pg_catalog.pg_class     WHERE relowner = r.oid)
           OR EXISTS (SELECT 1 FROM pg_catalog.pg_namespace WHERE nspowner = r.oid)
           OR EXISTS (SELECT 1 FROM pg_catalog.pg_database  WHERE datdba   = r.oid)
           OR EXISTS (SELECT 1 FROM pg_catalog.pg_type      WHERE typowner = r.oid)
           OR EXISTS (SELECT 1 FROM pg_catalog.pg_proc p JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
                       WHERE p.proowner = r.oid AND (spec.login OR n.nspname <> 'orq_graph')) THEN
            RAISE EXCEPTION '% owns an object it may not own: refusing.', spec.name;
        END IF;
        IF r.rolinherit THEN
            EXECUTE format('ALTER ROLE %I NOINHERIT', spec.name);
        END IF;
    END LOOP;
END
$$;

-- Final posture assertion.
DO $$
DECLARE
    bad int;
BEGIN
    SELECT count(*) INTO bad FROM pg_catalog.pg_roles r
     WHERE r.rolname IN ('orqentra_graph_writer', 'orqentra_graph_reader', 'orqentra_graph_write_exec', 'orqentra_graph_read_exec')
       AND (r.rolsuper OR r.rolbypassrls OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolinherit
            OR r.rolcanlogin <> (r.rolname IN ('orqentra_graph_writer', 'orqentra_graph_reader'))
            OR EXISTS (SELECT 1 FROM pg_catalog.pg_auth_members m WHERE m.member = r.oid OR m.roleid = r.oid));
    IF bad > 0 OR (SELECT count(*) FROM pg_catalog.pg_roles WHERE rolname IN
        ('orqentra_graph_writer', 'orqentra_graph_reader', 'orqentra_graph_write_exec', 'orqentra_graph_read_exec')) <> 4 THEN
        RAISE EXCEPTION 'graph roles do not have the exact bootstrap posture.';
    END IF;
END
$$;

COMMIT;
