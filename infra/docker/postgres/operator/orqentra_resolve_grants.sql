-- =============================================================================
-- OPERATOR SCRIPT — least-privilege grants for the orqentra_resolve role
-- (Build Order Step 13, S13-2; graph-route read added by Build Order Step 12, S12-G3)
-- =============================================================================
--
-- THIS IS NOT A FLYWAY MIGRATION AND IT NEVER RUNS AUTOMATICALLY. Role-scoped privileges are applied out-of-band by
-- a privileged operator, never by Flyway (migrations/postgresql/README.md).
--
-- Run it AFTER the bootstrap and AFTER V045 (which needs V044):
--
--     psql -U <owner> -d <database> -v ON_ERROR_STOP=1 -f orqentra_resolve_grants.sql
--
-- THE APPROVED MATRIX — and nothing else:
--
--     CONNECT on the target database
--     USAGE (not CREATE) on schema public
--     the column privileges in the RESOLVER COLUMN MATRIX block below (SELECT / INSERT / UPDATE on named columns of
--     entity_canonical, entity_aliases and entity_merge_proposals; SELECT on organization_id, effective_engine and
--     routing_state of organization_graph_routing), as COLUMN grants — never table-level
--
-- THE GRAPH ROUTE (S12-G3, V045) IS READ-ONLY: SELECT on exactly the three columns the resolver needs to emit
-- routing_config.graph_engine. Never target / previous engine, retention, revision, the Neo4j endpoint or the Vault
-- credential reference; never INSERT, UPDATE or DELETE — route mutation belongs to the future provisioning path.
--
-- In particular: UPDATE is exactly entity_aliases (subject_evidence_digest) and entity_merge_proposals (status,
-- superseded_at, superseded_reason) — V044's transition guard limits the latter to pending → superseded
-- (evidence_changed). No reviewed_by / reviewed_at, no approval or rejection, no DELETE, TRUNCATE, REFERENCES or
-- TRIGGER, no sequence, no function, no other table, no schema CREATE.
--
-- PRECONDITIONS (all refused, nothing changed): the role exists with the exact posture (LOGIN NOSUPERUSER
-- NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT), has no membership in either direction and owns
-- nothing; V044 and V045 are applied (every matrix column exists and the transition guard trigger is present,
-- SECURITY INVOKER); each entity table and organization_graph_routing ENABLEs and FORCEs row level security and
-- carries exactly the V016-form tenant_isolation policy. This script never creates or alters a role, a policy, a function or a table.
--
-- IDEMPOTENT AND NORMALIZING: it revokes the role's table, column, sequence and function privileges in public first,
-- then grants back exactly the matrix, so re-running it also removes privilege drift. It never touches another
-- role's grants and never sets, reads or prints a password. One transaction: a refusal changes nothing.
-- =============================================================================

\set ON_ERROR_STOP on

BEGIN;

CREATE TEMP TABLE resolve_matrix ON COMMIT DROP AS
SELECT tbl, col, priv FROM
-- BEGIN RESOLVER COLUMN MATRIX
-- orqentra_resolve_bootstrap.sql and orqentra_resolve_grants.sql carry this block byte-for-byte; a permanent test
-- compares the two copies. (table, column, privilege) — and nothing else.
(VALUES
    ('entity_canonical', 'id', 'SELECT'),
    ('entity_canonical', 'organization_id', 'SELECT'),
    ('entity_canonical', 'name', 'SELECT'),
    ('entity_canonical', 'name_key', 'SELECT'),
    ('entity_canonical', 'type', 'SELECT'),
    ('entity_canonical', 'status', 'SELECT'),
    ('entity_canonical', 'merged_into_id', 'SELECT'),
    ('entity_canonical', 'id', 'INSERT'),
    ('entity_canonical', 'organization_id', 'INSERT'),
    ('entity_canonical', 'name', 'INSERT'),
    ('entity_canonical', 'name_key', 'INSERT'),
    ('entity_canonical', 'type', 'INSERT'),
    ('entity_aliases', 'id', 'SELECT'),
    ('entity_aliases', 'canonical_id', 'SELECT'),
    ('entity_aliases', 'organization_id', 'SELECT'),
    ('entity_aliases', 'connector_id', 'SELECT'),
    ('entity_aliases', 'source_model', 'SELECT'),
    ('entity_aliases', 'source_id', 'SELECT'),
    ('entity_aliases', 'subject_evidence_digest', 'SELECT'),
    ('entity_aliases', 'id', 'INSERT'),
    ('entity_aliases', 'canonical_id', 'INSERT'),
    ('entity_aliases', 'founding_canonical_id', 'INSERT'),
    ('entity_aliases', 'organization_id', 'INSERT'),
    ('entity_aliases', 'connector_id', 'INSERT'),
    ('entity_aliases', 'source_system', 'INSERT'),
    ('entity_aliases', 'source_model', 'INSERT'),
    ('entity_aliases', 'source_id', 'INSERT'),
    ('entity_aliases', 'confidence_score', 'INSERT'),
    ('entity_aliases', 'link_method', 'INSERT'),
    ('entity_aliases', 'subject_evidence_digest', 'INSERT'),
    ('entity_aliases', 'subject_evidence_digest', 'UPDATE'),
    ('entity_merge_proposals', 'id', 'SELECT'),
    ('entity_merge_proposals', 'organization_id', 'SELECT'),
    ('entity_merge_proposals', 'source_entity_id', 'SELECT'),
    ('entity_merge_proposals', 'target_entity_id', 'SELECT'),
    ('entity_merge_proposals', 'subject_alias_id', 'SELECT'),
    ('entity_merge_proposals', 'evidence_fingerprint', 'SELECT'),
    ('entity_merge_proposals', 'status', 'SELECT'),
    ('entity_merge_proposals', 'organization_id', 'INSERT'),
    ('entity_merge_proposals', 'source_entity_id', 'INSERT'),
    ('entity_merge_proposals', 'target_entity_id', 'INSERT'),
    ('entity_merge_proposals', 'subject_alias_id', 'INSERT'),
    ('entity_merge_proposals', 'confidence_score', 'INSERT'),
    ('entity_merge_proposals', 'proposed_by', 'INSERT'),
    ('entity_merge_proposals', 'evidence_type', 'INSERT'),
    ('entity_merge_proposals', 'evidence_fingerprint', 'INSERT'),
    ('entity_merge_proposals', 'origin', 'INSERT'),
    ('entity_merge_proposals', 'status', 'UPDATE'),
    ('entity_merge_proposals', 'superseded_at', 'UPDATE'),
    ('entity_merge_proposals', 'superseded_reason', 'UPDATE'),
    ('organization_graph_routing', 'organization_id', 'SELECT'),
    ('organization_graph_routing', 'effective_engine', 'SELECT'),
    ('organization_graph_routing', 'routing_state', 'SELECT')
) AS matrix (tbl, col, priv)
-- END RESOLVER COLUMN MATRIX
;

-- ── 1. The role ──────────────────────────────────────────────────────────────
DO $$
DECLARE
    r pg_roles%ROWTYPE;
BEGIN
    SELECT * INTO r FROM pg_roles WHERE rolname = 'orqentra_resolve';
    IF NOT FOUND THEN
        RAISE EXCEPTION
            'Role orqentra_resolve does not exist. Run infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql '
            'first. This script never creates roles.';
    END IF;
    IF NOT r.rolcanlogin  THEN RAISE EXCEPTION 'Refusing to grant: orqentra_resolve violates LOGIN.'; END IF;
    IF r.rolsuper         THEN RAISE EXCEPTION 'Refusing to grant: orqentra_resolve violates NOSUPERUSER.'; END IF;
    IF r.rolbypassrls     THEN RAISE EXCEPTION 'Refusing to grant: orqentra_resolve violates NOBYPASSRLS.'; END IF;
    IF r.rolreplication   THEN RAISE EXCEPTION 'Refusing to grant: orqentra_resolve violates NOREPLICATION.'; END IF;
    IF r.rolcreatedb      THEN RAISE EXCEPTION 'Refusing to grant: orqentra_resolve violates NOCREATEDB.'; END IF;
    IF r.rolcreaterole    THEN RAISE EXCEPTION 'Refusing to grant: orqentra_resolve violates NOCREATEROLE.'; END IF;
    IF r.rolinherit       THEN RAISE EXCEPTION 'Refusing to grant: orqentra_resolve violates NOINHERIT.'; END IF;
    IF EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
        RAISE EXCEPTION
            'Refusing to grant: orqentra_resolve has a role membership (as member or as granted role). '
            'Membership can preserve or lend effective privileges across REVOKE ALL.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_database WHERE datdba = r.oid)
       OR EXISTS (SELECT 1 FROM pg_namespace WHERE nspowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_class WHERE relowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_type WHERE typowner = r.oid)
       OR EXISTS (SELECT 1 FROM pg_proc WHERE proowner = r.oid) THEN
        RAISE EXCEPTION 'Refusing to grant: orqentra_resolve owns an object in the target database.';
    END IF;
END
$$;

-- ── 2. The V044 / V045 schema and the row-level-security topology ────────────
DO $$
DECLARE
    t        text;
    c        regclass;
    missing  text;
    tenant   CONSTANT text :=
        '(organization_id = (NULLIF(current_setting(''app.current_organization_id''::text, true), ''''::text))::uuid)';
BEGIN
    SELECT string_agg(m.tbl || '.' || m.col, ', ' ORDER BY m.tbl, m.col) INTO missing
      FROM (SELECT DISTINCT tbl, col FROM resolve_matrix) m
     WHERE NOT EXISTS (SELECT 1 FROM pg_attribute a
                        WHERE a.attrelid = to_regclass('public.' || m.tbl)
                          AND a.attname = m.col AND a.attnum > 0 AND NOT a.attisdropped);
    IF missing IS NOT NULL THEN
        RAISE EXCEPTION 'Refusing to grant: V044 / V045 are not applied (missing columns: %). Apply them first.', missing;
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_trigger tg JOIN pg_proc p ON p.oid = tg.tgfoid
         WHERE tg.tgrelid = 'public.entity_merge_proposals'::regclass
           AND tg.tgname = 'entity_merge_proposal_guard_transition' AND NOT tg.tgisinternal
           AND p.proname = 'entity_merge_proposal_guard_transition' AND NOT p.prosecdef) THEN
        RAISE EXCEPTION 'Refusing to grant: the V044 transition guard is absent or is not SECURITY INVOKER.';
    END IF;

    FOREACH t IN ARRAY ARRAY['entity_canonical', 'entity_aliases', 'entity_merge_proposals',
                             'organization_graph_routing'] LOOP
        c := to_regclass('public.' || t);
        IF NOT (SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = c) THEN
            RAISE EXCEPTION 'Refusing to grant: public.% does not ENABLE and FORCE row level security.', t;
        END IF;
        IF (SELECT count(*) FROM pg_policy WHERE polrelid = c) <> 1
           OR NOT EXISTS (
                SELECT 1 FROM pg_policy p
                 WHERE p.polrelid = c AND p.polname = 'tenant_isolation' AND p.polcmd = '*' AND p.polpermissive
                   AND p.polroles = ARRAY[0::oid]
                   AND pg_get_expr(p.polqual, p.polrelid) = tenant
                   AND pg_get_expr(p.polwithcheck, p.polrelid) = tenant) THEN
            RAISE EXCEPTION 'Refusing to grant: public.% must carry exactly the V016 tenant_isolation policy.', t;
        END IF;
    END LOOP;
END
$$;

-- ── 3. Normalize, then grant exactly the matrix ──────────────────────────────
DO $$
BEGIN
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO orqentra_resolve', current_database());
END
$$;

GRANT USAGE  ON SCHEMA public TO orqentra_resolve;
REVOKE CREATE ON SCHEMA public FROM orqentra_resolve;

-- Revoking a table privilege also revokes the matching column privileges on every column.
REVOKE ALL PRIVILEGES ON ALL TABLES    IN SCHEMA public FROM orqentra_resolve;
REVOKE ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public FROM orqentra_resolve;
REVOKE ALL PRIVILEGES ON ALL FUNCTIONS IN SCHEMA public FROM orqentra_resolve;

GRANT SELECT (id, organization_id, name, name_key, type, status, merged_into_id)
    ON TABLE public.entity_canonical TO orqentra_resolve;
GRANT INSERT (id, organization_id, name, name_key, type)
    ON TABLE public.entity_canonical TO orqentra_resolve;

GRANT SELECT (id, canonical_id, organization_id, connector_id, source_model, source_id, subject_evidence_digest)
    ON TABLE public.entity_aliases TO orqentra_resolve;
GRANT INSERT (id, canonical_id, founding_canonical_id, organization_id, connector_id, source_system, source_model,
              source_id, confidence_score, link_method, subject_evidence_digest)
    ON TABLE public.entity_aliases TO orqentra_resolve;
GRANT UPDATE (subject_evidence_digest)
    ON TABLE public.entity_aliases TO orqentra_resolve;

GRANT SELECT (id, organization_id, source_entity_id, target_entity_id, subject_alias_id, evidence_fingerprint, status)
    ON TABLE public.entity_merge_proposals TO orqentra_resolve;
GRANT INSERT (organization_id, source_entity_id, target_entity_id, subject_alias_id, confidence_score, proposed_by,
              evidence_type, evidence_fingerprint, origin)
    ON TABLE public.entity_merge_proposals TO orqentra_resolve;
GRANT UPDATE (status, superseded_at, superseded_reason)
    ON TABLE public.entity_merge_proposals TO orqentra_resolve;

GRANT SELECT (organization_id, effective_engine, routing_state)
    ON TABLE public.organization_graph_routing TO orqentra_resolve;

-- ── 4. Post-grant verification ───────────────────────────────────────────────
DO $$
DECLARE
    r           pg_roles%ROWTYPE;
    unexpected  text;
BEGIN
    SELECT * INTO r FROM pg_roles WHERE rolname = 'orqentra_resolve';
    IF NOT (r.rolcanlogin
            AND NOT r.rolsuper AND NOT r.rolbypassrls AND NOT r.rolreplication
            AND NOT r.rolcreatedb AND NOT r.rolcreaterole AND NOT r.rolinherit) THEN
        RAISE EXCEPTION 'Post-grant posture check failed for orqentra_resolve.';
    END IF;
    IF EXISTS (SELECT 1 FROM pg_auth_members WHERE member = r.oid OR roleid = r.oid) THEN
        RAISE EXCEPTION 'orqentra_resolve must have no role membership.';
    END IF;
    IF NOT has_database_privilege('orqentra_resolve', current_database(), 'CONNECT') THEN
        RAISE EXCEPTION 'orqentra_resolve must hold CONNECT on the target database.';
    END IF;
    IF NOT has_schema_privilege('orqentra_resolve', 'public', 'USAGE') THEN
        RAISE EXCEPTION 'orqentra_resolve must hold USAGE on schema public.';
    END IF;
    IF has_schema_privilege('orqentra_resolve', 'public', 'CREATE') THEN
        RAISE EXCEPTION 'orqentra_resolve must not hold CREATE on schema public.';
    END IF;

    -- No table-level privilege anywhere: the matrix is column grants only.
    SELECT string_agg(c.relname || ':' || a.privilege_type, ', ' ORDER BY c.relname, a.privilege_type) INTO unexpected
      FROM pg_class c, LATERAL aclexplode(c.relacl) a
     WHERE a.grantee = r.oid;
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_resolve must hold no table-level privilege (found: %).', unexpected;
    END IF;

    -- The explicit column grants equal the matrix, in both directions.
    SELECT string_agg(x, ', ' ORDER BY x) INTO unexpected FROM (
        SELECT c.relname || '.' || att.attname || ':' || a.privilege_type AS x
          FROM pg_attribute att JOIN pg_class c ON c.oid = att.attrelid, LATERAL aclexplode(att.attacl) a
         WHERE a.grantee = r.oid
        EXCEPT
        SELECT tbl || '.' || col || ':' || priv FROM resolve_matrix) s;
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_resolve holds column privileges outside the matrix: %', unexpected;
    END IF;
    SELECT string_agg(x, ', ' ORDER BY x) INTO unexpected FROM (
        SELECT tbl || '.' || col || ':' || priv AS x FROM resolve_matrix
        EXCEPT
        SELECT c.relname || '.' || att.attname || ':' || a.privilege_type
          FROM pg_attribute att JOIN pg_class c ON c.oid = att.attrelid, LATERAL aclexplode(att.attacl) a
         WHERE a.grantee = r.oid) s;
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_resolve is missing matrix column privileges: %', unexpected;
    END IF;

    -- No effective privilege on any other relation, sequence or function in public.
    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
      FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
       AND c.relname NOT IN ('entity_canonical', 'entity_aliases', 'entity_merge_proposals', 'organization_graph_routing')
       AND (has_any_column_privilege('orqentra_resolve', c.oid, 'SELECT')
            OR has_any_column_privilege('orqentra_resolve', c.oid, 'INSERT')
            OR has_any_column_privilege('orqentra_resolve', c.oid, 'UPDATE')
            OR has_any_column_privilege('orqentra_resolve', c.oid, 'REFERENCES')
            OR has_table_privilege('orqentra_resolve', c.oid, 'DELETE')
            OR has_table_privilege('orqentra_resolve', c.oid, 'TRUNCATE')
            OR has_table_privilege('orqentra_resolve', c.oid, 'TRIGGER'));
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_resolve holds privileges on unrelated tables: %', unexpected;
    END IF;
    IF has_table_privilege('orqentra_resolve', 'public.entity_canonical', 'DELETE')
       OR has_table_privilege('orqentra_resolve', 'public.entity_aliases', 'DELETE')
       OR has_table_privilege('orqentra_resolve', 'public.entity_merge_proposals', 'DELETE')
       OR has_table_privilege('orqentra_resolve', 'public.entity_canonical', 'TRUNCATE')
       OR has_table_privilege('orqentra_resolve', 'public.entity_aliases', 'TRUNCATE')
       OR has_table_privilege('orqentra_resolve', 'public.entity_merge_proposals', 'TRUNCATE') THEN
        RAISE EXCEPTION 'orqentra_resolve must hold no DELETE or TRUNCATE on the entity tables.';
    END IF;
    IF has_any_column_privilege('orqentra_resolve', 'public.organization_graph_routing', 'INSERT')
       OR has_any_column_privilege('orqentra_resolve', 'public.organization_graph_routing', 'UPDATE')
       OR has_any_column_privilege('orqentra_resolve', 'public.organization_graph_routing', 'REFERENCES')
       OR has_table_privilege('orqentra_resolve', 'public.organization_graph_routing', 'DELETE')
       OR has_table_privilege('orqentra_resolve', 'public.organization_graph_routing', 'TRUNCATE')
       OR has_table_privilege('orqentra_resolve', 'public.organization_graph_routing', 'TRIGGER') THEN
        RAISE EXCEPTION 'orqentra_resolve must hold only SELECT on organization_graph_routing.';
    END IF;

    SELECT string_agg(c.relname, ', ' ORDER BY c.relname) INTO unexpected
      FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
     WHERE n.nspname = 'public' AND c.relkind = 'S'
       AND (has_sequence_privilege('orqentra_resolve', c.oid, 'USAGE')
            OR has_sequence_privilege('orqentra_resolve', c.oid, 'SELECT')
            OR has_sequence_privilege('orqentra_resolve', c.oid, 'UPDATE'));
    IF unexpected IS NOT NULL THEN
        RAISE EXCEPTION 'orqentra_resolve holds unexpected sequence privileges: %', unexpected;
    END IF;

    IF EXISTS (SELECT 1 FROM pg_proc p, LATERAL aclexplode(p.proacl) a WHERE a.grantee = r.oid) THEN
        RAISE EXCEPTION 'orqentra_resolve must hold no explicit function privilege.';
    END IF;
END
$$;

COMMIT;

\echo ''
\echo '=== orqentra_resolve posture (login must be t, everything else f) ==='
SELECT rolcanlogin, rolsuper, rolbypassrls, rolreplication,
       rolcreatedb, rolcreaterole, rolinherit
FROM pg_roles WHERE rolname = 'orqentra_resolve';

\echo ''
\echo '=== column privileges (must equal the RESOLVER COLUMN MATRIX) ==='
SELECT table_name, column_name, privilege_type
FROM information_schema.column_privileges
WHERE grantee = 'orqentra_resolve' AND table_schema = 'public'
ORDER BY table_name, privilege_type, column_name;
